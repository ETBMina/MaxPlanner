using AwesomeAssertions;
using MaxPlanner.Application.Settings;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Presentation.Board;
using MaxPlanner.Presentation.Common;
using MaxPlanner.Presentation.SubtaskCards;
using MaxPlanner.Presentation.Tasks;
using MaxPlanner.Presentation.Tests.Testing;
using MaxPlanner.Presentation.Workspace;

namespace MaxPlanner.Presentation.Tests.Workspace;

/// <summary>
/// A copy button's feedback: a copy that reached the clipboard is announced as "Copied {text}" and lets the button show
/// its "Copied" hint; a copy the clipboard refused, or with nothing to copy, gives no feedback.
/// </summary>
public sealed class CopyFeedbackTests
{
    [Theory]
    [InlineData("RP-116", true, true)]
    [InlineData("RP-116", false, false)]
    [InlineData("", true, false)]
    [InlineData(null, true, false)]
    public void Feedback_follows_only_a_copy_that_reached_the_clipboard(string? text, bool reachedClipboard, bool shown) =>
        CopyFeedbackRules.ShowsFeedback(text, reachedClipboard).Should().Be(shown);

    [Theory]
    [InlineData(false, "CR-1 - 0042", true)]
    [InlineData(true, "CR-1 - 0042", false)]
    [InlineData(false, "", false)]
    [InlineData(false, null, false)]
    public void Copy_id_is_offered_only_for_a_saved_record_with_id_text(bool isNew, string? idText, bool offered) =>
        CopyFeedbackRules.CanCopyId(isNew, idText).Should().Be(offered);

    [Fact]
    public void The_hint_closes_by_itself_after_one_and_a_half_seconds() =>
        CopyFeedbackRules.HintDuration.Should().Be(TimeSpan.FromSeconds(1.5));

