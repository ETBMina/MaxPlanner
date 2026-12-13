using AwesomeAssertions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Tasks;
using MaxPlanner.Domain.Fields;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Presentation.Common.Dialogs;
using MaxPlanner.Presentation.SubtaskCards;
using MaxPlanner.Presentation.Tasks;
using MaxPlanner.Presentation.Tests.Common;
using MaxPlanner.Presentation.Tests.Testing;

namespace MaxPlanner.Presentation.Tests.Workspace;

/// <summary>
/// B-04 with conflict review (design §5.10): a date the user explicitly cleared (or cleared and picked again) keeps
/// that intent through "keep mine", so completing in the same save does not replace it with today.
/// </summary>
[Collection(nameof(UiTasksConfiguration))]
[Trait("Req", "B-04")]
public sealed class ConflictDateIntentTests
{
    private static readonly DateOnly Earlier = Records.Today.AddDays(-5);

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, true, false)]
    public void A_clear_mark_survives_a_reload_when_the_date_is_kept_or_unchanged(bool wasCleared, bool isKept, bool sameAsSaved, bool keeps) =>
        DraftDates.KeepsClear(wasCleared, isKept, Earlier, sameAsSaved ? Earlier : Records.Today).Should().Be(keeps);

    [Fact]
    public void The_task_editor_keeps_a_cleared_and_repicked_end_date_through_conflict_review()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.DatedTaskAsync("Task", Earlier.AddDays(-3), Earlier));
        using var mine = new TaskEditorViewModel(h.Workspace.Context, id, initialStatus: null);
        mine.ClearEndDate();
        mine.EndDate = DraftDates.ToPicker(Earlier);
        mine.SelectedStatus = mine.StatusOptions.Single(o => o.Name == "Completed");
        h.External(u => u.Tasks.UpdateTaskContent.ExecuteAsync(
            new UpdateTaskContentCommand(OperationId.New(), id, 1, new TaskContentDraft("Theirs", "Mobile Banking", null, null, [], null, CustomValue.NoValues)),
            TestContext.Current.CancellationToken));
        h.Await(mine.SaveAsync()).Should().BeFalse();

        mine.ReviewConflict();
        mine.ApplyConflictReview();
        h.Await(mine.SaveAsync()).Should().BeTrue();
        h.Settle();

        h.Task(id).EndDate.Should().Be(Earlier, "the user's explicit End date wins over completion");
    }

    [Fact]
    public void The_subtask_card_editor_keeps_a_cleared_and_repicked_end_date_through_conflict_review()
    {
        SubtaskCardId card = default;
        using var h = WorkspaceHarness.Create(async s => card = await s.CardAsync(await s.TaskAsync("Parent"), "Card"));
        using (var dated = SubtaskCardEditorViewModel.ForCard(h.Workspace.Context, card))
        {
            dated.EndDate = DraftDates.ToPicker(Earlier);
            h.Await(dated.SaveAsync()).Should().BeTrue();
            h.Settle();
        }

        using var mine = SubtaskCardEditorViewModel.ForCard(h.Workspace.Context, card);
        mine.ClearEndDate();
        mine.EndDate = DraftDates.ToPicker(Earlier);
        mine.SelectedStatus = mine.StatusOptions.Single(o => o.Name == "Completed");
        using (var other = SubtaskCardEditorViewModel.ForCard(h.Workspace.Context, card))
        {
            other.Subtitle = "Theirs";
            h.Await(other.SaveAsync()).Should().BeTrue();
            h.Settle();
        }

        h.Await(mine.SaveAsync()).Should().BeFalse();
        mine.ReviewConflict();
        mine.ApplyConflictReview();
        h.Await(mine.SaveAsync()).Should().BeTrue();
        h.Settle();

        h.Store.SubtaskCards.Lookup(card).Value.EndDate.Should().Be(Earlier, "the user's explicit End date wins over completion");
    }
}
