namespace MaxPlanner.Presentation.Common;

/// <summary>How a copy button's glyph changes between the copy icon and the check mark.</summary>
public enum CopyGlyphSwap
{
    /// <summary>The button already shows the wanted glyph; a repeated copy only restarts the hold.</summary>
    None,

    /// <summary>Swap at once: animations are turned off in Windows.</summary>
    Instant,

    /// <summary>Cross-fade, with a short scale-in when the check mark comes in.</summary>
    Animated,
}

/// <summary>
/// The decisions of the "Copied" feedback a copy button gives (the editors' CR and task number copy icons, the Board
/// card's Task chip), kept free of WinUI so tests can check them. Values may arrive through x:Bind, which turns a null
/// string into an empty one, so null and empty mean the same.
/// </summary>
public static class CopyFeedbackRules
{
    /// <summary>How long the "Copied" hint, and a copy icon's check mark, stay before they go by themselves.</summary>
    public static readonly TimeSpan HintDuration = TimeSpan.FromSeconds(1.5);

    /// <summary>A copy icon shows only when there is a value to copy.</summary>
    public static bool CanCopy(string? text) => !string.IsNullOrEmpty(text);

    /// <summary>The hint and the announcement follow only a copy that put text on the clipboard.</summary>
    /// <param name="copiedText">The text the button copies.</param>
    /// <param name="reachedClipboard">The clipboard took the text.</param>
    public static bool ShowsFeedback(string? copiedText, bool reachedClipboard) =>
        reachedClipboard && !string.IsNullOrEmpty(copiedText);

    /// <summary>A record's Copy ID item is enabled only for a saved record whose ID text is not empty.</summary>
    /// <param name="isNew">The record is a new, unsaved draft.</param>
    /// <param name="idText">The record's Copy ID text.</param>
    public static bool CanCopyId(bool isNew, string? idText) => !isNew && !string.IsNullOrEmpty(idText);

    /// <summary>
    /// A hover-revealed copy icon is visible while the pointer is over its host, focus is inside the host, or it holds
    /// its check mark after a copy (so the "Copied" tooltip never points at an invisible icon).
    /// </summary>
    public static bool IsCopyIconRevealed(bool isPointerOver, bool isFocusWithin, bool isCheckShown) =>
        isPointerOver || isFocusWithin || isCheckShown;

    /// <summary>How the glyph changes when the button should show the check mark (<paramref name="showCheck"/>) or the copy icon.</summary>
    /// <param name="isCheckShown">The check mark is the glyph shown now.</param>
    /// <param name="showCheck">The check mark should show.</param>
    /// <param name="animationsEnabled">Windows animation effects are on (<c>UISettings.AnimationsEnabled</c>).</param>
    public static CopyGlyphSwap GlyphSwap(bool isCheckShown, bool showCheck, bool animationsEnabled) =>
        isCheckShown == showCheck ? CopyGlyphSwap.None : animationsEnabled ? CopyGlyphSwap.Animated : CopyGlyphSwap.Instant;
}
