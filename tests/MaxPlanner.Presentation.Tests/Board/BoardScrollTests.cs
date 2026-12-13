using AwesomeAssertions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Tasks;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Presentation.Board;
using MaxPlanner.Presentation.Tests.Workspace;

namespace MaxPlanner.Presentation.Tests.Board;

/// <summary>
/// When the Board moves its own scroll: a changed search returns every bucket list to its top; committed changes and
/// moves keep the scroll (design §7.7, ADR 0010).
/// </summary>
[Trait("Req", "B-07")]
public sealed class BoardScrollTests
{
    [Theory]
    [InlineData("", "a", true)]
    [InlineData("a", "ab", true)]
    [InlineData("ab", "a", true)]
    [InlineData("a", "", true)]
    [InlineData("a", null, true)]
    [InlineData("a", "a", false)]
    [InlineData("", "", false)]
    [InlineData(null, "", false)]
    [InlineData("", null, false)]
    public void Only_a_changed_search_resets_the_bucket_scroll(string? previous, string? current, bool resets)
    {
        BoardScrollRules.ResetsBucketScroll(previous, current).Should().Be(resets);
    }

    [Theory]
    [InlineData(100, 400, 1000, true)] // inside the viewport
    [InlineData(0, 1000, 1000, true)] // exactly fills it
    [InlineData(-0.4, 1000.4, 1000, true)] // layout rounding at both edges
    [InlineData(800, 1100, 1000, false)] // partly off the right edge: scroll just enough
    [InlineData(-50, 250, 1000, false)] // partly off the left edge
    [InlineData(1200, 1500, 1000, false)] // fully off-screen
    [InlineData(-600, -300, 1000, false)]
    [InlineData(0, 0, 0, false)] // not laid out yet
    public void During_a_move_the_moved_card_scrolls_the_board_only_when_it_is_not_already_in_view(double left, double right, double viewport, bool holds)
    {
        BoardScrollRules.HoldsHorizontalScroll(isMoveRelated: true, isMovedCard: true, left, right, viewport).Should().Be(holds);
    }

    [Theory]
    [InlineData(-3000, -2700)] // focus falling back to the first bucket, left of the viewport: the jump to the start
    [InlineData(100, 400)]
    [InlineData(1200, 1500)]
    public void During_a_move_any_other_target_keeps_the_horizontal_scroll(double left, double right)
    {
        BoardScrollRules.HoldsHorizontalScroll(isMoveRelated: true, isMovedCard: false, left, right, 1000).Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Without_a_move_bring_into_view_scrolls_as_usual(bool isMovedCard)
    {
        // Tab and Ctrl+Left/Right bring an off-screen bucket into view.
        BoardScrollRules.HoldsHorizontalScroll(isMoveRelated: false, isMovedCard, 1200, 1500, 1000).Should().BeFalse();
    }

    [Theory]
    [InlineData(2000, 0, 2300, 2600, 1000, true)] // jumped to the start; the card was in view at 2000
    [InlineData(2000, 2000, 300, 600, 1000, false)] // the offset did not change
    [InlineData(2000, 2000.3, 300, 600, 1000, false)] // rounding only
    [InlineData(2000, 0, 3100, 3400, 1000, false)] // the card was off-screen at the start offset: keep the scroll that shows it
    [InlineData(2000, 2200, 700, 1000, 1000, false)] // scrolled just enough to show a card partly off the right edge
    public void After_a_move_a_changed_offset_goes_back_only_when_the_card_was_in_view_there(
        double start, double current, double cardLeft, double cardRight, double viewport, bool restores)
    {
        BoardScrollRules.RestoresHorizontalOffset(start, current, cardLeft, cardRight, viewport).Should().Be(restores);
    }

    [Fact]
    public void Typing_and_clearing_a_search_asks_for_a_reset_after_the_buckets_show_its_cards()
    {
        using var h = BoardMoveTests.Board(out var board, "Match one", "Hidden", "Match two");
        var counts = new List<int>();
        board.BucketScrollResetRequested += (_, _) => counts.Add(board.Buckets[0].Cards.Count);

        board.SearchText = "match";
        h.Settle();
        board.SearchText = string.Empty;
        h.Settle();

        counts.Should().Equal([2, 3], "the request arrives after each search's cards were bound");
    }

    [Fact]
    public void Committed_changes_and_an_unchanged_search_keep_the_bucket_scroll()
    {
        using var h = BoardMoveTests.Board(out var board, "Match one", "Hidden");
        board.SearchText = "match";
        h.Settle();
        var requests = 0;
        board.BucketScrollResetRequested += (_, _) => requests++;

        h.External(u => u.Tasks.CreateTask.ExecuteAsync(
            new(OperationId.New(), new TaskId(Guid.NewGuid()), new TaskContentDraft("Match three", "Service", null, null, [], null, Domain.Fields.CustomValue.NoValues), board.Buckets[0].StatusId),
            TestContext.Current.CancellationToken));
        board.SearchText = "match";
        h.Settle();

        board.Buckets[0].Cards.Select(c => c.Title).Should().BeEquivalentTo(["Match one", "Match three"]);
        requests.Should().Be(0, "ADR 0010: committed changes keep the scroll");
    }

    [Fact]
    public void A_move_is_in_progress_until_its_focus_request_was_raised()
    {
        using var h = BoardMoveTests.Board(out var board, "Moves");
        var card = board.Buckets[0].Cards.Single();
        bool? inProgressAtFocus = null;
        var changes = new List<bool>();
        board.FocusRequested += (_, _) => inProgressAtFocus = board.IsMoveInProgress;
        board.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BoardPageViewModel.IsMoveInProgress))
            {
                changes.Add(board.IsMoveInProgress);
            }
        };

        var move = board.MoveToAdjacentBucketAsync(card, 1);
        board.IsMoveInProgress.Should().BeTrue();
        h.Await(move).Should().BeTrue();

        inProgressAtFocus.Should().BeTrue("the view keeps its horizontal scroll while it focuses the moved card");
        board.IsMoveInProgress.Should().BeFalse();
        changes.Should().Equal([true, false], "the view captures the Board's offset when the move starts");
    }
}