    [Theory]
    [InlineData("RP-116", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_copy_icon_shows_only_with_a_value_to_copy(string? text, bool shown) =>
        CopyFeedbackRules.CanCopy(text).Should().Be(shown);

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    public void A_copy_icon_is_revealed_by_hover_focus_or_its_check_mark(bool isPointerOver, bool isFocusWithin, bool isCheckShown, bool revealed) =>
        CopyFeedbackRules.IsCopyIconRevealed(isPointerOver, isFocusWithin, isCheckShown).Should().Be(revealed);

    [Theory]
    [InlineData(false, true, true, CopyGlyphSwap.Animated)]
    [InlineData(false, true, false, CopyGlyphSwap.Instant)]
    [InlineData(true, false, true, CopyGlyphSwap.Animated)]
    [InlineData(true, false, false, CopyGlyphSwap.Instant)]
    [InlineData(true, true, true, CopyGlyphSwap.None)]
    [InlineData(false, false, true, CopyGlyphSwap.None)]
    public void The_check_mark_animates_unless_animations_are_off_and_a_repeated_copy_does_not_restart_it(
        bool isCheckShown, bool showCheck, bool animationsEnabled, CopyGlyphSwap swap) =>
        CopyFeedbackRules.GlyphSwap(isCheckShown, showCheck, animationsEnabled).Should().Be(swap);

    [Fact]
    public void The_subtask_card_editor_copies_its_parents_numbers_and_its_copy_id()
    {
        SubtaskCardId card = default;
        using var h = WorkspaceHarness.Create(async s =>
        {
            var cr = await s.CrAsync("CR-1067", "Card limits API");
            card = await s.CardAsync(await s.TaskAsync(null, cr: cr), "Design review");
        });
        h.Strings.With("TaskEditor_CopyCrNumberName", "Copy CR number {0}").With("TaskEditor_CopyTaskNumberName", "Copy task number {0}")
            .With("Copy_Announcement", "Copied {0}");
        var announced = Record(h.Workspace.Context);
        using var editor = SubtaskCardEditorViewModel.ForCard(h.Workspace.Context, card);
        var model = h.Store.SubtaskCards.Lookup(card).Value;

        editor.CopyCrNumberName.Should().Be("Copy CR number CR-1067");
        editor.CopyTaskNumberName.Should().Be("Copy task number 0042");
        editor.IsMoreMenuEnabled.Should().BeTrue();
        editor.CanCopyId.Should().BeTrue();
        editor.CopyIdText.Should().Be(CopyIdFormatter.Apply(h.Store.CurrentWorkflow?.Defaults.CopyIdFormat, CopyIdValues.From(model)));

        editor.AnnounceCopiedCommand.Execute("CR-1067");
        announced.Should().Equal(new Announcement("Copied CR-1067", false));
    }

    [Fact]
    public void A_new_subtask_card_has_no_copy_id_and_no_more_menu()
    {
        TaskId parent = default;
        using var h = WorkspaceHarness.Create(async s => parent = await s.TaskAsync("Parent"));
        using var editor = SubtaskCardEditorViewModel.ForNewCard(h.Workspace.Context, parent);

        editor.IsMoreMenuEnabled.Should().BeFalse();
        editor.CanCopyId.Should().BeFalse();
        editor.CopyIdText.Should().BeEmpty();
        editor.CopyCrNumberName.Should().BeEmpty("an unlinked parent has no CR number to copy");
    }

    [Fact]
    public void The_board_task_chip_announces_the_task_number_and_the_menu_the_id()
    {
        using var h = BoardWithLinkedTask(out var task);
        h.Strings.With("Copy_Announcement", "Copied {0}");
        var announced = Record(h.Workspace.Context);
        using var board = new BoardPageViewModel(h.Workspace.Context, _ => true);
        var card = Card(h, board, task);

        board.CopyTaskNumber(card).Should().BeTrue();
        announced.Should().Equal(new Announcement("Copied 0042", false));

        board.CopyId(card);
        announced.Should().Equal(new Announcement("Copied 0042", false), new Announcement("Copied CR-1067 - 0042", false));
    }

    [Fact]
    public void A_copy_the_clipboard_refused_is_neither_hinted_nor_announced()
    {
        using var h = BoardWithLinkedTask(out var task);
        var announced = Record(h.Workspace.Context);
        using var board = new BoardPageViewModel(h.Workspace.Context, _ => false);
        var card = Card(h, board, task);

        board.CopyTaskNumber(card).Should().BeFalse();
        board.CopyId(card);

        announced.Should().BeEmpty();
    }

    [Fact]
    public void A_card_without_a_task_number_has_no_number_to_copy()
    {
        TaskId task = default;
        using var h = WorkspaceHarness.Create(async s => task = await s.TaskAsync("Unlinked"));
        BoardMoveTests.Templates(h);
        var announced = Record(h.Workspace.Context);
        using var board = new BoardPageViewModel(h.Workspace.Context, _ => true);

        board.CopyTaskNumber(Card(h, board, task)).Should().BeFalse();

        announced.Should().BeEmpty();
    }

    [Fact]
    public void The_task_editor_announces_a_copied_number_and_ignores_a_failed_copy()
    {
        TaskId id = default;
        using var h = WorkspaceHarness.Create(async s => id = await s.TaskAsync("Card limits"));
        h.Strings.With("Copy_Announcement", "Copied {0}");
        var announced = Record(h.Workspace.Context);
        using var editor = new TaskEditorViewModel(h.Workspace.Context, id, initialStatus: null);

        editor.ReportCopied("RP-116", reachedClipboard: false).Should().BeFalse();
        editor.ReportCopied(string.Empty, reachedClipboard: true).Should().BeFalse();
        announced.Should().BeEmpty();

        editor.ReportCopied("RP-116", reachedClipboard: true).Should().BeTrue();
        announced.Should().Equal(new Announcement("Copied RP-116", false));
    }

    private static WorkspaceHarness BoardWithLinkedTask(out TaskId task)
    {
        TaskId created = default;
        var h = WorkspaceHarness.Create(async s =>
        {
            var cr = await s.CrAsync("CR-1067", "Card limits API");
            created = await s.TaskAsync(null, cr: cr);
        });
        BoardMoveTests.Templates(h);
        task = created;
        return h;
    }

    private static BoardCardViewModel Card(WorkspaceHarness h, BoardPageViewModel board, TaskId task)
    {
        h.PumpUntil(() => board.State == ViewState.Populated);
        h.Settle();
        return board.Buckets.SelectMany(b => b.Cards).Single(c => c.TaskId == task);
    }

    private static List<Announcement> Record(WorkspaceContext context)
    {
        var announced = new List<Announcement>();
        context.Announced += (_, a) => announced.Add(a);
        return announced;
    }
}
