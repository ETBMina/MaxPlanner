using System.Windows.Input;

namespace MaxPlanner.Presentation.Common.Dialogs;

/// <summary>
/// What a More menu item runs in one editor: the view model's command, and an extra condition for it (CanArchive,
/// CanDelete…). The item is enabled, and runs, only while both allow it.
/// </summary>
/// <param name="Command">The editor's command for the item.</param>
/// <param name="IsEnabled">The item's own condition; null means the command alone decides.</param>
public sealed record EditorMoreAction(ICommand Command, Func<bool>? IsEnabled = null)
{
    /// <summary>Whether the item can run now: the command can execute and the item's condition holds.</summary>
    public bool CanRun => Command.CanExecute(null) && (IsEnabled?.Invoke() ?? true);

    /// <summary>Runs the command if <see cref="CanRun"/> still holds (the menu may have opened before the state changed).</summary>
    /// <returns>Whether it ran.</returns>
    public bool TryRun()
    {
        if (!CanRun)
        {
            return false;
        }

        Command.Execute(null);
        return true;
    }
}

/// <summary>
/// The items of a record editor's More menu (design §5.1, §5.2), in menu order; <see cref="Separator"/> is a divider
/// line. A new item added here shows in the task editor and, unless it is listed in
/// <see cref="EditorMoreMenuRules.SubtaskCardExclusions"/>, in the Subtask card editor too.
/// </summary>
public enum EditorMoreItem
{
    Copy,
    CopyId,
    Archive,
    Restore,
    AddSubtaskCard,
    CreatePullRequest,
    Separator,
    Delete,
}

/// <summary>Which editor a More menu belongs to.</summary>
public enum EditorMoreMenuKind
{
    Task,
    SubtaskCard,
}

/// <summary>
/// The one More menu definition the task and Subtask card editors share (design §5.1, §5.2). The Subtask card editor
/// starts from the full list and leaves out only the items that cannot apply to a card. WinUI-free so the decision has
/// tests.
/// </summary>
public static class EditorMoreMenuRules
{
    /// <summary>Every item, in menu order: Delete… sits at the bottom, separated from the rest.</summary>
    public static IReadOnlyList<EditorMoreItem> AllItems { get; } =
    [
        EditorMoreItem.Copy,
        EditorMoreItem.CopyId,
        EditorMoreItem.Archive,
        EditorMoreItem.Restore,
        EditorMoreItem.AddSubtaskCard,
        EditorMoreItem.CreatePullRequest,
        EditorMoreItem.Separator,
        EditorMoreItem.Delete,
    ];

    /// <summary>The items that cannot apply to a Subtask card (design §5.2): Copy…, Add Subtask card, Archive / Restore.</summary>
    public static IReadOnlySet<EditorMoreItem> SubtaskCardExclusions { get; } = new HashSet<EditorMoreItem>
    {
        EditorMoreItem.Copy,
        EditorMoreItem.AddSubtaskCard,
        EditorMoreItem.Archive,
        EditorMoreItem.Restore,
    };

    /// <summary>The items an editor's More menu shows, in order.</summary>
    /// <param name="kind">The editor.</param>
    /// <param name="isPullRequestAvailable">Settings › Integrations › Azure DevOps is on (design §5.11).</param>
    public static IReadOnlyList<EditorMoreItem> ItemsFor(EditorMoreMenuKind kind, bool isPullRequestAvailable) =>
    [
        .. AllItems.Where(item =>
            !(kind == EditorMoreMenuKind.SubtaskCard && SubtaskCardExclusions.Contains(item))
            && (item != EditorMoreItem.CreatePullRequest || isPullRequestAvailable)),
    ];

    /// <summary>The item's stable AutomationId, for example <c>TaskEditor_MoreCopyIdItem</c> or <c>SubtaskEditor_MoreDeleteItem</c>.</summary>
    /// <param name="automationPrefix">The editor's AutomationId prefix, <c>TaskEditor</c> or <c>SubtaskEditor</c>.</param>
    /// <param name="item">The menu item.</param>
    public static string AutomationId(string automationPrefix, EditorMoreItem item) => automationPrefix + "_More" + item + "Item";

    /// <summary>The x:Uid whose <c>.Text</c> string is the item's label; both editors share the task editor's strings.</summary>
    public static string TextUid(EditorMoreItem item) => "TaskEditor_More" + item;
}
