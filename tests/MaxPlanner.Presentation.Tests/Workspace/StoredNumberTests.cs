using System.Globalization;
using AwesomeAssertions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Settings;
using MaxPlanner.Application.Tasks;
using MaxPlanner.Domain.Fields;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Presentation.Common.Fields;
using MaxPlanner.Presentation.Grid;
using MaxPlanner.Presentation.Tasks;
using MaxPlanner.Presentation.Tests.Testing;
using ViewState = MaxPlanner.Presentation.Workspace.ViewState;

namespace MaxPlanner.Presentation.Tests.Workspace;

/// <summary>
/// A Number custom field is stored as a decimal and edited in a number box, which holds a double and writes back the 15
/// digits it shows: a longer number must survive everything but an edit of the number itself (B-11).
/// </summary>
[Trait("Req", "B-11")]
public sealed class StoredNumberTests
{
    private const decimal Long = 1234567890123456789m;

    /// <summary>What the number box writes back for <see cref="Long"/> when focus leaves it.</summary>
    private const double AsShown = 1234567890123460000d;

    private static readonly FieldId Field = new(Guid.NewGuid());

    [Fact]
    public void The_stored_decimal_stands_until_the_number_changes()
    {
        var number = new StoredNumber();
        var loaded = number.Load(Long);

        Value(loaded).Should().Be(Long);
        Value(AsShown).Should().Be(Long);
        Value(1234567890123400000d).Should().Be(1234567890123400000m);
        Value(double.NaN).Should().BeNull();
        number.TryGet(double.PositiveInfinity, out _).Should().BeFalse();
        number.TryGet((double)decimal.MaxValue, out _).Should().BeFalse("it does not fit a decimal");

        Value(number.Load(decimal.MaxValue)).Should().Be(decimal.MaxValue);
        Value(number.Load(null)).Should().BeNull();
        Value(1.5).Should().Be(1.5m);
        number.Signature(1.5).Should().Be(StoredNumber.SignatureOf(1.50m), "trailing zeros are not a change");

        decimal? Value(double shown)
        {
            number.TryGet(shown, out var value).Should().BeTrue();
            return value;
        }
    }

    [Fact]
    public void Saving_another_field_in_the_task_editor_keeps_a_long_number()
    {
        using var h = Arrange(out var id);
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        editor.CustomFields.Fields.Single().Number = AsShown;
        editor.IsDirty.Should().BeFalse("passing through the number box is not a change");
        editor.Title = "Renamed";

        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();
        h.Task(id).CustomValues[Field].Should().Be(new NumberCustomValue(Long));

        using var edited = new TaskEditorViewModel(h.Workspace.Context, id, null);
        edited.CustomFields.Fields.Single().Number = 7;
        edited.IsDirty.Should().BeTrue();
        h.Await(edited.SaveAsync()).Should().BeTrue();
        h.Settle();
        h.Task(id).CustomValues[Field].Should().Be(new NumberCustomValue(7));
    }

    [Fact]
    [Trait("Req", "B-07")]
    public void Leaving_a_grid_cell_with_a_long_number_changes_nothing()
    {
        using var h = Arrange(out var id);
        var grid = h.Workspace.Grid;
        h.PumpUntil(() => grid.State == ViewState.Populated);
        h.Settle();
        var row = grid.Rows.Single();
        grid.BeginEdit(row, GridColumns.Custom(Field)).Should().BeTrue();
        row.DraftValue.Should().Be(Long.ToString(CultureInfo.CurrentCulture));
        row.DraftCustom!.Number = AsShown;
        var calls = h.Coordinator.Calls;

        h.Await(grid.CommitAsync(row)).Should().BeTrue();

        h.Coordinator.Calls.Should().Be(calls);
        h.Task(id).CustomValues[Field].Should().Be(new NumberCustomValue(Long));
    }

    private static WorkspaceHarness Arrange(out TaskId id)
    {
        var task = new TaskId(Guid.NewGuid());
        var h = WorkspaceHarness.Create(async s =>
        {
            (await new AddFieldDefinition(s.Coordinator).ExecuteAsync(
                new AddFieldDefinitionCommand(OperationId.New(), Field, FieldTarget.Task, "account", FieldKind.Number, new FieldDefinitionDraft("Account", false, null, [])), default))
                .IsSuccess.Should().BeTrue();
            (await new CreateTask(s.Coordinator).ExecuteAsync(
                new CreateTaskCommand(OperationId.New(), task, new TaskContentDraft("Task", null, null, null, [], null, new Dictionary<FieldId, CustomValue> { [Field] = new NumberCustomValue(Long) })), default))
                .IsSuccess.Should().BeTrue();
        });
        id = task;
        return h;
    }
}
