using System.ComponentModel;
using MaxPlanner.Presentation.Common.Controls;
using MaxPlanner.Presentation.Common.Services;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using MaxPlanner.Presentation.Common;

namespace MaxPlanner.Presentation.Board;

/// <summary>
/// The Board page view. Code-behind handles view mechanics only (AGENTS §4): bucket widths per breakpoint,
/// drag visuals and the drop index, keyboard routing, the card menu, focus after a move, and the S-breakpoint
/// bucket scroll. Every move and command is run by <see cref="BoardPageViewModel"/>.
/// </summary>
public sealed partial class BoardPageView : UserControl, Shell.IPageView
{
    private readonly HashSet<FrameworkElement> _buckets = [];
    private readonly Dictionary<BoardBucketViewModel, BoardCardList> _lists = [];
    private BoardLayout? _layout;

    // A breakpoint change that arrives while the navigation pane slides waits for the slide to end (OnPaneSlide).
    private bool _isPaneSliding;
    private double? _pendingWidth;
    private BoardCardViewModel? _dragged;
    private BoardBucketViewModel? _dragSource;

    // Drop feedback (design §4.2): the list under the drag, its scroller, and the last list-local pointer Y.
    private BoardCardList? _feedbackList;
    private ScrollViewer? _feedbackScroller;
    private double _feedbackPointerY;

    // Drag edge auto-scroll: depth into the edge zone, signed by direction (-1..1), per axis.
    private const double AutoScrollZone = 56;
    private const double AutoScrollMaxStep = 18;
    private const double SmallPageThreshold = 40;
    private DispatcherQueueTimer? _autoScrollTimer;
    private double _horizontalDepth;
    private double _verticalDepth;
    private ScrollViewer? _verticalScroller;
    private double _pageProgress;

    // Design §7.7: the moved card while focus is being placed on it (BoardScrollRules.HoldsHorizontalScroll), with a
    // fallback timer that ends that state when no bring-into-view request for the card arrives.
    private static readonly TimeSpan MovedCardFocusTimeout = TimeSpan.FromSeconds(1);
    private BoardCardViewModel? _focusingMovedCard;
    private DispatcherQueueTimer? _movedCardFocusTimer;

    // Design §7.7 safety net: the Board's horizontal offset when the move started, and the moved card's container.
    private double? _moveStartOffset;
    private Control? _movedCardContainer;

    // A search changed while the page was hidden: its bucket lists return to the top when it is shown.
    private bool _isHidden;
    private bool _hasPendingBucketScrollReset;

    public BoardPageView(BoardPageViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        PageLayout.OnWidthChanged(this, OnWidthChanged);
        ViewModel.FocusRequested += OnFocusRequested;
        ViewModel.BucketScrollResetRequested += OnBucketScrollResetRequested;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        BucketPicker.SelectedItem = ViewModel.SelectedBucket;

        // A bring-into-view request bubbles from a card through its bucket list's scroller (which scrolls it vertically)
        // to the Board's horizontal scroller; during a move it stops here, so the Board keeps its horizontal offset.
        BucketsHost.BringIntoViewRequested += OnBucketsBringIntoViewRequested;

        // Edge auto-scroll watches drag events that bucket lists may already have handled.
        BucketsScroller.AddHandler(DragOverEvent, new DragEventHandler(OnScrollerDragOver), true);
        BucketsScroller.AddHandler(DragLeaveEvent, new DragEventHandler(OnScrollerDragLeave), true);
        BucketsScroller.AddHandler(DropEvent, new DragEventHandler((_, _) => StopAutoScroll()), true);

        // Runs when the dataset closes and the view is dropped; a page switch only hides the view (OnHidden).
        Unloaded += (_, _) =>
        {
            StopAutoScroll();
            ClearDropFeedback();
            _movedCardFocusTimer?.Stop();
            SetFocusingMovedCard(null);
        };
    }

    public BoardPageViewModel ViewModel { get; }

    /// <summary>The ID-row priority glyph in the priority color (design §4.2 item 3).</summary>
    public static Style PriorityGlyphStyle(PriorityLevel level) => Resource("BoardPriority" + LevelKey(level) + "GlyphStyle");

    /// <summary>The checklist count and bar use the success color once every item is done (with the double-check glyph).</summary>
    public static Style ChecklistTextStyle(bool isComplete) => Resource(isComplete ? "BoardChecklistCompleteTextStyle" : "BoardChecklistTextStyle");

    public static Style ChecklistBarStyle(bool isComplete) => Resource(isComplete ? "BoardChecklistCompleteBarStyle" : "DefaultProgressBarStyle");

    private static string LevelKey(PriorityLevel level) => level switch
    {
        PriorityLevel.Level1 => "Level1",
        PriorityLevel.Level2 => "Level2",
        PriorityLevel.Lowest => "Lowest",
        _ => "Mid",
    };

