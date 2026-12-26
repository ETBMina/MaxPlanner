using AwesomeAssertions;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Domain.Values;
using MaxPlanner.Presentation.Common.Dialogs;
using MaxPlanner.Presentation.SubtaskCards;
using MaxPlanner.Presentation.Tasks;
using MaxPlanner.Presentation.Tests.Common;
using MaxPlanner.Presentation.Tests.Testing;

namespace MaxPlanner.Presentation.Tests.Workspace;

/// <summary>
/// B-04: completing in an editor replaces an earlier End date with today, unless the user edited or cleared
/// the End date in the same dialog.
/// </summary>
[Collection(nameof(UiTasksConfiguration))]
[Trait("Req", "B-04")]
public sealed class EditorEndDateTests
{
    private static readonly DateOnly Earlier = Records.Today.AddDays(-5);

    [Fact]
    public void An_untouched_date_sends_no_intent()
    {
        DraftDates.Intent(Earlier, Earlier, cleared: false).Should().Be(DateIntent.Unchanged);
        DraftDates.Intent(null, null, cleared: false).Should().Be(DateIntent.Unchanged);
    }

    [Fact]
    public void An_edited_or_cleared_date_is_explicit()
    {
        DraftDates.Intent(Records.Today, Earlier, cleared: false).Should().Be(DateIntent.Set(Records.Today));
        DraftDates.Intent(null, Earlier, cleared: true).Should().Be(DateIntent.Cleared);
        DraftDates.Intent(null, null, cleared: true).Should().Be(DateIntent.Cleared);
        DraftDates.Intent(Earlier, Earlier, cleared: true).Should().Be(DateIntent.Set(Earlier), "clearing and picking the same date again is still an edit");
    }

    [Fact]
    public void Changing_only_the_status_to_completed_in_the_task_editor_replaces_the_end_date_with_today()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.DatedTaskAsync("Task", Earlier.AddDays(-3), Earlier));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);

        editor.SelectedStatus = editor.StatusOptions.Single(o => o.Name == "Completed");
        h.Await(editor.SaveCommand.ExecuteAsync(null));
        h.Settle();

        h.Task(id).EndDate.Should().Be(Records.Today);
        h.Task(id).StartDate.Should().Be(Earlier.AddDays(-3));
    }

    [Fact]
    public void Completing_a_task_without_dates_sets_both_and_the_start_helper_names_the_completed_status()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Task"));
        h.Strings.With("TaskEditor_StartHelper", "{0}");
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        editor.StartHelper.Should().Contain("In Progress").And.Contain("Completed");

        editor.SelectedStatus = editor.StatusOptions.Single(o => o.Name == "Completed");
        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();

        (h.Task(id).StartDate, h.Task(id).EndDate).Should().Be((Records.Today, Records.Today));
    }

    [Fact]
    public void Reopening_an_older_completed_record_without_a_start_date_says_what_to_do_in_the_editor_and_from_the_board()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Task"));
        using (var older = new TaskEditorViewModel(h.Workspace.Context, id, null))
        {
            // An End date alone, as records completed before the 2026-12-26 decision have it.
            older.EndDate = DraftDates.ToPicker(Earlier);
            h.Await(older.SaveAsync()).Should().BeTrue();
            h.Settle();
        }

        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        editor.SelectedStatus = editor.StatusOptions.Single(o => o.Name == "In Progress");
        h.Await(editor.SaveAsync()).Should().BeFalse();
        editor.DateError.Should().Be("Error_StartDateAfterRecordedEnd");

        var board = BoardMoveTests.Ready(h);
        h.Await(board.DropAsync(board.Buckets[0].Cards.Single(), board.Buckets.Single(b => b.Name == "In Progress"), 0));
        h.Workspace.SaveStatus.FailureMessage.Should().Be("Error_StartDateAfterRecordedEnd");

        editor.ClearEndDate();
        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();
        (h.Task(id).StartDate, h.Task(id).EndDate).Should().Be((Records.Today, null));
    }

    [Fact]
    public void An_end_date_edited_in_the_same_task_editor_save_wins_over_completion()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.DatedTaskAsync("Task", Earlier.AddDays(-3), Earlier));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);

        editor.SelectedStatus = editor.StatusOptions.Single(o => o.Name == "Completed");
        editor.EndDate = DraftDates.ToPicker(Earlier.AddDays(1));
        h.Await(editor.SaveCommand.ExecuteAsync(null));
        h.Settle();

        h.Task(id).EndDate.Should().Be(Earlier.AddDays(1));
    }

    [Fact]
    public void Changing_only_the_status_to_completed_in_the_subtask_card_editor_replaces_the_card_end_date()
    {
        SubtaskCardId card = default;
        using var h = WorkspaceHarness.Create(async s => card = await s.CardAsync(await s.TaskAsync("Parent"), "Card"));
        using (var dated = SubtaskCardEditorViewModel.ForCard(h.Workspace.Context, card))
        {
            dated.EndDate = DraftDates.ToPicker(Earlier);
            h.Await(dated.SaveAsync()).Should().BeTrue();
            h.Settle();
        }

        using var editor = SubtaskCardEditorViewModel.ForCard(h.Workspace.Context, card);
        editor.SelectedStatus = editor.StatusOptions.Single(o => o.Name == "Completed");
        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();

        h.Store.SubtaskCards.Lookup(card).Value.EndDate.Should().Be(Records.Today);
    }
}
