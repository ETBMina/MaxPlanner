using AwesomeAssertions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Transfer;
using MaxPlanner.Domain.Fields;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Infrastructure.Persistence.Mapping;
using MaxPlanner.Infrastructure.Tests.Persistence;
using static MaxPlanner.Infrastructure.Tests.Persistence.TestDataset;

namespace MaxPlanner.Infrastructure.Tests.Transfer;

/// <summary>
/// B-11 and ADR 0026: a removed custom field is only deactivated, and an export imported into a new dataset keeps the
/// values that tasks and CRs have for it.
/// </summary>
[Trait("Req", "B-11")]
[Trait("Req", "B-12")]
public sealed class InactiveFieldRoundTripTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData(TransferFileFormat.Json, "full.json", TransferContent.Both)]
    [InlineData(TransferFileFormat.Xlsx, "full.xlsx", TransferContent.Both)]
    [InlineData(TransferFileFormat.CsvBundle, "full.zip", TransferContent.Both)]
    [InlineData(TransferFileFormat.Json, "merge.json", null)]
    public async Task Values_of_a_deactivated_field_survive_an_export_and_import_into_an_empty_dataset(TransferFileFormat format, string name, TransferContent? content)
    {
        await using var source = await CreateAsync();
        var fixture = await TransferFixture.PopulateAsync(source);
        var crField = source.AddField("vendor", FieldKind.Text);
        source.Execute("UPDATE field_definitions SET target = 'ChangeRequest' WHERE id = $id;", ("$id", crField.Value));
        source.Execute("UPDATE change_requests SET custom_values_json = $v WHERE id = $id;", ("$id", fixture.Cr.Value),
            ("$v", StorageJson.WriteCustomValues(new Dictionary<FieldId, CustomValue> { [crField] = new TextCustomValue("Acme") })));
        source.Execute("UPDATE field_definitions SET is_active = 0;");
        var path = _folder.File(name);
        (await Transfers.Exporter(source).ExportAsync(EntireDatasetScope.Instance, format, null, path, Ct)).Error.Should().BeNull();
        await using var target = await CreateAsync();

        var plan = await Transfers.Importer(target).PreviewAsync(
            await Transfers.ReadAsync(path), ImportMode.CreateOnly, Ct, options: content is { } c ? new ImportOptions(c) : null);
        plan.Error.Should().BeNull();
        await Transfers.ApplyAsync(target, plan.Value);

        var expected = await source.SnapshotAsync();
        var actual = await target.SnapshotAsync();
        actual.Tasks.Single(t => t.Id == fixture.LinkedOwnTitle).CustomValues.Keys.Should().BeEquivalentTo([fixture.Estimate, fixture.Risk]);
        actual.ChangeRequests.Single(c => c.Id == fixture.Cr).CustomValues[crField].Should().Be(new TextCustomValue("Acme"));
        TransferFixture.Shape(actual).Should().BeEquivalentTo(TransferFixture.Shape(expected), o => o.WithStrictOrdering());
    }
}
