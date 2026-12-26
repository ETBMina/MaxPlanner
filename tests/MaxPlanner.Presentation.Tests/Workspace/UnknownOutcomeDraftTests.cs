using AwesomeAssertions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Settings;
using MaxPlanner.Domain.Fields;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Domain.Workflow;
using MaxPlanner.Presentation.ChangeRequests;
using MaxPlanner.Presentation.Common.Store;
using MaxPlanner.Presentation.Grid;
using MaxPlanner.Presentation.Reviews;
using MaxPlanner.Presentation.Settings;
using MaxPlanner.Presentation.SubtaskCards;
using MaxPlanner.Presentation.Tasks;
using MaxPlanner.Presentation.Tests.Common;
using MaxPlanner.Presentation.Tests.Testing;

namespace MaxPlanner.Presentation.Tests.Workspace;

/// <summary>
/// T-05 when the save with the unknown outcome did commit and the user changed the draft before saving again: the change
/// is never reported as saved, no second record appears, and the user gets a conflict or a text that says what happened.
/// Runs on the real use cases and SQLite, with the commit neither confirmed nor published.
/// </summary>
[Collection(nameof(UiTasksConfiguration))]
[Trait("Req", "T-05")]
public sealed class UnknownOutcomeDraftTests
{
    [Fact]
    [Trait("Req", "B-02.9")]
    public void An_edited_task_draft_becomes_a_conflict_with_the_first_save_and_can_then_be_saved()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Original"));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        editor.Title = "First";
        h.Coordinator.CommitNextWithUnknownOutcome();
        h.Await(editor.SaveAsync()).Should().BeFalse();

        editor.Title = "Second";
        h.Await(editor.SaveAsync()).Should().BeFalse("the first save committed, so this one is based on an old revision");
        h.Settle();