    private static Style Resource(string key) => (Style)Microsoft.UI.Xaml.Application.Current.Resources[key];

    /// <summary>Design §4.2: 60% opacity while the card is being moved; the "Moving" caption says it in text.</summary>
    public static double MovingOpacity(bool isMoving) => isMoving ? 0.6 : 1.0;

    /// <summary>The card body's ⋯ button row (<see cref="BoardCardLayout.MenuRow"/>).</summary>
    public static int CardMenuRow(bool hasIdRow) => BoardCardLayout.MenuRow(hasIdRow);

    /// <summary>The title's column span (<see cref="BoardCardLayout.TitleColumnSpan"/>).</summary>
    public static int CardTitleColumnSpan(bool hasIdRow) => BoardCardLayout.TitleColumnSpan(hasIdRow);

    /// <summary>The gap row below the ID row (<see cref="BoardCardLayout.IdRowGap"/>).</summary>
    public static GridLength CardIdRowGap(bool hasIdRow) => new(BoardCardLayout.IdRowGap(hasIdRow));

    /// <inheritdoc/>
    public FrameworkElement HeaderElement => HeaderRoot;

    /// <inheritdoc/>
    public FrameworkElement? ContentElement => PageContent;

    public void FocusTitle() => HeaderRoot.FocusTitle();

    /// <inheritdoc/>
    public bool FocusSearch()
    {
        SearchBox.FocusSearch();
        return true;
    }

    /// <inheritdoc/>
    public void OnShown()
    {
        _isHidden = false;
        PageContent.OnPageShown();
        if (_hasPendingBucketScrollReset)
        {
            _hasPendingBucketScrollReset = false;
            ScrollBucketsToTop();
        }
    }

