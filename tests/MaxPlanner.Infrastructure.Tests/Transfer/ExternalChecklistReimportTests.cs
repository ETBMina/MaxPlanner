using System.Security.Cryptography;
using AwesomeAssertions;
using MaxPlanner.Application.Checklists;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.SubtaskCards;
using MaxPlanner.Application.Transfer;
using MaxPlanner.Application.Transfer.External;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Domain.Tasks;
using MaxPlanner.Infrastructure.Tests.Persistence;
using static MaxPlanner.Infrastructure.Tests.Persistence.TestDataset;

namespace MaxPlanner.Infrastructure.Tests.Transfer;

/// <summary>
/// ADR 0027 with real SQLite files: a checklist item of an external source keeps its identity when the lines around it
/// change, so a merge neither drops other items nor brings back one that was deleted in the app (B-05).
/// </summary>
[Trait("Req", "B-13")]
[Trait("Req", "B-05")]
public sealed class ExternalChecklistReimportTests
{
    private const string Namespace = "sheet";

    // Whether the stored items have the position-based IDs of versions before the identity change.
    public static TheoryData<bool> IdSchemes => [false, true];

    [Theory]
    [MemberData(nameof(IdSchemes))]
    public async Task An_item_deleted_in_the_app_and_in_the_source_does_not_take_another_item_with_it(bool hasPositionIds)
    {
        await using var db = await ImportedAsync(hasPositionIds, "A", "B", "C");
        var before = await ItemsAsync(db);
        await DeleteAsync(db, "A");

        var plan = await MergeAsync(db, "B", "C");

        (await ItemsAsync(db)).Select(i => (i.Id, i.Text.Value)).Should().Equal((before[1].Id, "B"), (before[2].Id, "C"));
        plan.Findings.Should().NotContain(f => f.Entity == ImportEntity.ChecklistItem);
    }

    [Fact]
    public async Task A_new_first_line_is_imported_and_a_deleted_item_stays_deleted()
    {
        await using var db = await ImportedAsync(false, "A", "B", "C");
        await DeleteAsync(db, "A");

        var plan = await MergeAsync(db, "New", "A", "B", "C");

        (await TextsAsync(db)).Should().Equal("New", "B", "C");
        DeletedTexts(plan).Should().Equal("A");
    }

    [Fact]
    public async Task With_position_ids_a_new_first_line_is_imported_too()
    {
        await using var db = await ImportedAsync(true, "A", "B", "C");
        await DeleteAsync(db, "A");

        await MergeAsync(db, "New", "B", "C");

        (await TextsAsync(db)).Should().Equal("New", "B", "C");
    }

    [Fact]
    public async Task A_deleted_or_popped_out_item_that_the_source_still_lists_does_not_return()
    {
        await using var db = await ImportedAsync(false, "A", "B", "C");
        await DeleteAsync(db, "A");
        var (task, poppedOut) = await FindAsync(db, "B");
        Succeeded(await new PopOutChecklistItem(db.Coordinator).ExecuteAsync(
            new PopOutChecklistItemCommand(OperationId.New(), task.Id, task.Revision, poppedOut, new SubtaskCardId(Guid.NewGuid())), Ct));

        var plan = await MergeAsync(db, "A", "B", "C");

        (await TextsAsync(db)).Should().Equal("C");
        DeletedTexts(plan).Should().Equal("A", "B");
        plan.RecordWriteCount.Should().Be(0, "nothing else differs");
    }

    [Theory]
    [MemberData(nameof(IdSchemes))]
    public async Task An_unchanged_source_with_repeated_texts_merges_as_no_change(bool hasPositionIds)
    {
        await using var db = await ImportedAsync(hasPositionIds, "Test", "[x] Deploy", "Test", "test");
        var before = await ItemsAsync(db);

        var plan = await MergeAsync(db, "Test", "[x] Deploy", "Test", "test");

        plan.RecordWriteCount.Should().Be(0);
        plan.Findings.Should().BeEmpty();
        (await ItemsAsync(db)).Should().Equal(before);
    }

    [Fact]
    public async Task Deleting_one_of_two_items_with_the_same_text_keeps_the_other_one()
    {
        await using var db = await ImportedAsync(false, "Test", "Deploy", "Test");
        var last = (await ItemsAsync(db))[2];
        await DeleteAsync(db, "Test");

        var stillTwice = await MergeAsync(db, "Test", "Deploy", "Test");
        stillTwice.RecordWriteCount.Should().Be(0);
        DeletedTexts(stillTwice).Should().Equal("Test");

        await MergeAsync(db, "Deploy", "Test");
        (await ItemsAsync(db)).Select(i => i.Text.Value).Should().Equal("Deploy", "Test");
        (await ItemsAsync(db))[1].Id.Should().Be(last.Id);
    }

    [Theory]
    [MemberData(nameof(IdSchemes))]
    public async Task An_item_moved_in_the_source_keeps_its_identity(bool hasPositionIds)
    {
        await using var db = await ImportedAsync(hasPositionIds, "A", "B");
        var before = await ItemsAsync(db);

        await MergeAsync(db, "B", "A");

        (await ItemsAsync(db)).Select(i => (i.Id, i.Text.Value)).Should().Equal((before[1].Id, "B"), (before[0].Id, "A"));
    }

