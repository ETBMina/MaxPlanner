using AwesomeAssertions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Reviews;
using MaxPlanner.Domain.Common;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Presentation.Reviews;
using MaxPlanner.Presentation.Tasks;
using MaxPlanner.Presentation.Tests.Testing;

namespace MaxPlanner.Presentation.Tests.Workspace;

/// <summary>
/// Text still in an input box when the user saves or closes counts as typed (design §5.0, §5.8): it is committed as Enter
/// in that box would, or the editor stays open and points to the box. It is never dropped.
/// </summary>
[Trait("Req", "B-02.8")]
public sealed class PendingInputTests
{
    private static readonly string TooLong = new('x', DomainLimits.LookupName + 1);

    [Fact]
    public void Saving_a_task_commits_the_typed_tag_and_checklist_item()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Task"));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        editor.Tags.Query = " Urgent ";
        editor.NewChecklistText = " Call the bank ";

        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();

        h.Task(id).Tags.Select(t => t.Name).Should().Equal("Urgent");
        h.Task(id).ChecklistItems.Select(i => i.Text).Should().Equal("Call the bank");
    }

    [Theory]
    [InlineData("tag")]
    [InlineData("checklist")]
    [InlineData("card")]
    public void Typed_text_alone_asks_before_closing_and_blocks_archiving(string box)
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Task"));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        editor.CanArchive.Should().BeTrue();
        switch (box)
        {
            case "tag":
                editor.Tags.Query = "Urgent";
                break;
            case "checklist":
                editor.NewChecklistText = "Item";
                break;
            default:
                editor.NewSubtaskCardText = "Card";
                break;
        }

        editor.CanArchive.Should().BeFalse("a read-only editor would strand the text");
        editor.TryClose().Should().BeFalse();
        editor.IsDirtyClosePromptOpen.Should().BeTrue();
        editor.DiscardChanges();
        editor.TryClose().Should().BeTrue();
        h.Task(id).Tags.Should().BeEmpty();
    }

    [Fact]
    public void A_tag_that_is_too_long_keeps_the_task_editor_open_at_the_tag_box()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Task"));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        string? focused = null;
        editor.FocusRequested += (_, key) => focused = key;
        editor.Tags.Query = TooLong;
        var calls = h.Coordinator.Calls;

        h.Await(editor.SaveAsync()).Should().BeFalse();

        h.Coordinator.Calls.Should().Be(calls);
        editor.Tags.Query.Should().Be(TooLong);
        (editor.TagsError, focused).Should().Be(("Error_TooLong", "Tags"));
        editor.HasValidationSummary.Should().BeTrue();
    }

    [Fact]
    [Trait("Req", "B-16.3")]
    public void Text_in_the_subtask_card_box_creates_no_card_on_save_and_keeps_the_editor_open()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Task"));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        string? focused = null;
        editor.FocusRequested += (_, key) => focused = key;
        editor.Title = "Renamed";
        editor.NewSubtaskCardText = "Card";

        h.Await(editor.SaveAsync()).Should().BeFalse();

        (editor.SubtaskCardError, focused).Should().Be(("TaskEditor_SubtaskCardNotAdded", "SubtaskCard"));
        h.Store.SubtaskCards.Items.Should().BeEmpty();

        h.Await(editor.AddSubtaskCardAsync()).Should().BeTrue();
        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();
        h.Store.SubtaskCards.Items.Should().ContainSingle();
        h.Task(id).EffectiveTitle.Should().Be("Renamed");
    }

    [Fact]
    [Trait("Req", "B-02.6")]
    public void A_typed_unknown_person_is_still_dropped_by_a_save()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Task"));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, null);
        editor.Developer.Query = "Nobody yet";
        editor.Title = "Renamed";

        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();

        h.Task(id).Developer.Should().BeNull("a new person is added only by a pick or Enter (design §5.0)");
    }

    [Fact]
    [Trait("Req", "B-17")]
    public void Saving_a_review_commits_the_typed_service_or_points_to_its_box()
    {
        using var h = WorkspaceHarness.Create();
        var id = new ReviewItemId(Guid.NewGuid());
        h.External(u => u.Reviews.CreateReview.ExecuteAsync(
            new CreateReviewCommand(OperationId.New(), id, new ReviewDraft("Review", null, null, ["Cards"], null, null), null, false), TestContext.Current.CancellationToken));
        using var editor = new ReviewEditorViewModel(h.Workspace.Context, id);
        string? focused = null;
        editor.FocusRequested += (_, key) => focused = key;

        editor.Services.Query = TooLong;
        editor.TryClose().Should().BeFalse();
        editor.ContinueEditing();
        h.Await(editor.SaveAsync()).Should().BeFalse();
        (editor.ServicesError, focused).Should().Be(("Error_TooLong", "Services"));

        editor.Services.Query = "Payments";
        h.Await(editor.SaveAsync()).Should().BeTrue();
        h.Settle();
        h.Store.ReviewItems.Lookup(id).Value.Content.Services.Select(s => s.Value).Should().Equal("Cards", "Payments");
    }
}