    /// <inheritdoc/>
    public void OnHidden()
    {
        _isHidden = true;
        StopAutoScroll();
        ClearDropFeedback();
        PageContent.OnPageHidden();
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnBucketLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement bucket && _buckets.Add(bucket))
        {
            bucket.Width = BucketWidth;
        }
    }

    private void OnBucketUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement bucket)
        {
            _buckets.Remove(bucket);
        }
    }

    private void OnListLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is BoardCardList { DataContext: BoardBucketViewModel bucket } list)
        {
            _lists[bucket] = list;
        }
    }

    private void OnListUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is BoardCardList { DataContext: BoardBucketViewModel bucket } list && _lists.TryGetValue(bucket, out var known) && known == list)
        {
            _lists.Remove(bucket);
        }
    }

    // L until the first layout is applied: buckets that load before it get the L width.
    private double BucketWidth => _layout?.BucketWidth ?? BoardLayout.ForWidth(double.MaxValue).BucketWidth;

    private bool IsSmall => _layout?.IsSmall ?? false;

    /// <inheritdoc/>
    public void OnPaneSlide(bool isSliding)
    {
        _isPaneSliding = isSliding;
        if (!isSliding && _pendingWidth is { } width)
        {
            _pendingWidth = null;
            ApplyBreakpoint(LayoutFor(width));
        }
    }

    private void OnWidthChanged(double width)
    {
        // A breakpoint change relays out every bucket and its cards (about 100 ms with a few hundred cards). While
        // the navigation pane slides, the width changes every frame, so a change waits for the end of the slide and
        // the motion does not stall; otherwise it applies at once. Within a breakpoint nothing changes.
        var layout = LayoutFor(width);
        if (_isPaneSliding && _layout is { } current && layout != current)
        {
            _pendingWidth = width;
            return;
        }

        _pendingWidth = null;
        ApplyBreakpoint(layout);
    }

    private BoardLayout LayoutFor(double width) => BoardLayout.ForWidth(width, PagePadding.WindowWidth(this, width));

    private void ApplyBreakpoint(BoardLayout layout)
    {
        // Design §4.2: L 300 epx buckets, M 280, S one full readable bucket per viewport (no bucket shrinks
        // below a readable width; the bucket picker and the horizontal scroll reach the others).
        // Setting these properties invalidates the whole Board's layout even when the values are unchanged, so a
        // width change within a breakpoint (a window resize, the navigation pane sliding) must not touch them.
        var previous = _layout;
        if (layout == previous)
        {
            return;
        }

        _layout = layout;
        if (layout.SidePadding != previous?.SidePadding || layout.HeaderTop != previous?.HeaderTop || layout.HeaderBottom != previous?.HeaderBottom)
        {
            var padding = layout.SidePadding;
            HeaderRoot.HeaderPadding = new Thickness(padding, layout.HeaderTop, padding, layout.HeaderBottom);

            // ItemsControl's default template ignores Padding, so the inset is a margin inside the scroller.
            BucketsHost.Margin = new Thickness(padding, 0, padding - 12, 12);
        }

        if (layout.IsSmall != previous?.IsSmall)
        {
            ChipsBar.IsCompact = layout.IsSmall;
            BucketsScroller.HorizontalSnapPointsType = layout.IsSmall ? SnapPointsType.MandatorySingle : SnapPointsType.None;
            BucketPickerRow.Visibility = layout.IsSmall ? Visibility.Visible : Visibility.Collapsed;
        }

        if (layout.BucketWidth != previous?.BucketWidth)
        {
            foreach (var bucket in _buckets)
            {
                bucket.Width = layout.BucketWidth;
            }
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardPageViewModel.IsMoveInProgress))
        {
            OnMoveInProgressChanged();
            return;
        }

        if (e.PropertyName != nameof(BoardPageViewModel.SelectedBucket))
        {
            return;
        }

        if (!Equals(BucketPicker.SelectedItem, ViewModel.SelectedBucket))
        {
            BucketPicker.SelectedItem = ViewModel.SelectedBucket;
        }

        if (IsSmall && ViewModel.SelectedBucket is { } selected)
        {
            ScrollToBucket(selected);
        }
    }

    // Not a two-way SelectedItem: a null selection must not clear the view model's bucket.
    private void OnBucketPickerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BucketPicker.SelectedItem is BoardBucketViewModel bucket)
        {
            ViewModel.SelectedBucket = bucket;
        }
    }

    private void ScrollToBucket(BoardBucketViewModel bucket)
    {
        var index = ViewModel.Buckets.IndexOf(bucket);
        if (index >= 0)
        {
            // Design §9: no scroll animation when Windows animations are turned off.
            BucketsScroller.ChangeView(index * (BucketWidth + 12), null, null, disableAnimation: !Common.Services.MotionSettings.AnimationsEnabled);
        }
    }

    private void OnBucketAddClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoardBucketViewModel bucket })
        {
            ViewModel.NewTaskAsync(bucket).Forget();
        }
    }

    // ----- Card menu (design §4.2): the ⋯ button, right-click, Shift+F10, and the Application key. -----
    private void OnCardMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoardCardViewModel card } button)
        {
            BuildMenu(card).ShowAt(button);
        }
    }

    private void OnCardContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (FindContainer(args.OriginalSource as DependencyObject) is not { Content: BoardCardViewModel card } container)
        {
            return;
        }

        args.Handled = true;
        var menu = BuildMenu(card);
        if (args.TryGetPosition(container, out var point))
        {
            menu.ShowAt(container, point);
        }
        else
        {
            menu.ShowAt(container);
        }
    }

    private MenuFlyout BuildMenu(BoardCardViewModel card)
    {
        var strings = ResourceStrings.Shared;
        var menu = new MenuFlyout();

        // The card's CR link is not a tab stop inside the list, so the menu is its keyboard route (design §7.3).
        foreach (var item in BoardCardMenuRules.ItemsFor(card.IsTask, card.HasCrReference, ViewModel.IsPullRequestAvailable))
        {
            switch (item)
            {
                case BoardCardMenuItem.Open:
                    menu.Items.AddItem(strings.GetString("Board_MenuOpen"), "Board_MenuOpenItem", () => ViewModel.OpenAsync(card).Forget(), glyph: "");
                    break;
                case BoardCardMenuItem.OpenParent:
                    menu.Items.AddItem(strings.GetString("Board_MenuOpenParent"), "Board_MenuOpenParentItem", () => ViewModel.OpenParentAsync(card).Forget());
                    break;
                case BoardCardMenuItem.OpenCr:
                    menu.Items.AddItem(strings.GetString("Board_MenuOpenCr"), "Board_MenuOpenCrItem", () => ViewModel.OpenCrAsync(card).Forget());
                    break;
                case BoardCardMenuItem.MoveTo:
                    menu.Items.Add(MoveToMenu(card));
                    break;
                case BoardCardMenuItem.MoveUp:
                    menu.Items.AddItem(strings.GetString("Board_MenuMoveUp"), "Board_MenuMoveUpItem", () => ViewModel.MoveWithinBucketAsync(card, -1).Forget(), isEnabled: ViewModel.CanMoveUp(card), glyph: "");
                    break;
                case BoardCardMenuItem.MoveDown:
                    menu.Items.AddItem(strings.GetString("Board_MenuMoveDown"), "Board_MenuMoveDownItem", () => ViewModel.MoveWithinBucketAsync(card, 1).Forget(), isEnabled: ViewModel.CanMoveDown(card), glyph: "");
                    break;
                case BoardCardMenuItem.Separator:
                    menu.Items.AddSeparator();
                    break;
                case BoardCardMenuItem.Copy:
                    menu.Items.AddItem(strings.GetString("Board_MenuCopy"), "Board_MenuCopyItem", () => ViewModel.CopyAsync(card).Forget(), glyph: "");
                    break;
                case BoardCardMenuItem.CopyId:
                    menu.Items.AddItem(strings.GetString("Board_MenuCopyId"), "Board_MenuCopyIdItem", () => ViewModel.CopyId(card), glyph: "");
                    break;
                case BoardCardMenuItem.AddSubtaskCard:
                    menu.Items.AddItem(strings.GetString("Board_MenuAddSubtaskCard"), "Board_MenuAddSubtaskCardItem", () => ViewModel.AddSubtaskCardAsync(card).Forget(), glyph: "");
                    break;
                case BoardCardMenuItem.Archive:
                    menu.Items.AddItem(strings.GetString("Board_MenuArchive"), "Board_MenuArchiveItem", () => ViewModel.ArchiveAsync(card).Forget(), glyph: "");
                    break;
                case BoardCardMenuItem.CreatePullRequest:
                    menu.Items.AddItem(strings.GetString("Board_MenuCreatePullRequest"), "Board_MenuCreatePullRequestItem", () => ViewModel.CreatePullRequestAsync(card).Forget(), glyph: "");
                    break;
                case BoardCardMenuItem.Delete:
                    menu.Items.AddItem(strings.GetString("Board_MenuDelete"), "Board_MenuDeleteItem", () => ViewModel.DeleteAsync(card).Forget(), glyph: "");
                    break;
                default:
                    break;
            }
        }

        return menu;
    }

    private MenuFlyoutSubItem MoveToMenu(BoardCardViewModel card)
    {
        var strings = ResourceStrings.Shared;
        var moveTo = new MenuFlyoutSubItem { Text = strings.GetString("Board_MenuMoveTo") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(moveTo, "Board_MenuMoveToItem");
        foreach (var bucket in ViewModel.Buckets)
        {
            var target = new MenuFlyoutSubItem { Text = bucket.Name };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(target, "Board_MenuMoveTo_" + bucket.StatusId.Value.ToString("N"));
            // B-07: while filtered Top/Bottom address the full bucket and same-bucket reordering is off.
            var enabled = !ViewModel.IsFiltered || ViewModel.BucketOf(card) != bucket;
            target.Items.AddItem(strings.GetString("Board_MenuTopOfBucket"), "Board_MenuTop_" + bucket.StatusId.Value.ToString("N"), () => ViewModel.MoveToBucketAsync(card, bucket, BoardEdge.Top).Forget(), enabled);
            target.Items.AddItem(strings.GetString("Board_MenuBottomOfBucket"), "Board_MenuBottom_" + bucket.StatusId.Value.ToString("N"), () => ViewModel.MoveToBucketAsync(card, bucket, BoardEdge.Bottom).Forget(), enabled);

            moveTo.Items.Add(target);
        }

        return moveTo;
    }

    private void OnCardCrLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoardCardViewModel card })
        {
            ViewModel.OpenCrAsync(card).Forget();
        }
    }

    // The Task chip copies the task number it shows (design §4.2 item 3; the menu's Copy ID copies the formatted ID) and
    // shows "Copied" at the chip. The chip handles the press, so the card neither opens nor starts a drag.
    private void OnCardTaskChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoardCardViewModel card } chip && ViewModel.CopyTaskNumber(card))
        {
            CopyFeedback.Show(chip);
        }
    }

    private void OnCardParentLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BoardCardViewModel card })
        {
            ViewModel.OpenParentAsync(card).Forget();
        }
    }

    // A click anywhere on the card that is not a drag or a child control's press, or UIA Invoke.
    private void OnCardInvoked(object? sender, BoardCardViewModel card) => ViewModel.OpenAsync(card).Forget();

    // ----- Keyboard (design §7.3) -----
    private void OnListPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not BoardCardList { DataContext: BoardBucketViewModel bucket } || FindContainer(e.OriginalSource as DependencyObject) is not { Content: BoardCardViewModel card })
        {
            return;
        }

        var alt = IsDown(VirtualKey.Menu);
        var shift = IsDown(VirtualKey.Shift);
        var control = IsDown(VirtualKey.Control);
        switch (e.Key)
        {
            case VirtualKey.Left or VirtualKey.Right when alt && shift:
                e.Handled = true;
                ViewModel.MoveToAdjacentBucketAsync(card, e.Key == VirtualKey.Left ? -1 : 1).Forget();
                break;
            case VirtualKey.Up or VirtualKey.Down when alt && shift:
                e.Handled = true;
                ViewModel.MoveWithinBucketAsync(card, e.Key == VirtualKey.Up ? -1 : 1).Forget();
                break;
            case VirtualKey.Left or VirtualKey.Right when control:
                e.Handled = true;
                FocusAdjacentBucket(bucket, bucket.Cards.IndexOf(card), e.Key == VirtualKey.Left ? -1 : 1);
                break;
            case VirtualKey.Enter when !alt && !control && !shift:
                e.Handled = true;
                ViewModel.OpenAsync(card).Forget();
                break;

            // Space opens only from the card itself, so a focused checkbox on the card keeps its toggle (§7.3).
            case VirtualKey.Space when !alt && !control && !shift && e.OriginalSource is BoardCardContainer:
                e.Handled = true;
                ViewModel.OpenAsync(card).Forget();
                break;
            case VirtualKey.Delete:
                e.Handled = true;
                ViewModel.DeleteAsync(card).Forget();
                break;
            case VirtualKey.D when control:
                e.Handled = true;
                ViewModel.CopyAsync(card).Forget();
                break;
            default:
                break;
        }
    }

    // Design §7.3 Ctrl+Left/Right: the adjacent bucket at the same index, clamped.
    private void FocusAdjacentBucket(BoardBucketViewModel bucket, int index, int direction)
    {
        var target = ViewModel.Buckets.IndexOf(bucket) + direction;
        if (target < 0 || target >= ViewModel.Buckets.Count || !_lists.TryGetValue(ViewModel.Buckets[target], out var list))
        {
            return;
        }

        if (IsSmall)
        {
            ViewModel.SelectedBucket = ViewModel.Buckets[target];
        }

        var cards = ViewModel.Buckets[target].Cards;
        if (cards.Count == 0)
        {
            list.Focus(FocusState.Keyboard);
            return;
        }

        FocusCard(list, cards[Math.Clamp(index, 0, cards.Count - 1)]);
    }

    private void OnFocusRequested(object? sender, BoardFocusRequest request)
    {
        if (IsSmall)
        {
            ViewModel.SelectedBucket = request.Bucket;
        }

        if (_lists.TryGetValue(request.Bucket, out var list))
        {
            FocusCard(list, request.Card, isMovedCard: true);
        }
    }

    // Design §7.7: focus follows the moved card; scrolling happens only to bring it into view. While a moved card is
    // being focused, the Board scrolls sideways only if the card is not already in view (OnBucketsBringIntoViewRequested).
    private void FocusCard(BoardCardList list, BoardCardViewModel card, bool isMovedCard = false)
    {
        SetFocusingMovedCard(isMovedCard ? card : null);
        list.ScrollIntoView(card);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (list.ContainerFromItem(card) is not Control container)
            {
                // No container to focus, so no bring-into-view request will follow.
                if (_focusingMovedCard == card)
                {
                    _focusingMovedCard = null;
                }

                return;
            }

            container.Focus(FocusState.Keyboard);
            if (isMovedCard)
            {
                _movedCardContainer = container;
                BucketsScroller.LayoutUpdated -= OnMovedCardLaidOut;
                BucketsScroller.LayoutUpdated += OnMovedCardLaidOut;
            }
        });
    }

    // The moved card stays "being focused" until its own bring-into-view request was handled (OnBucketsBringIntoViewRequested).
    // Focus may raise that request on a later layout tick, so the state does not end on a dispatcher turn. The timer ends
    // the whole move (focus state and offset safety net) whether or not that request arrived, so nothing can stay on.
    private void SetFocusingMovedCard(BoardCardViewModel? card)
    {
        _focusingMovedCard = card;
        _movedCardFocusTimer?.Stop();
        if (card is null)
        {
            EndMoveScroll();
            return;
        }

        if (_movedCardFocusTimer is null)
        {
            _movedCardFocusTimer = DispatcherQueue.CreateTimer();
            _movedCardFocusTimer.Interval = MovedCardFocusTimeout;
            _movedCardFocusTimer.IsRepeating = false;
            _movedCardFocusTimer.Tick += (_, _) =>
            {
                RestoreMoveStartOffset();
                _focusingMovedCard = null;
                EndMoveScroll();
            };
        }

        _movedCardFocusTimer.Start();
    }

    // Design §7.7 safety net: the Board's offset when a move starts.
    private void OnMoveInProgressChanged()
    {
        if (ViewModel.IsMoveInProgress)
        {
            _moveStartOffset = BucketsScroller.HorizontalOffset;
        }
        else if (_focusingMovedCard is null && _movedCardFocusTimer?.IsRunning != true)
        {
            // Failed, or saved but hidden by the search: there is no card to focus.
            EndMoveScroll();
        }
    }

    private void OnMovedCardLaidOut(object? sender, object e)
    {
        BucketsScroller.LayoutUpdated -= OnMovedCardLaidOut;
        RestoreMoveStartOffset();
    }

    // If the Board's horizontal offset changed during the move anyway, it goes back to where the move started when the
    // moved card is fully visible there (BoardScrollRules.RestoresHorizontalOffset).
    private void RestoreMoveStartOffset()
    {
        if (_moveStartOffset is not { } start || _movedCardContainer is not { IsLoaded: true } container)
        {
            return;
        }

        var bounds = container.TransformToVisual(BucketsScroller).TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
        if (BoardScrollRules.RestoresHorizontalOffset(start, BucketsScroller.HorizontalOffset, bounds.Left, bounds.Right, BucketsScroller.ViewportWidth))
        {
            BucketsScroller.ChangeView(start, null, null, disableAnimation: true);
        }
    }

    private void EndMoveScroll()
    {
        BucketsScroller.LayoutUpdated -= OnMovedCardLaidOut;
        _moveStartOffset = null;
        _movedCardContainer = null;
    }

    // A request bubbles from its target through the bucket list's scroller (which scrolls it vertically) to here, before
    // the Board's horizontal scroller. During a move it stops here (BoardScrollRules.HoldsHorizontalScroll), so the Board
    // keeps its horizontal offset, unless it is the moved card's own request and the card is fully or partly outside the
    // viewport: then it goes on, and the Board scrolls just enough to show the card.
    private void OnBucketsBringIntoViewRequested(UIElement sender, BringIntoViewRequestedEventArgs args)
    {
        var isMovedCard = _focusingMovedCard is { } card
            && FindContainer(args.OriginalSource as DependencyObject) is { } container
            && container.Content == card;
        var isMoveRelated = ViewModel.IsMoveInProgress || _focusingMovedCard is not null;
        if (isMoveRelated && args.TargetElement is { } target)
        {
            // Relative to the scroller's own origin, so the visible range is 0..ViewportWidth whatever the offset.
            var bounds = target.TransformToVisual(BucketsScroller).TransformBounds(args.TargetRect);
            if (BoardScrollRules.HoldsHorizontalScroll(isMoveRelated, isMovedCard, bounds.Left, bounds.Right, BucketsScroller.ViewportWidth))
            {
                args.Handled = true;
            }
        }

        if (isMovedCard)
        {
            // The card's own request was handled; the timer still ends the move's offset safety net.
            _focusingMovedCard = null;
        }
    }

    // Design §7.7 / ADR 0010: only a changed search moves the bucket lists (BoardScrollRules.ResetsBucketScroll).
    private void OnBucketScrollResetRequested(object? sender, EventArgs e)
    {
        if (_isHidden)
        {
            _hasPendingBucketScrollReset = true;
            return;
        }

        ScrollBucketsToTop();
    }

    // The lists lay out their new cards on the next layout pass, and keep their first visible card in view while cards
    // are inserted above it; scrolling after that pass is not undone by it.
    private void ScrollBucketsToTop()
    {
        foreach (var list in _lists.Values)
        {
            void OnLaidOut(object? sender, object e)
            {
                list.LayoutUpdated -= OnLaidOut;
                FindScroller(list)?.ChangeView(null, 0, null, disableAnimation: true);
            }

            list.LayoutUpdated += OnLaidOut;
        }
    }

    // ----- Drag and drop (design §4.2 drop feedback, §9) -----
    private void OnDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (ViewModel.IsEditingBlocked || e.Items.FirstOrDefault() is not BoardCardViewModel card || sender is not BoardCardList { DataContext: BoardBucketViewModel bucket })
        {
            e.Cancel = true;
            return;
        }

        _dragged = card;
        _dragSource = bucket;
        card.IsMoving = true;
        e.Data.RequestedOperation = DataPackageOperation.Move;
        e.Data.SetText(card.Title);
    }

    private void OnDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        // A drop that did not run a move (cancelled, rejected, outside a bucket) leaves the card as it was.
        if (_dragged is { } card && args.DropResult == DataPackageOperation.None)
        {
            card.IsMoving = false;
        }

        _dragged = null;
        _dragSource = null;
        ClearDropFeedback();
        StopAutoScroll();
    }

    private void OnListDragOver(object sender, DragEventArgs e)
    {
        if (_dragged is null || sender is not BoardCardList { DataContext: BoardBucketViewModel bucket } list)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.DragUIOverride.IsCaptionVisible = true;
        if (ViewModel.IsFiltered && bucket == _dragSource)
        {
            // B-07: positional reordering is off while filtered; the forbidden cursor and caption say so (§9).
            e.AcceptedOperation = DataPackageOperation.None;
            e.DragUIOverride.Caption = ResourceStrings.Shared.GetString("Board_ReorderOffCaption");
            ClearDropFeedback();
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = ViewModel.IsFiltered ? bucket.TopCaption : bucket.DropCaption;
        ShowDropFeedback(list, e.GetPosition(list).Y);
    }

    private void OnListDragLeave(object sender, DragEventArgs e)
    {
        if (sender is not BoardCardList list || !ReferenceEquals(list, _feedbackList))
        {
            return;
        }

        // Leave events also bubble up from the cards as the pointer crosses between them inside the list; only
        // leaving the list's own bounds clears its feedback (the next DragOver elsewhere also moves it).
        var point = e.GetPosition(list);
        if (point.X > 1 && point.Y > 1 && point.X < list.ActualWidth - 1 && point.Y < list.ActualHeight - 1)
        {
            return;
        }

        ClearDropFeedback();
    }

    private void OnListDrop(object sender, DragEventArgs e)
    {
        if (_dragged is not { } card || sender is not BoardCardList { DataContext: BoardBucketViewModel bucket } list)
        {
            return;
        }

        // The indicator and the drop share one slot computation, so the card lands where the line was drawn.
        var index = DropSlot(list, e.GetPosition(list).Y).Index;
        ClearDropFeedback();

        // The view model's index excludes the dragged card itself, so a later slot in its own bucket shifts by one.
        var current = bucket.Cards.IndexOf(card);
        if (current >= 0 && current < index)
        {
            index--;
        }

        // The slots directly above and below the card are its own position: nothing to move, so undim it here
        // (the accepted drop means DragItemsCompleted will not).
        if (current >= 0 && current == index && !ViewModel.IsFiltered)
        {
            card.IsMoving = false;
            return;
        }

        ViewModel.DropAsync(card, bucket, index).Forget();
    }

    /// <summary>
    /// The insert slot for a list-local pointer Y and the Y of its insertion line: before the first card whose
    /// midpoint is below the pointer, else the end (also for an empty bucket or the space under the last card).
    /// While filtered a cross-bucket drop appends to the full bucket (B-07), so the slot is always the end.
    /// </summary>
    private (int Index, double LineY) DropSlot(BoardCardList list, double pointerY)
    {
        var count = list.Items.Count;
        var endY = 0.0;
        var lastRealized = -1;
        for (var i = 0; i < count; i++)
        {
            // Unrealized containers lie outside the viewport and its cache, never under the pointer.
            if (list.ContainerFromIndex(i) is not FrameworkElement container)
            {
                continue;
            }

            var top = container.TransformToVisual(list).TransformPoint(default).Y;
            if (!ViewModel.IsFiltered && pointerY < top + (container.ActualHeight / 2))
            {
                return (i, top);
            }

            endY = top + container.ActualHeight;
            lastRealized = i;
        }

        // An end slot below the realized cards (a long filtered bucket) is pinned to the list's visible bottom.
        return (count, count > 0 && lastRealized < count - 1 ? list.ActualHeight : endY);
    }

    private void ShowDropFeedback(BoardCardList list, double pointerY)
    {
        if (!ReferenceEquals(list, _feedbackList))
        {
            ClearDropFeedback();
            _feedbackList = list;
            list.BorderThickness = new Thickness(2);

            // Edge auto-scroll moves the cards under a still pointer, so the line follows the list's own scrolling.
            _feedbackScroller = FindScroller(list);
            if (_feedbackScroller is { } scroller)
            {
                scroller.ViewChanged += OnFeedbackScrollerViewChanged;
            }
        }

        _feedbackPointerY = pointerY;
        PositionInsertionLine();
    }

    private void OnFeedbackScrollerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => PositionInsertionLine();

    private void PositionInsertionLine()
    {
        if (_feedbackList is not { } list || InsertionLine(list) is not { RenderTransform: TranslateTransform offset } line)
        {
            return;
        }

        var lineY = DropSlot(list, _feedbackPointerY).LineY;
        offset.Y = Math.Clamp(lineY - (line.Height / 2), 0, Math.Max(0, list.ActualHeight - line.Height));
        line.Visibility = Visibility.Visible;
    }

    private void ClearDropFeedback()
    {
        if (_feedbackScroller is { } scroller)
        {
            scroller.ViewChanged -= OnFeedbackScrollerViewChanged;
        }

        if (_feedbackList is { } list)
        {
            list.BorderThickness = new Thickness(0);
            if (InsertionLine(list) is { } line)
            {
                line.Visibility = Visibility.Collapsed;
            }
        }

        _feedbackList = null;
        _feedbackScroller = null;
    }

    // The bucket template places the insertion line beside the list in the same Grid cell.
    private static Microsoft.UI.Xaml.Shapes.Rectangle? InsertionLine(BoardCardList list) =>
        VisualTreeHelper.GetParent(list) is Panel panel ? panel.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().FirstOrDefault() : null;

    // ----- Drag edge auto-scroll: view mechanics only; the drop and its move rules are unchanged (B-07). -----
    private void OnScrollerDragOver(object sender, DragEventArgs e)
    {
        if (_dragged is null)
        {
            return;
        }

        var point = e.GetPosition(BucketsScroller);
        SetHorizontalDepth(EdgeDepth(point.X, BucketsScroller.ActualWidth));

        _verticalScroller = FindAncestor<BoardCardList>(e.OriginalSource as DependencyObject) is { } list ? FindScroller(list) : null;
        _verticalDepth = _verticalScroller is { } scroller ? EdgeDepth(e.GetPosition(scroller).Y, scroller.ActualHeight) : 0;
        UpdateAutoScrollTimer();
    }

    private void OnScrollerDragLeave(object sender, DragEventArgs e)
    {
        // Leave events bubble from the bucket lists too; only leaving the scroller itself stops the horizontal axis.
        var point = e.GetPosition(BucketsScroller);
        if (point.X < 0 || point.Y < 0 || point.X > BucketsScroller.ActualWidth || point.Y > BucketsScroller.ActualHeight)
        {
            StopAutoScroll();
            return;
        }

        _verticalDepth = 0;
        _verticalScroller = null;
        UpdateAutoScrollTimer();
    }

    /// <summary>How deep (0..1) the pointer is in the leading (negative) or trailing (positive) edge zone.</summary>
    private static double EdgeDepth(double position, double extent)
    {
        if (extent <= 2 * AutoScrollZone)
        {
            return 0;
        }

        if (position < AutoScrollZone)
        {
            return -Math.Min(1, (AutoScrollZone - position) / AutoScrollZone);
        }

        return position > extent - AutoScrollZone ? Math.Min(1, (position - (extent - AutoScrollZone)) / AutoScrollZone) : 0;
    }

    private void SetHorizontalDepth(double depth)
    {
        if (Math.Sign(depth) != Math.Sign(_horizontalDepth))
        {
            _pageProgress = 0;
        }

        _horizontalDepth = depth;
    }

    private void UpdateAutoScrollTimer()
    {
        if (_horizontalDepth == 0 && _verticalDepth == 0)
        {
            _autoScrollTimer?.Stop();
            return;
        }

        if (_autoScrollTimer is null)
        {
            _autoScrollTimer = DispatcherQueue.CreateTimer();
            _autoScrollTimer.Interval = TimeSpan.FromMilliseconds(16);
            _autoScrollTimer.IsRepeating = true;
            _autoScrollTimer.Tick += OnAutoScrollTick;
        }

        if (!_autoScrollTimer.IsRunning)
        {
            _autoScrollTimer.Start();
        }
    }

    private void OnAutoScrollTick(DispatcherQueueTimer sender, object args)
    {
        var moving = false;
        if (_horizontalDepth != 0)
        {
            var scrolled = IsSmall ? PageBucket() : ScrollBy(BucketsScroller, _horizontalDepth * AutoScrollMaxStep, horizontal: true);
            if (scrolled)
            {
                // The lists moved under the pointer; the next DragOver picks the list now under it.
                _verticalDepth = 0;
                _verticalScroller = null;
            }

            moving |= scrolled;
        }

        if (_verticalDepth != 0 && _verticalScroller is { } scroller)
        {
            moving |= ScrollBy(scroller, _verticalDepth * AutoScrollMaxStep, horizontal: false);
        }

        if (!moving)
        {
            sender.Stop();
        }
    }

    private static bool ScrollBy(ScrollViewer scroller, double delta, bool horizontal)
    {
        var offset = horizontal ? scroller.HorizontalOffset : scroller.VerticalOffset;
        var target = Math.Clamp(offset + delta, 0, horizontal ? scroller.ScrollableWidth : scroller.ScrollableHeight);
        if (Math.Abs(target - offset) < 0.5)
        {
            return false;
        }

        // Per-tick steps without animation give a continuous scroll at the tick rate.
        return horizontal
            ? scroller.ChangeView(target, null, null, disableAnimation: true)
            : scroller.ChangeView(null, target, null, disableAnimation: true);
    }

    // At S the scroller snaps to one bucket per viewport (§4.2), so a free offset would snap back; dwelling in
    // the edge zone pages one bucket instead, sooner the deeper the pointer is.
    private bool PageBucket()
    {
        _pageProgress += Math.Abs(_horizontalDepth);
        if (_pageProgress < SmallPageThreshold)
        {
            return true;
        }

        _pageProgress = 0;
        var command = _horizontalDepth < 0 ? ViewModel.PreviousBucketCommand : ViewModel.NextBucketCommand;
        if (!command.CanExecute(null))
        {
            return false;
        }

        command.Execute(null);
        return true;
    }

    private void StopAutoScroll()
    {
        _autoScrollTimer?.Stop();
        _horizontalDepth = 0;
        _verticalDepth = 0;
        _verticalScroller = null;
        _pageProgress = 0;
    }

    private static ScrollViewer? FindScroller(DependencyObject element)
    {
        // A ListView's template places its ScrollViewer within the first few levels.
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if ((child as ScrollViewer ?? FindScroller(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static BoardCardContainer? FindContainer(DependencyObject? element) => FindAncestor<BoardCardContainer>(element);

    private static T? FindAncestor<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null and not T)
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element as T;
    }
}
