using AwesomeAssertions;
using MaxPlanner.Presentation.Common.Dialogs;

namespace MaxPlanner.Presentation.Tests.Common;

/// <summary>
/// Design §5.1, §5.2: the task and Subtask card editors build their More menus from one definition. The Subtask card
/// menu is the task menu minus Copy…, Add Subtask card and Archive / Restore, so an item added to the task menu shows on
/// the Subtask card menu by default.
/// </summary>
public sealed class EditorMoreMenuRulesTests
{
    private static readonly EditorMoreItem[] NamedSubtaskCardExclusions =
        [EditorMoreItem.Copy, EditorMoreItem.AddSubtaskCard, EditorMoreItem.Archive, EditorMoreItem.Restore];

    [Fact]
    public void The_task_menu_shows_every_item_in_order_with_delete_separated_at_the_bottom() =>
        EditorMoreMenuRules.ItemsFor(EditorMoreMenuKind.Task, isPullRequestAvailable: true).Should().Equal(
            EditorMoreItem.Copy,
            EditorMoreItem.CopyId,
            EditorMoreItem.Archive,
            EditorMoreItem.Restore,
            EditorMoreItem.AddSubtaskCard,
            EditorMoreItem.CreatePullRequest,
            EditorMoreItem.Separator,
            EditorMoreItem.Delete);

    [Fact]
    public void The_subtask_card_menu_has_copy_id_create_pull_request_and_delete() =>
        EditorMoreMenuRules.ItemsFor(EditorMoreMenuKind.SubtaskCard, isPullRequestAvailable: true).Should().Equal(
            EditorMoreItem.CopyId, EditorMoreItem.CreatePullRequest, EditorMoreItem.Separator, EditorMoreItem.Delete);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_subtask_card_menu_is_the_task_menu_minus_only_the_named_exclusions(bool isPullRequestAvailable)
    {
        var task = EditorMoreMenuRules.ItemsFor(EditorMoreMenuKind.Task, isPullRequestAvailable);

        EditorMoreMenuRules.ItemsFor(EditorMoreMenuKind.SubtaskCard, isPullRequestAvailable)
            .Should().Equal(task.Where(item => !NamedSubtaskCardExclusions.Contains(item)));
        EditorMoreMenuRules.SubtaskCardExclusions.Should().BeEquivalentTo(NamedSubtaskCardExclusions);
    }

    [Theory]
    [InlineData(EditorMoreMenuKind.Task)]
    [InlineData(EditorMoreMenuKind.SubtaskCard)]
    public void Create_pull_request_shows_only_while_the_integration_is_on(EditorMoreMenuKind kind)
    {
        EditorMoreMenuRules.ItemsFor(kind, isPullRequestAvailable: true).Should().Contain(EditorMoreItem.CreatePullRequest);
        EditorMoreMenuRules.ItemsFor(kind, isPullRequestAvailable: false).Should().NotContain(EditorMoreItem.CreatePullRequest)
            .And.EndWith([EditorMoreItem.Separator, EditorMoreItem.Delete]);
    }

    [Fact]
    public void Every_item_is_in_the_full_list_once()
    {
        var items = Enum.GetValues<EditorMoreItem>();

        EditorMoreMenuRules.AllItems.Should().BeEquivalentTo(items).And.OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("TaskEditor", EditorMoreItem.CopyId, "TaskEditor_MoreCopyIdItem")]
    [InlineData("TaskEditor", EditorMoreItem.AddSubtaskCard, "TaskEditor_MoreAddSubtaskCardItem")]
    [InlineData("TaskEditor", EditorMoreItem.CreatePullRequest, "TaskEditor_MoreCreatePullRequestItem")]
    [InlineData("SubtaskEditor", EditorMoreItem.CopyId, "SubtaskEditor_MoreCopyIdItem")]
    [InlineData("SubtaskEditor", EditorMoreItem.Delete, "SubtaskEditor_MoreDeleteItem")]
    public void Items_keep_their_stable_automation_ids(string prefix, EditorMoreItem item, string automationId) =>
        EditorMoreMenuRules.AutomationId(prefix, item).Should().Be(automationId);

    [Fact]
    public void Both_editors_share_the_task_editors_item_labels() =>
        EditorMoreMenuRules.TextUid(EditorMoreItem.Delete).Should().Be("TaskEditor_MoreDelete");
}
