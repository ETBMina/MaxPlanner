using AwesomeAssertions;
using MaxPlanner.Application.Checklists;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.SubtaskCards;
using MaxPlanner.Application.Transfer;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Infrastructure.Tests.Persistence;
using static MaxPlanner.Infrastructure.Tests.Persistence.TestDataset;

namespace MaxPlanner.Infrastructure.Tests.Transfer;

/// <summary>B-05 with real SQLite files: deleted and popped-out checklist items stay gone when an older export is merged back.</summary>
[Trait("Req", "B-05")]
[Trait("Req", "T-10")]
public sealed class ChecklistItemReimportTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Merging_an_older_export_does_not_bring_back_deleted_or_popped_out_items()
    {
        await using var db = await CreateAsync();
        var task = await db.AddTaskAsync();
        var kept = await AddItemAsync(db, task, "Kept");
        var deleted = await AddItemAsync(db, task, "Deleted");
        var poppedOut = await AddItemAsync(db, task, "Popped out");
        var path = _folder.File("old.xlsx");
        await Transfers.ExportAsync(db, path);
        Succeeded(await new DeleteChecklistItem(db.Coordinator).ExecuteAsync(
            new DeleteChecklistItemCommand(OperationId.New(), task, await RevisionAsync(db, task), deleted), Ct));
        Succeeded(await new PopOutChecklistItem(db.Coordinator).ExecuteAsync(
            new PopOutChecklistItemCommand(OperationId.New(), task, await RevisionAsync(db, task), poppedOut, new SubtaskCardId(Guid.NewGuid())), Ct));

        var plan = await Transfers.PreviewAsync(db, path, ImportMode.Merge);

        plan.Findings.Where(f => f.Entity == ImportEntity.ChecklistItem).Select(f => (f.Severity, f.Code, f.Detail)).Should().BeEquivalentTo(
            [(ImportSeverity.Conflict, ImportFindingCodes.ChecklistItemDeleted, "Deleted"), (ImportSeverity.Conflict, ImportFindingCodes.ChecklistItemDeleted, "Popped out")]);
        plan.RecordWriteCount.Should().Be(0, "nothing else differs");
        (await db.SnapshotAsync()).Tasks.Single().ChecklistItems.Select(i => i.Id).Should().Equal(kept);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_item_id_used_or_deleted_after_the_preview_makes_the_import_stale(bool isDeleted)
    {
        await using var db = await CreateAsync();
        var other = await db.AddTaskAsync("Other");
        var item = Guid.NewGuid();
        var document = new TransferDocument
        {
            Tasks = [new TransferTask { Id = Guid.NewGuid(), OwnTitle = "Imported", ChecklistItems = [new TransferChecklistItem(item, "Item", false, 1024)] }],
        };
        var preview = await Transfers.Importer(db).PreviewAsync(document, ImportMode.Merge, Ct);
        preview.Value.CanApply.Should().BeTrue();
        await AddItemAsync(db, other, "Item", item);
        if (isDeleted)
        {
            Succeeded(await new DeleteChecklistItem(db.Coordinator).ExecuteAsync(
                new DeleteChecklistItemCommand(OperationId.New(), other, await RevisionAsync(db, other), new ChecklistItemId(item)), Ct));
        }

        var applied = await Transfers.Importer(db).ApplyAsync(preview.Value, OperationId.New(), Ct);

        applied.Error.Should().Be(new ImportPlanStaleError("checklistItem"));
        (await db.SnapshotAsync()).Tasks.Should().ContainSingle("nothing is written").Which.Id.Should().Be(other);
    }

    private static async Task<long> RevisionAsync(TestDataset db, TaskId task) => (await db.SnapshotAsync()).Tasks.Single(t => t.Id == task).Revision;

    private static async Task<ChecklistItemId> AddItemAsync(TestDataset db, TaskId task, string text, Guid? id = null)
    {
        var item = new ChecklistItemId(id ?? Guid.NewGuid());
        Succeeded(await new AddChecklistItem(db.Coordinator).ExecuteAsync(
            new AddChecklistItemCommand(OperationId.New(), task, await RevisionAsync(db, task), item, text), Ct));
        return item;
    }
}
