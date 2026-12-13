namespace MaxPlanner.Presentation.Board;

/// <summary>
/// When the Board changes its own scroll position. Committed data changes never do (ADR 0010, design §7.7); a new search
/// does, because it replaces the set of cards each bucket shows.
/// </summary>
internal static class BoardScrollRules
{
    // Layout rounding: a target whose edge is within this of the viewport's edge counts as inside it.
    private const double EdgeTolerance = 0.5;

    /// <summary>
    /// A changed search text (typed, replaced, or cleared) returns every bucket list to its top, so the restored or newly
    /// matched cards are read from the first one. Null and empty are the same search, because <c>x:Bind</c> turns a null
    /// string into an empty one.
    /// </summary>
    public static bool ResetsBucketScroll(string? previousSearch, string? currentSearch) =>
        !string.Equals(previousSearch ?? string.Empty, currentSearch ?? string.Empty, StringComparison.Ordinal);

    /// <summary>
    /// Design §7.7: a move keeps the Board's horizontal scroll unless the moved card has to be brought into view. While a
    /// move runs or the moved card is being focused (<paramref name="isMoveRelated"/>):
    /// <list type="bullet">
    /// <item>a request for any other element is held. When the moved card leaves its source list with focus, focus falls
    /// back to another element (such as the first bucket), and bringing that into view jumped the Board to its start;</item>
    /// <item>a request for the moved card is held when it already lies horizontally inside the Board's viewport
    /// (<paramref name="targetLeft"/> and <paramref name="targetRight"/> relative to the viewport's left edge). A card fully
    /// or partly outside it goes through, so the Board scrolls just enough to show it.</item>
    /// </list>
    /// A held request still scrolls its bucket list vertically.
    /// </summary>
    public static bool HoldsHorizontalScroll(bool isMoveRelated, bool isMovedCard, double targetLeft, double targetRight, double viewportWidth) =>
        isMoveRelated && (!isMovedCard || IsInside(targetLeft, targetRight, viewportWidth));

    /// <summary>
    /// The safety net after a move (design §7.7): when the Board's horizontal offset changed from
    /// <paramref name="startOffset"/> anyway, it goes back there if the moved card would be fully visible at that offset.
    /// <paramref name="cardLeft"/> and <paramref name="cardRight"/> are relative to the viewport's left edge at
    /// <paramref name="currentOffset"/>.
    /// </summary>
    public static bool RestoresHorizontalOffset(double startOffset, double currentOffset, double cardLeft, double cardRight, double viewportWidth)
    {
        var shift = currentOffset - startOffset;
        return Math.Abs(shift) > EdgeTolerance && IsInside(cardLeft + shift, cardRight + shift, viewportWidth);
    }

    private static bool IsInside(double left, double right, double viewportWidth) =>
        viewportWidth > 0 && left >= -EdgeTolerance && right <= viewportWidth + EdgeTolerance;
}