        editor.IsConflict.Should().BeTrue();
        editor.Title.Should().Be("Second", "the draft is kept");
        editor.ReviewConflict();
        editor.ConflictRows.Select(r => (r.Key, r.Mine, r.Saved)).Should().Equal(("Title", "Second", "First"));
        editor.ApplyConflictReview();
        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();
        h.Task(id).EffectiveTitle.Should().Be("Second");
    }

    [Fact]
    [Trait("Req", "T-07")]
    public void An_unchanged_task_draft_is_answered_by_the_ledger_and_every_page_then_shows_the_saved_task()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Original"));
        using (var editor = new TaskEditorViewModel(h.Workspace.Context, id, null))
        {
            editor.Title = "First";
            h.Coordinator.CommitNextWithUnknownOutcome();
            h.Await(editor.SaveAsync()).Should().BeFalse();
            h.Task(id).EffectiveTitle.Should().Be("Original", "the unknown commit was not published");

            h.Await(editor.SaveAsync()).Should().BeTrue();

            // No further pumping: the editor closed only once the replayed commit was displayed.
            h.Coordinator.OperationIds[^1].Should().Be(h.Coordinator.OperationIds[^2]);
            (h.Task(id).EffectiveTitle, h.Task(id).Revision).Should().Be(("First", 2));
        }

        h.Settle();
        h.Workspace.Context.IsEditingBlocked.Should().BeFalse();
        using var again = new TaskEditorViewModel(h.Workspace.Context, id, null) { Title = "Second" };
        h.Await(again.SaveAsync()).Should().BeTrue("the reopened editor starts from the saved revision");
    }

    [Fact]
    [Trait("Req", "T-07")]
    public void Unchanged_new_records_copies_fields_and_removals_are_displayed_after_the_retry()
    {
        TaskId parent = default;
        using var h = WorkspaceHarness.Create(async s =>
        {
            parent = await s.TaskAsync("Parent");
            await s.CrAsync("CR-1", "Other");
        });
        var context = h.Workspace.Context;
        var people = h.Store.CurrentWorkflow!.People.Select(p => (p.Id.Value, p.Name.Display, false)).Take(1).ToList();
        var settings = SettingsUseCases.Create(h.Coordinator, h.Dataset.Snapshots);

        using var task = new TaskEditorViewModel(context, null, null) { Title = "New task" };
        Retry(h, task.SaveAsync);
        h.Store.Tasks.Items.Should().Contain(t => t.EffectiveTitle == "New task");

        using var card = SubtaskCardEditorViewModel.ForNewCard(context, parent);
        card.Subtitle = "New card";
        Retry(h, card.SaveAsync);
        h.Store.SubtaskCards.Items.Should().ContainSingle();

        using var review = new ReviewEditorViewModel(context, null) { Title = "New review" };
        Retry(h, review.SaveAsync);
        h.Store.ReviewItems.Items.Should().ContainSingle();

        using var cr = new CrEditorViewModel(context, null) { Number = "CR-2", Title = "New CR" };
        cr.Owner.Load(people);
        Retry(h, cr.SaveAsync);
        h.Store.ChangeRequests.Items.Should().HaveCount(2);

        using var field = FieldDefinitionEditorViewModel.ForNew(context, settings, h.Store.CurrentWorkflow!, FieldTarget.Task);
        field.Label = "New field";
        Retry(h, field.SaveAsync);
        h.Store.CurrentWorkflow!.Fields.Should().ContainSingle();

        var copy = new CopyTaskViewModel(h.Store, context.Commands, context, h.Strings, h.UseCases.Tasks, h.Task(parent)) { Title = "New copy" };
        Retry(h, copy.CreateAsync);
        h.Settle();
        h.Store.Tasks.Items.Should().Contain(t => t.EffectiveTitle == "New copy");

        var priority = h.Store.CurrentWorkflow!.Defaults.DefaultPriorityId;
        var removal = new LookupRemovalViewModel(context.Commands, context, context.Strings, settings, h.Store.CurrentWorkflow!, LookupKind.Priority, priority.Value, "Priority");
        h.Await(removal.LoadAsync());
        Retry(h, removal.RemoveAsync);
        h.Store.CurrentWorkflow!.FindPriority(priority).Should().BeNull();
    }

    [Fact]
    [Trait("Req", "T-07")]
    public void A_normal_save_never_reloads_the_store()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Original"));
        var reasons = new List<ProjectionCommitReason>();
        using var commits = h.Store.Committed.Subscribe(c => reasons.Add(c.Reason));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null) { Title = "Saved" };

        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();

        reasons.Should().Equal(ProjectionCommitReason.ChangeSet);
    }

    [Fact]
    [Trait("Req", "B-07")]
    public void An_unchanged_grid_cell_shows_the_saved_value_after_the_retry()
    {
        using var h = Grid(out var grid, out var row);
        row.DraftText = "First";
        h.Coordinator.CommitNextWithUnknownOutcome();
        h.Await(grid.CommitAsync(row)).Should().BeFalse();

        h.Await(grid.CommitAsync(row)).Should().BeTrue();

        (row.IsEditing, row.TitleText, row.Model.Revision).Should().Be((false, "First", 2));
        h.Coordinator.OperationIds[^1].Should().Be(h.Coordinator.OperationIds[^2]);
    }

    [Theory]
    [InlineData("Second")]
    [InlineData("Original")]
    [Trait("Req", "B-02.9")]
    public void A_changed_grid_cell_becomes_a_conflict_that_use_mine_resolves(string changed)
    {
        using var h = Grid(out var grid, out var row);
        row.DraftText = "First";
        h.Coordinator.CommitNextWithUnknownOutcome();
        h.Await(grid.CommitAsync(row)).Should().BeFalse();

        row.DraftText = changed;
        h.Await(grid.CommitAsync(row)).Should().BeFalse("the first commit moved the revision, also for the original text");
        row.HasConflict.Should().BeTrue();
        h.Settle();
        (row.ConflictSavedText, row.DraftText).Should().Be(("First", changed));

        h.Await(grid.UseMineAsync(row)).Should().BeTrue();

        h.Settle();
        (row.IsEditing, row.TitleText, row.Model.Revision).Should().Be((false, changed, 3));
    }

    [Fact]
    [Trait("Req", "B-07")]
    public void Use_mine_waits_until_the_store_is_ready_and_keeps_the_conflict()
    {
        using var h = Grid(out var grid, out var row);
        row.DraftText = "First";
        h.Coordinator.CommitNextWithUnknownOutcome();
        h.Await(grid.CommitAsync(row)).Should().BeFalse();
        row.DraftText = "Second";
        h.Await(grid.CommitAsync(row)).Should().BeFalse();
        h.Workspace.Context.IsEditingBlocked = true;

        h.Await(grid.UseMineAsync(row)).Should().BeFalse();

        (row.HasConflict, row.ErrorMessage).Should().Be((true, "Error_EditingBlocked"));
        h.Settle();
        h.Workspace.Context.IsEditingBlocked = false;
        h.Await(grid.UseMineAsync(row)).Should().BeTrue();
    }

    [Fact]
    public void A_task_draft_put_back_to_the_original_is_not_closed_as_saved()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Original"));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        editor.Title = "First";
        h.Coordinator.CommitNextWithUnknownOutcome();
        h.Await(editor.SaveAsync()).Should().BeFalse();

        editor.Title = "Original";
        h.Await(editor.SaveAsync()).Should().BeFalse("the task is now called First");

        editor.IsConflict.Should().BeTrue();
    }

    [Fact]
    public void An_edited_new_task_says_it_was_already_created_and_creates_no_second_one()
    {
        using var h = WorkspaceHarness.Create();
        using var editor = new TaskEditorViewModel(h.Workspace.Context, null, null) { Title = "First" };
        h.Coordinator.CommitNextWithUnknownOutcome();
        h.Await(editor.SaveAsync()).Should().BeFalse();

        editor.Title = "Second";
        h.Await(editor.SaveAsync()).Should().BeFalse();
        h.Settle();

        editor.SaveError.Should().Be("Editor_AlreadyCreated");
        editor.Title.Should().Be("Second", "the draft is kept, so the user can copy it");
        editor.TryClose().Should().BeFalse("the later changes are not saved, so closing asks");
        editor.ContinueEditing();
        h.Store.Tasks.Items.Select(t => t.EffectiveTitle).Should().Equal("First");

        editor.Title = "First";
        h.Await(editor.SaveAsync()).Should().BeTrue("the original draft is the save that committed");
        h.Settle();
        h.Store.Tasks.Items.Should().ContainSingle();
    }

    [Fact]
    public void Other_edited_new_records_say_they_were_already_created()
    {
        TaskId parent = default;
        using var h = WorkspaceHarness.Create(async s =>
        {
            parent = await s.TaskAsync("Parent");
            await s.CrAsync("CR-1", "Other");
        });
        var context = h.Workspace.Context;

        using var card = SubtaskCardEditorViewModel.ForNewCard(context, parent);
        card.Subtitle = "First";
        Refuse(h, card.SaveAsync, () => card.Subtitle = "Second");
        card.SaveError.Should().Be("Editor_AlreadyCreated");
        h.Store.SubtaskCards.Items.Should().ContainSingle().Which.Subtitle.Should().Be("First");

        using var review = new ReviewEditorViewModel(context, null) { Title = "First" };
        Refuse(h, review.SaveAsync, () => review.Title = "Second");
        review.SaveError.Should().Be("Editor_AlreadyCreated");
        h.Store.ReviewItems.Items.Should().ContainSingle().Which.Content.Title.Value.Should().Be("First");

        using var cr = new CrEditorViewModel(context, null) { Number = "CR-2", Title = "First" };
        cr.Owner.Load(h.Store.CurrentWorkflow!.People.Select(p => (p.Id.Value, p.Name.Display, false)).Take(1));
        Refuse(h, cr.SaveAsync, () => cr.Title = "Second");
        cr.SaveError.Should().Be("Editor_AlreadyCreated");
        h.Store.ChangeRequests.Items.Should().HaveCount(2);
    }

    [Fact]
    public void A_new_cr_whose_display_wait_threw_is_retried_as_the_same_create()
    {
        using var h = WorkspaceHarness.Create(async s => await s.CrAsync("CR-1", "Other"));
        using var cr = new CrEditorViewModel(h.Workspace.Context, null) { Number = "CR-2", Title = "First" };
        cr.Owner.Load(h.Store.CurrentWorkflow!.People.Select(p => (p.Id.Value, p.Name.Display, false)).Take(1));
        var hold = h.Coordinator.HoldNext();
        var calls = h.Coordinator.Calls;
        var save = cr.SaveAsync();
        h.PumpUntil(() => h.Coordinator.Calls > calls);
        h.Settle();
        h.StoreScheduler.ThrowOnNextScheduleFromThisThread();
        hold.SetResult();
        h.Await(save).Should().BeFalse();

        h.Await(cr.SaveAsync()).Should().BeTrue();

        h.Settle();
        h.Store.ChangeRequests.Items.Should().HaveCount(2);
    }

    [Fact]
    [Trait("Req", "B-06")]
    public void Changed_copy_options_say_the_copy_was_already_created()
    {
        using var h = WorkspaceHarness.Create(async s => await s.TaskAsync("Source"));
        var copy = new CopyTaskViewModel(h.Store, h.Workspace.Context.Commands, h.Workspace.Context, h.Strings, h.UseCases.Tasks, h.Store.Tasks.Items.Single()) { Title = "First" };

        Refuse(h, copy.CreateAsync, () => copy.Title = "Second");

        copy.Error.Should().Be("Editor_AlreadyCreated");
        h.Store.Tasks.Items.Select(t => t.EffectiveTitle).Should().BeEquivalentTo("Source", "First");
    }

    [Fact]
    [Trait("Req", "B-11")]
    public void A_changed_field_is_never_reported_as_saved()
    {
        using var h = WorkspaceHarness.Create();
        var useCases = SettingsUseCases.Create(h.Coordinator, h.Dataset.Snapshots);
        using var added = FieldDefinitionEditorViewModel.ForNew(h.Workspace.Context, useCases, h.Store.CurrentWorkflow!, FieldTarget.Task);
        added.Label = "First";
        Refuse(h, added.SaveAsync, () => added.Label = "Second");
        added.SaveError.Should().Be("Editor_AlreadyCreated");
        var field = h.Store.CurrentWorkflow!.Fields.Should().ContainSingle().Which;
        field.Label.Display.Should().Be("First");

        using var edited = FieldDefinitionEditorViewModel.ForExisting(h.Workspace.Context, useCases, h.Store.CurrentWorkflow!, field);
        edited.Label = "Third";
        Refuse(h, edited.SaveAsync, () => edited.Label = "Fourth");
        edited.SaveError.Should().Be("FieldDialog_ChangedElsewhere");
        h.Store.CurrentWorkflow!.Fields.Single().Label.Display.Should().Be("Third");
    }

    [Fact]
    [Trait("Req", "B-04")]
    public void A_changed_replacement_says_the_value_was_already_removed()
    {
        using var h = WorkspaceHarness.Create();
        var context = h.Workspace.Context;
        var workflow = h.Store.CurrentWorkflow!;
        var priority = workflow.Defaults.DefaultPriorityId;
        var vm = new LookupRemovalViewModel(
            context.Commands, context, context.Strings, SettingsUseCases.Create(h.Coordinator, h.Dataset.Snapshots), workflow, LookupKind.Priority, priority.Value, "Priority");
        h.Await(vm.LoadAsync());
        var first = vm.ReplacementChoices[0].Id;

        Refuse(h, vm.RemoveAsync, () => vm.SelectedReplacementIndex = 1);

        vm.Error.Should().Be("LookupRemove_AlreadyRemoved");
        h.Store.CurrentWorkflow!.Defaults.DefaultPriorityId.Value.Should().Be(first!.Value, "the first choice is what was applied");
    }

    /// <summary>Saves with an unknown outcome that did commit, then saves the same draft again.</summary>
    private static void Retry(WorkspaceHarness h, Func<Task<bool>> save)
    {
        h.PumpUntil(() => !h.Workspace.Context.IsEditingBlocked);
        h.Coordinator.CommitNextWithUnknownOutcome();
        h.Await(save()).Should().BeFalse();
        h.Await(save()).Should().BeTrue();
    }

    private static WorkspaceHarness Grid(out GridPageViewModel grid, out GridRowViewModel row)
    {
        var h = WorkspaceHarness.Create(async s => await s.TaskAsync("Original"));
        var page = h.Workspace.Grid;
        h.PumpUntil(() => page.Rows.Count == 1);
        grid = page;
        row = page.Rows.Single();
        page.BeginEdit(row, GridColumns.Title).Should().BeTrue();
        return h;
    }

    /// <summary>Saves with an unknown outcome that did commit, changes the draft, and expects the second save to be refused.</summary>
    private static void Refuse(WorkspaceHarness h, Func<Task<bool>> save, Action change)
    {
        h.Coordinator.CommitNextWithUnknownOutcome();
        h.Await(save()).Should().BeFalse();
        change();
        h.Await(save()).Should().BeFalse();
        h.Settle();
    }
}
