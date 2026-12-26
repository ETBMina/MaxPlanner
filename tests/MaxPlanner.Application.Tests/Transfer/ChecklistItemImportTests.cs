using AwesomeAssertions;
using MaxPlanner.Application.Abstractions;
using MaxPlanner.Application.Checklists;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Transfer;
using MaxPlanner.Domain.Identifiers;
using static MaxPlanner.Application.Tests.TestWorkspace;

namespace MaxPlanner.Application.Tests.Transfer;

/// <summary>
/// B-05: an import never re-creates a checklist item that was deleted or popped out, and never takes over an item ID
/// that belongs to another task.
/// </summary>
[Trait("Req", "B-05")]
[Trait("Req", "T-10")]
public sealed class ChecklistItemImportTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly TestWorkspace _workspace = new();

    [Fact]
    public async Task A_deleted_item_is_skipped_with_a_finding_and_the_other_items_still_merge()
    {
        var task = await _workspace.AddTaskAsync();
        var kept = await AddItemAsync(task, "Kept");
        var deleted = Guid.NewGuid();
        var document = Document(new TransferTask
        {
            Id = task.Value,
            ChecklistItems = [new(deleted, "Deleted", false, 1024), new(kept.Value, "Kept, renamed", true, 2048)],
        });

        var plan = Plan(document, deleted);

        plan.Findings.Should().ContainSingle().Which.Should().Be(
            new ImportFinding(ImportSeverity.Conflict, ImportEntity.ChecklistItem, deleted.ToString(), ImportFindingCodes.ChecklistItemDeleted, null, "Deleted"));
        plan.Tasks.Should().ContainSingle().Which.Record.ChecklistItems.Select(i => (i.Id, i.Text.Value, i.IsCompleted)).Should().Equal((kept, "Kept, renamed", true));
        plan.CanApply.Should().BeTrue();
    }

    [Fact]
    public void A_new_task_is_created_without_its_deleted_item()
    {
        var deleted = Guid.NewGuid();
        var document = Document(new TransferTask { Id = Guid.NewGuid(), OwnTitle = "New", ChecklistItems = [new(deleted, "Gone", false, 1024)] });

        var plan = Plan(document, deleted);

        plan.Tasks.Should().ContainSingle().Which.Record.ChecklistItems.Should().BeEmpty();
        plan.Findings.Should().ContainSingle(f => f.Code == ImportFindingCodes.ChecklistItemDeleted && f.Entity == ImportEntity.ChecklistItem);
    }

    [Fact]
    public async Task An_item_id_of_another_task_is_a_conflict_and_that_item_is_not_imported()
    {
        var owner = await _workspace.AddTaskAsync("Owner");
        var item = await AddItemAsync(owner, "Mine");
        var document = Document(new TransferTask { Id = Guid.NewGuid(), OwnTitle = "New", ChecklistItems = [new(item.Value, "Taken", false, 1024)] });

        var plan = Plan(document);

        plan.Findings.Should().ContainSingle().Which.Should().Be(
            new ImportFinding(ImportSeverity.Conflict, ImportEntity.ChecklistItem, item.Value.ToString(), ImportFindingCodes.ChecklistItemTaken, null, "Taken"));
        plan.Tasks.Should().ContainSingle().Which.Record.ChecklistItems.Should().BeEmpty();
    }

    [Fact]
    public void One_item_id_in_two_tasks_of_the_source_is_an_error()
    {
        var item = Guid.NewGuid();
        var document = Document(
            new TransferTask { Id = Guid.NewGuid(), OwnTitle = "One", ChecklistItems = [new(item, "A", false, 1024)] },
            new TransferTask { Id = Guid.NewGuid(), OwnTitle = "Two", ChecklistItems = [new(item, "B", false, 1024)] });

        var plan = Plan(document);

        plan.Findings.Should().ContainSingle().Which.Should().Be(
            new ImportFinding(ImportSeverity.Error, ImportEntity.ChecklistItem, item.ToString(), ImportFindingCodes.ChecklistItemDuplicate, null, "B"));
        plan.CanApply.Should().BeFalse();
    }

    private static TransferDocument Document(params TransferTask[] tasks) =>
        new() { Tasks = [.. tasks.Select(t => t with { SuppliedFields = new HashSet<string>(StringComparer.Ordinal) { "OwnTitle", "ChecklistItems" }.Where(f => f != "OwnTitle" || t.OwnTitle is not null).ToHashSet() })] };

    private ImportPlan Plan(TransferDocument document, params Guid[] deleted)
    {
        var data = _workspace.Data;
        var snapshot = new ReadSnapshot(data.CommitSequence, [.. data.Tasks.Values], [], [], [], [], [], data.Workflow);
        return ImportPlanner.Plan(document, snapshot, ImportMode.Merge, new ImportContext(deleted.ToHashSet()), Now);
    }

    private async Task<ChecklistItemId> AddItemAsync(TaskId task, string text)
    {
        var id = new ChecklistItemId(Guid.NewGuid());
        Succeeded(await new AddChecklistItem(_workspace.Coordinator).ExecuteAsync(
            new AddChecklistItemCommand(OperationId.New(), task, _workspace.Task(task).Revision, id, text), TestContext.Current.CancellationToken));
        return id;
    }
}