    [Theory]
    [MemberData(nameof(IdSchemes))]
    public async Task An_item_renamed_or_ticked_in_the_app_takes_the_sources_text_and_state_once(bool hasPositionIds)
    {
        await using var db = await ImportedAsync(hasPositionIds, "A", "B");
        var before = await ItemsAsync(db);
        var (task, a) = await FindAsync(db, "A");
        var revision = Succeeded(await new RenameChecklistItem(db.Coordinator).ExecuteAsync(
            new RenameChecklistItemCommand(OperationId.New(), task.Id, task.Revision, a, "A, renamed"), Ct)).Value;
        Succeeded(await new SetChecklistItemCompleted(db.Coordinator).ExecuteAsync(
            new SetChecklistItemCompletedCommand(OperationId.New(), task.Id, revision, before[1].Id, true), Ct));

        await MergeAsync(db, "A", "B");

        var after = await ItemsAsync(db);
        after.Select(i => (i.Text.Value, i.IsCompleted)).Should().Equal(("A", false), ("B", false));
        after[1].Id.Should().Be(before[1].Id);
        (after[0].Id == before[0].Id).Should().Be(!hasPositionIds, "a renamed item with a position ID has neither the source's text nor its ID, so it is replaced");
    }

    [Fact]
    public async Task An_item_added_again_in_the_app_is_kept_although_its_text_was_deleted_before()
    {
        await using var db = await ImportedAsync(false, "A", "B");
        await DeleteAsync(db, "A");
        var (task, _) = await FindAsync(db, "B");
        var added = new ChecklistItemId(Guid.NewGuid());
        Succeeded(await new AddChecklistItem(db.Coordinator).ExecuteAsync(new AddChecklistItemCommand(OperationId.New(), task.Id, task.Revision, added, "A"), Ct));

        await MergeAsync(db, "A", "B");

        (await ItemsAsync(db)).Select(i => (i.Id == added, i.Text.Value)).Should().Equal((true, "A"), (false, "B"));
    }

    private static IEnumerable<string?> DeletedTexts(ImportPlan plan) =>
        plan.Findings.Where(f => f.Entity == ImportEntity.ChecklistItem && f.Code == ImportFindingCodes.ChecklistItemDeleted).Select(f => f.Detail);

    private static async Task<TestDataset> ImportedAsync(bool hasPositionIds, params string[] lines)
    {
        var db = await CreateAsync();
        await ImportAsync(db, ImportMode.CreateOnly, lines);
        if (hasPositionIds)
        {
            var task = (await db.SnapshotAsync()).Tasks.Single();
            foreach (var (item, index) in task.ChecklistItems.OrderBy(i => i.Rank).Select((i, n) => (i, n)))
            {
                db.Execute("UPDATE checklist_items SET id = $new WHERE id = $old;", ("$new", PositionId(task.Id.Value, index)), ("$old", item.Id.Value));
            }
        }

        return db;
    }

    private static Task<ImportPlan> MergeAsync(TestDataset db, params string[] lines) => ImportAsync(db, ImportMode.Merge, lines);

    private static async Task<ImportPlan> ImportAsync(TestDataset db, ImportMode mode, string[] lines)
    {
        var table = new ExternalTable("Tasks", ExternalSourceKind.Csv, ExternalEntity.Task, ["Key", "Title", "Checklist"],
            [new ExternalRow("Tasks#1", 1, [new ExternalValue("T-1"), new ExternalValue("Card freeze"), new ExternalValue(string.Join('\n', lines))])]);
        var ledger = await db.Dataset.ImportState.LoadLedgerAsync(Namespace, Ct);
        var options = new ExternalImportOptions
        {
            SourceNamespace = Namespace,
            Mode = mode,
            Tables = [new ExternalTableMapping("Tasks", ExternalEntity.Task, [ExternalField.SourceId, ExternalField.Title, ExternalField.ChecklistItems])],
            NowUtc = db.Clock.UtcNow,
        };
        var draft = ExternalImportPlanner.Build(new ExternalSource([table], []), options, (await db.SnapshotAsync()).Workflow, new Dictionary<string, Guid>(), ledger.Value);
        var preview = await Transfers.Importer(db).PreviewAsync(draft.Document, mode, Ct, Namespace, draft.SourceKeys);
        preview.Error.Should().BeNull();
        if (preview.Value.CanApply)
        {
            await Transfers.ApplyAsync(db, preview.Value);
        }

        return preview.Value;
    }

    private static async Task<List<ChecklistItem>> ItemsAsync(TestDataset db) =>
        [.. (await db.SnapshotAsync()).Tasks.Single().ChecklistItems.OrderBy(i => i.Rank)];

    private static async Task<List<string>> TextsAsync(TestDataset db) => [.. (await ItemsAsync(db)).Select(i => i.Text.Value)];

    private static async Task<(TaskItem Task, ChecklistItemId Item)> FindAsync(TestDataset db, string text)
    {
        var task = (await db.SnapshotAsync()).Tasks.Single();
        return (task, task.ChecklistItems.OrderBy(i => i.Rank).First(i => i.Text.Value == text).Id);
    }

    private static async Task DeleteAsync(TestDataset db, string text)
    {
        var (task, item) = await FindAsync(db, text);
        Succeeded(await new DeleteChecklistItem(db.Coordinator).ExecuteAsync(new DeleteChecklistItemCommand(OperationId.New(), task.Id, task.Revision, item), Ct));
    }

    /// <summary>The item ID that earlier versions derived from the task and the item's position.</summary>
    private static Guid PositionId(Guid task, int index)
    {
        byte[] input = [.. task.ToByteArray(), .. BitConverter.GetBytes(index)];
        return new Guid(SHA256.HashData(input).AsSpan(0, 16));
    }
}
