using AwesomeAssertions;
using MaxPlanner.Presentation.Grid;
using Xunit;

namespace MaxPlanner.Presentation.Tests.Workspace;

/// <summary>
/// The Grid row presenter's reaction to Loaded and Unloaded (design §4.3), in the orders WinUI raises them: Loaded in
/// the layout tick, Unloaded queued, so the Unloaded of a removed and re-added container can arrive last.
/// </summary>
public sealed class GridRowAttachmentTests
{
    [Fact]
    public void A_late_unloaded_leaves_a_visible_row_attached()
    {
        // Loaded; the list moves the container (Loaded again); then the move's queued Unloaded, with the element loaded.
        Run(true, true, true).Should().Equal(GridRowAttachmentChange.Attach, GridRowAttachmentChange.None, GridRowAttachmentChange.None);
    }

    [Fact]
    public void A_row_that_left_the_tree_detaches_and_attaches_again_when_it_returns()
    {
        Run(true, false, true).Should().Equal(GridRowAttachmentChange.Attach, GridRowAttachmentChange.Detach, GridRowAttachmentChange.Attach);
    }

    [Fact]
    public void An_unloaded_without_a_loaded_before_it_changes_nothing()
    {
        Run(false, true).Should().Equal(GridRowAttachmentChange.None, GridRowAttachmentChange.Attach);
    }

    /// <summary>Applies one event per value, each the element's IsLoaded while that event is handled.</summary>
    private static List<GridRowAttachmentChange> Run(params bool[] isLoadedAtEachEvent)
    {
        var isAttached = false;
        var changes = new List<GridRowAttachmentChange>();
        foreach (var isLoaded in isLoadedAtEachEvent)
        {
            var change = GridRowAttachment.Next(isLoaded, isAttached);
            isAttached = change switch
            {
                GridRowAttachmentChange.Attach => true,
                GridRowAttachmentChange.Detach => false,
                _ => isAttached,
            };
            changes.Add(change);
        }

        return changes;
    }
}
