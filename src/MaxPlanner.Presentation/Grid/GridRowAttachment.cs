namespace MaxPlanner.Presentation.Grid;

/// <summary>What a row presenter does with its host and row subscriptions after a Loaded or Unloaded event.</summary>
internal enum GridRowAttachmentChange
{
    None,
    Attach,
    Detach,
}

/// <summary>
/// Decides when a row presenter attaches and detaches. WinUI raises Loaded during the layout tick but queues Unloaded,
/// so a container the list removes and adds again in one pass gets Loaded first and the old Unloaded after it. The
/// element's real state decides, never which event arrived; detaching on the late one would leave a visible row empty.
/// </summary>
internal static class GridRowAttachment
{
    /// <param name="isLoaded">The element's <c>IsLoaded</c> while the event is handled.</param>
    /// <param name="isAttached">The presenter already follows its host and row.</param>
    public static GridRowAttachmentChange Next(bool isLoaded, bool isAttached) =>
        isLoaded == isAttached ? GridRowAttachmentChange.None
        : isLoaded ? GridRowAttachmentChange.Attach
        : GridRowAttachmentChange.Detach;
}
