using AwesomeAssertions;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Presentation.Common.Dialogs;
using MaxPlanner.Presentation.SubtaskCards;
using MaxPlanner.Presentation.Tasks;
using MaxPlanner.Presentation.Tests.Testing;
using MaxPlanner.Presentation.Workspace;

namespace MaxPlanner.Presentation.Tests.Workspace;

/// <summary>
/// Design §5.1, §5.2: the task and Subtask card editors wire every item their shared More menu shows, so an item added
/// to <see cref="EditorMoreMenuRules"/> without an action fails here instead of in the running app.
/// </summary>
public sealed class EditorMoreActionTests
{
    [Fact]
    public void The_task_editor_wires_every_item_its_more_menu_shows()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Card limits"));
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, initialStatus: null);

        foreach (var item in Shown(EditorMoreMenuKind.Task))
        {
            editor.MoreActionFor(item, _ => true).Should().NotBeNull($"the task editor's More menu shows {item}");
        }
    }

    [Fact]
    public void The_subtask_card_editor_wires_every_item_its_more_menu_shows()
    {
        SubtaskCardId card = default;
        using var h = WorkspaceHarness.Create(async s => card = await s.CardAsync(await s.TaskAsync("Parent"), "Card"));
        using var editor = SubtaskCardEditorViewModel.ForCard(h.Workspace.Context, card);

        foreach (var item in Shown(EditorMoreMenuKind.SubtaskCard))
        {
            editor.MoreActionFor(item, _ => true).Should().NotBeNull($"the Subtask card editor's More menu shows {item}");
        }
    }

    [Fact]
    public void Copy_id_on_a_subtask_card_copies_and_announces_the_cards_id_text()
    {
        SubtaskCardId card = default;
        using var h = WorkspaceHarness.Create(async s =>
        {
            var cr = await s.CrAsync("CR-1067", "Card limits API");
            card = await s.CardAsync(await s.TaskAsync(null, cr: cr), "Design review");
        });
        h.Strings.With("Copy_Announcement", "Copied {0}");
        var announced = new List<Announcement>();
        h.Workspace.Context.Announced += (_, a) => announced.Add(a);
        using var editor = SubtaskCardEditorViewModel.ForCard(h.Workspace.Context, card);
        var copied = new List<string>();

        editor.MoreActionFor(EditorMoreItem.CopyId, text => { copied.Add(text); return true; })!.TryRun().Should().BeTrue();

        copied.Should().Equal(editor.CopyIdText);
        announced.Should().Equal(new Announcement("Copied " + editor.CopyIdText, false));
    }

    [Fact]
    public void An_item_whose_condition_fails_neither_enables_nor_runs()
    {
        TaskId parent = default;
        using var h = WorkspaceHarness.Create(async s => parent = await s.TaskAsync("Parent"));
        using var editor = SubtaskCardEditorViewModel.ForNewCard(h.Workspace.Context, parent);
        var copied = new List<string>();

        var copyId = editor.MoreActionFor(EditorMoreItem.CopyId, text => { copied.Add(text); return true; })!;

        copyId.CanRun.Should().BeFalse("a new card has no Copy ID yet");
        copyId.TryRun().Should().BeFalse();
        copied.Should().BeEmpty();
        editor.MoreActionFor(EditorMoreItem.Delete, _ => true)!.CanRun.Should().BeFalse("a new card cannot be deleted");
    }

    private static IEnumerable<EditorMoreItem> Shown(EditorMoreMenuKind kind) =>
        EditorMoreMenuRules.ItemsFor(kind, isPullRequestAvailable: true).Where(item => item != EditorMoreItem.Separator);
}
