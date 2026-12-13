using System.Diagnostics;
using System.Runtime.CompilerServices;
using MaxPlanner.Presentation.Common.Services;
using Microsoft.UI.Xaml.Controls;

namespace MaxPlanner.Presentation.Common.Dialogs;

/// <summary>
/// Fills a record editor's More menu from <see cref="EditorMoreMenuRules"/>, so the task and Subtask card editors build
/// the same items with the same labels, glyphs and AutomationIds. Each editor's view model supplies what an item runs
/// (<see cref="EditorMoreAction"/>).
/// </summary>
public static class EditorMoreMenu
{
    private static readonly ConditionalWeakTable<MenuFlyout, object> Built = new();

    /// <summary>
    /// Builds the items once per flyout (a second call is a bug: it asserts in Debug and changes nothing). An item is
    /// enabled while its action can run, read when the menu opens and whenever its command's CanExecute changes, and a
    /// click checks again before it runs.
    /// </summary>
    /// <param name="flyout">The More button's flyout.</param>
    /// <param name="automationPrefix">The editor's AutomationId prefix, <c>TaskEditor</c> or <c>SubtaskEditor</c>.</param>
    /// <param name="items">The items, from <see cref="EditorMoreMenuRules.ItemsFor"/>.</param>
    /// <param name="actionFor">What an item runs in this editor; null for an item the editor has not wired.</param>
    public static void Build(MenuFlyout flyout, string automationPrefix, IReadOnlyList<EditorMoreItem> items, Func<EditorMoreItem, EditorMoreAction?> actionFor)
    {
        ArgumentNullException.ThrowIfNull(flyout);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(actionFor);
        if (!Built.TryAdd(flyout, new object()))
        {
            Debug.Fail("EditorMoreMenu.Build was called twice for the same flyout.");
            return;
        }

        var refreshes = new List<Action>();
        foreach (var item in items)
        {
            if (item == EditorMoreItem.Separator)
            {
                flyout.Items.AddSeparator();
                continue;
            }

            // Backstop only: EditorMoreMenuRulesTests checks both editors wire every item they show.
            if (actionFor(item) is not { } action)
            {
                Debug.Fail($"The {automationPrefix} More menu has no action for {item}.");
                continue;
            }

            var text = ResourceStrings.Shared.GetString(XamlResourceKeys.Text(EditorMoreMenuRules.TextUid(item)));
            var menuItem = flyout.Items.AddItem(text, EditorMoreMenuRules.AutomationId(automationPrefix, item), () => action.TryRun(), glyph: Glyph(item));
            void Refresh() => menuItem.IsEnabled = action.CanRun;
            action.Command.CanExecuteChanged += (_, _) => Refresh();
            refreshes.Add(Refresh);
        }

        flyout.Opening += (_, _) => refreshes.ForEach(refresh => refresh());
    }

    // Segoe Fluent Icons: Copy, Archive, Branch (pull request), Delete. Restore and Add Subtask card have none.
    private static string? Glyph(EditorMoreItem item) => item switch
    {
        EditorMoreItem.Copy or EditorMoreItem.CopyId => "",
        EditorMoreItem.Archive => "",
        EditorMoreItem.CreatePullRequest => "",
        EditorMoreItem.Delete => "",
        _ => null,
    };
}
