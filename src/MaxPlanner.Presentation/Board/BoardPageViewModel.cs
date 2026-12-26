using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MaxPlanner.Application.Abstractions;
using MaxPlanner.Application.Common;
using MaxPlanner.Application.Settings;
using MaxPlanner.Application.SubtaskCards;
using MaxPlanner.Application.Tasks;
using MaxPlanner.Application.Workflow;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Domain.Workflow;
using MaxPlanner.Presentation.Common.Filters;
using MaxPlanner.Presentation.Common.Projections;
using MaxPlanner.Presentation.Common.Services;
using MaxPlanner.Presentation.Workspace;
using MaxPlanner.Presentation.Common;

namespace MaxPlanner.Presentation.Board;

/// <summary>Where "Move to ▸" puts a card in the destination bucket (design §4.2 card menu).</summary>
public enum BoardEdge
{
    Top,
    Bottom,
}

/// <summary>Asks the view to focus a card after a move (design §7.7: focus follows the moved card).</summary>
public sealed record BoardFocusRequest(BoardBucketViewModel Bucket, BoardCardViewModel Card);

/// <summary>
/// One Board bucket: the active tasks and Subtask cards in one status, ordered by rank then ID (B-07).
/// Owns its list subscription. Use on the UI thread.
/// </summary>
public sealed partial class BoardBucketViewModel : ObservableObject, IDisposable
{
    private readonly WorkspaceContext _context;
    private readonly ProjectionView<WorkItemRecord, Guid, BoardCardViewModel> _view;
    private readonly TaskStatusId _statusId;
    private bool _isFiltered;

    internal BoardBucketViewModel(WorkspaceContext context, TaskStatusDefinition status, Func<WorkItemRecord, PriorityLevel> priorityLevel, Func<WorkItemRecord, bool> filter, bool isFiltered)
    {
        _context = context;
        StatusId = status.Id;
        _statusId = status.Id;
        _isFiltered = isFiltered;
        _view = new ProjectionView<WorkItemRecord, Guid, BoardCardViewModel>(
            WorkItemRecord.Connect(context.Store),
            context.Store.Scheduler,
            context.UiScheduler,
            record => new BoardCardViewModel(record, context.Strings, priorityLevel, () => context.ShowBoardCardTags),
            RankOrder.Instance,
            Predicate(filter));
        _view.Initialized += (_, _) => Initialized?.Invoke(this, EventArgs.Empty);
        ((INotifyCollectionChanged)_view.Items).CollectionChanged += OnCardsChanged;
        Update(status);
    }

    internal event EventHandler? Initialized;

    internal event EventHandler? CardsChanged;

    public TaskStatusId StatusId { get; }

    public ReadOnlyObservableCollection<BoardCardViewModel> Cards => _view.Items;

    public bool IsInitialized => _view.IsInitialized;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName), nameof(AddButtonName), nameof(PickerText), nameof(DropCaption), nameof(TopCaption))]
    public partial string Name { get; private set; } = string.Empty;

    /// <summary>"6", or "4 of 6" while the Board is filtered: visible / total active (B-07).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName), nameof(PickerText))]
    public partial string CountText { get; private set; } = "0";

    /// <summary>"Review bucket, 3 cards" (design §8.2).</summary>
    public string AccessibleName => _context.Strings.Format(Cards.Count == 1 ? "Board_BucketNameOne" : "Board_BucketName", Name, Cards.Count);

    /// <summary>"New task in In Progress": the bucket + button (design §4.2).</summary>
    public string AddButtonName => _context.Strings.Format("Board_BucketAddName", Name);

    /// <summary>"Bucket: In Progress (6)": the S-breakpoint bucket picker (design §4.2).</summary>
    public string PickerText => _context.Strings.Format("Board_BucketPickerItem", Name, CountText);

    /// <summary>"Drop to move to Review" (design §4.2 drop feedback).</summary>
    public string DropCaption => _context.Strings.Format("Board_DropCaption", Name);

    /// <summary>"Will be added to the top of Review" (filtered drop, B-07).</summary>
    public string TopCaption => _context.Strings.Format("Board_DropTopCaption", Name);

    public override string ToString() => PickerText;

    public void Dispose()
    {
        ((INotifyCollectionChanged)_view.Items).CollectionChanged -= OnCardsChanged;
        _view.Dispose();
    }

    internal void Update(TaskStatusDefinition status)
    {
        Name = status.Name.Display;
    }

    /// <summary>Applies the shared task filter (B-10) to this bucket; hidden cards keep their ranks (B-07).</summary>
    internal void SetFilter(Func<WorkItemRecord, bool> filter, bool isFiltered)
    {
        _isFiltered = isFiltered;
        _view.SetFilter(Predicate(filter));
        UpdateCount();
    }

    /// <summary>Recounts the hidden total; filtered-out cards change without touching the visible list.</summary>
    internal void UpdateCount()
    {
        var visible = Cards.Count;
        if (!_isFiltered)
        {
            CountText = visible.ToString(CultureInfo.CurrentCulture);
            return;
        }

        var total = _context.Store.Tasks.Items.Count(t => !t.IsArchived && t.Status.Id == _statusId)
            + _context.Store.SubtaskCards.Items.Count(c => !c.IsParentArchived && c.Status.Id == _statusId);
        CountText = _context.Strings.Format("Board_CountFiltered", visible, total);
    }

    private Func<WorkItemRecord, bool> Predicate(Func<WorkItemRecord, bool> filter)
    {
        var statusId = _statusId;
        return record => record.IsActive && record.Status.Id == statusId && filter(record);
    }

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateCount();
        OnPropertyChanged(nameof(AccessibleName));
        CardsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// B-07: persisted rank, then ID with the .NET <see cref="Guid"/> comparison as the final tie-breaker,
    /// the same order the writer uses when it renumbers a bucket (slice 1d).
    /// </summary>
    private sealed class RankOrder : IComparer<BoardCardViewModel>
    {
        public static RankOrder Instance { get; } = new();

        public int Compare(BoardCardViewModel? x, BoardCardViewModel? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null || y is null)
            {
                return x is null ? -1 : 1;
            }

            var byRank = x.Model.Rank.CompareTo(y.Model.Rank);
            return byRank != 0 ? byRank : x.Model.Id.CompareTo(y.Model.Id);
        }
    }
}

/// <summary>
/// The Board page (B-07, B-16, design §4.2): one bucket per task status in configured order, updated
/// incrementally from the shared store; drag/drop, keyboard and menu moves through the move use cases;
/// the card menu; task search with the filtered-drop rule; the S-breakpoint bucket picker. A card moves
/// on screen only after its move committed, so a failed move leaves the committed position (B-07). Use on
/// the UI thread.
/// </summary>
public sealed partial class BoardPageViewModel : ObservableObject, IPageViewModel
{
    private static readonly TimeSpan DisplayTimeout = TimeSpan.FromSeconds(5);

    private readonly WorkspaceContext _context;
    private readonly ObservableCollection<BoardBucketViewModel> _buckets = [];
    private readonly IDisposable _workflowSubscription;
    private readonly IDisposable _commits;
    private readonly Func<string, bool> _copyText;
    private Dictionary<PriorityId, PriorityLevel> _priorityLevels = [];

    // The search the buckets were last filtered with: a different one returns each bucket to its top.
    private string _appliedSearch;
    private int _movesInProgress;
    private bool _isDisposed;

    /// <param name="copyText">Puts text on the clipboard and says whether it took it; tests pass a recorder.</param>
    public BoardPageViewModel(WorkspaceContext context, Func<string, bool>? copyText = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _copyText = copyText ?? ClipboardText.Set;
        _context.PropertyChanged += OnContextPropertyChanged;
        Buckets = new ReadOnlyObservableCollection<BoardBucketViewModel>(_buckets);
        Filters = context.TaskFilters;
        Filters.Changed += OnFiltersChanged;
        _appliedSearch = Filters.SearchText;
        _workflowSubscription = context.Store.Workflow.ObserveOn(context.UiScheduler).Subscribe(OnWorkflow);

        // Hidden cards change the "4 of 6" totals without touching the visible lists (B-07 counts).
        _commits = context.Store.Committed.ObserveOn(context.UiScheduler).Subscribe(_ => OnCommitted());
    }

    /// <summary>Raised after a move, so the view focuses the moved card in its new position (design §7.7).</summary>
    public event EventHandler<BoardFocusRequest>? FocusRequested;

    /// <summary>
    /// Raised on the UI thread once the buckets show the cards of a changed search, so the view returns every bucket list
    /// to its top (<see cref="BoardScrollRules.ResetsBucketScroll"/>). Committed data changes never raise it (ADR 0010).
    /// </summary>
    public event EventHandler? BucketScrollResetRequested;

    /// <summary>
    /// True from the start of a move until its focus request was raised (raises PropertyChanged when it changes). Meanwhile
    /// the view keeps the Board's horizontal scroll, except to bring the moved card into view
    /// (<see cref="BoardScrollRules.HoldsHorizontalScroll"/>).
    /// </summary>
    public bool IsMoveInProgress => _movesInProgress > 0;

    public ReadOnlyObservableCollection<BoardBucketViewModel> Buckets { get; }

    [ObservableProperty]
    public partial ViewState State { get; private set; } = ViewState.Loading;

    /// <summary>The status-bar text: "Filtered: 12 of 40 cards" while filters or search narrow the Board, else the subtitle (design §2.8).</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    /// <summary>"40 cards in 8 buckets": the page subtitle, always the unfiltered count.</summary>
    [ObservableProperty]
    public partial string Subtitle { get; private set; } = string.Empty;

    /// <summary>The shared Board/Grid task scope: search, filters, chips, and the Dashboard context (B-10).</summary>
    public TaskFilterScopeViewModel Filters { get; }

    /// <summary>Task-scope search (B-10), shared with the Grid. While it is set, reordering within a bucket is off (B-07).</summary>
    public string SearchText
    {
        get => Filters.SearchText;
        set => Filters.SearchText = value;
    }

    /// <summary>The bucket shown at the S breakpoint (design §4.2: one bucket per viewport with ‹ ›).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousBucketCommand), nameof(NextBucketCommand))]
    public partial BoardBucketViewModel? SelectedBucket { get; set; }

    public bool IsFiltered => Filters.IsFiltered;

    /// <summary>B-07 design default: positional reordering is off while search or filters are active.</summary>
    public bool CanReorder => !IsFiltered;

    public bool IsEditingBlocked => _context.IsEditingBlocked;

    /// <summary>
    /// A drag/drop at <paramref name="insertIndex"/> of <paramref name="target"/>'s visible cards (design §9).
    /// Filtered: a status change goes to the top of the full bucket and reordering is refused (B-07).
    /// </summary>
    public Task<bool> DropAsync(BoardCardViewModel card, BoardBucketViewModel target, int insertIndex)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(target);
        var source = BucketOf(card);
        if (IsFiltered)
        {
            return source == target ? RefuseReorder() : MoveAsync(card, target, BoardPlacement.Top);
        }

        return PlaceAtAsync(card, target, insertIndex);
    }

    /// <summary>
    /// Move to ▸ {status} Top/Bottom from the card menu. While filtered the chosen edge applies to the full
    /// bucket, so no hidden card is renumbered (B-07).
    /// </summary>
    public Task<bool> MoveToBucketAsync(BoardCardViewModel card, BoardBucketViewModel target, BoardEdge edge)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(target);
        if (IsFiltered)
        {
            return BucketOf(card) == target
                ? RefuseReorder()
                : MoveAsync(card, target, edge == BoardEdge.Top ? BoardPlacement.Top : BoardPlacement.AppendToEnd);
        }

        return PlaceAtAsync(card, target, edge == BoardEdge.Top ? 0 : int.MaxValue);
    }

    /// <summary>Alt+Shift+Left/Right (design §7.3): the previous/next status, placed at the top of the full bucket (B-07).</summary>
    public Task<bool> MoveToAdjacentBucketAsync(BoardCardViewModel card, int direction)
    {
        ArgumentNullException.ThrowIfNull(card);
        var index = BucketOf(card) is { } source ? _buckets.IndexOf(source) : -1;
        var target = index + Math.Sign(direction);
        return index < 0 || target < 0 || target >= _buckets.Count
            ? Task.FromResult(false)
            : MoveAsync(card, _buckets[target], BoardPlacement.Top);
    }

    /// <summary>Alt+Shift+Up/Down and Move up/down (design §7.3): reorder within the bucket; off while filtered.</summary>
    public Task<bool> MoveWithinBucketAsync(BoardCardViewModel card, int delta)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (BucketOf(card) is not { } bucket)
        {
            return Task.FromResult(false);
        }

        if (IsFiltered)
        {
            return RefuseReorder();
        }

        var index = bucket.Cards.IndexOf(card) + Math.Sign(delta);
        return index < 0 || index >= bucket.Cards.Count ? Task.FromResult(false) : PlaceAtAsync(card, bucket, index);
    }

    public bool CanMoveUp(BoardCardViewModel card) => CanReorder && BucketOf(card) is { } c && c.Cards.IndexOf(card) > 0;

    public bool CanMoveDown(BoardCardViewModel card) => CanReorder && BucketOf(card) is { } c && c.Cards.IndexOf(card) < c.Cards.Count - 1;

    /// <summary>Open (Enter): the task editor, or the Subtask card editor for a Subtask card (design §5.2).</summary>
    public Task OpenAsync(BoardCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Model.Card is { } subtaskCard ? _context.Tasks.OpenSubtaskCardAsync(subtaskCard.Id) : _context.Tasks.OpenAsync(card.TaskId);
    }

    /// <summary>A Subtask card's "Subtask of …" link opens its parent task (B-16.5).</summary>
    public Task OpenParentAsync(BoardCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return _context.Tasks.OpenAsync(card.TaskId);
    }

    /// <summary>The card's CR reference link opens the CR, where the inherited values are edited (B-02.4).</summary>
    public Task OpenCrAsync(BoardCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Model.Cr.ChangeRequestId is { } id ? _context.ChangeRequests.OpenAsync(id) : Task.CompletedTask;
    }

    /// <summary>Accent New task (default status) or a bucket's + (that status, B-02.1).</summary>
    public Task NewTaskAsync(BoardBucketViewModel? bucket = null) => _context.Tasks.NewAsync(bucket?.StatusId);

    /// <summary>The card's ID text from the Settings › Defaults Copy ID format (design §4.2, §4.6).</summary>
    public string CopyIdText(BoardCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return CopyIdFormatter.Apply(_context.Store.CurrentWorkflow?.Defaults.CopyIdFormat, card.Model.CopyIdValues);
    }

    /// <summary>Card ⋯ › Copy ID (design §4.2): copies the ID text and announces it.</summary>
    public void CopyId(BoardCardViewModel card) => CopyAndAnnounce(CopyIdText(card));

    /// <summary>
    /// The card's Task chip (design §4.2 item 3): copies the plain task number the chip shows and announces it. Returns
    /// whether it was copied, so the chip can show its "Copied" hint.
    /// </summary>
    public bool CopyTaskNumber(BoardCardViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return CopyAndAnnounce(card.TaskNumber);
    }

    /// <summary>Copies the text and announces "Copied {text}"; false when there was none or the clipboard refused it.</summary>
    private bool CopyAndAnnounce(string text)
    {
        if (!CopyFeedbackRules.ShowsFeedback(text, _copyText(text)))
        {
            return false;
        }

        _context.Announce(_context.Strings.Format("Copy_Announcement", text));
        return true;
    }

    public Task CopyAsync(BoardCardViewModel card) => card.Model.Task is { } task ? _context.Tasks.CopyAsync(task.Id) : Task.CompletedTask;

    /// <summary>Settings › Integrations › Azure DevOps is on: the card menu shows Create pull request… (design §5.11).</summary>
    public bool IsPullRequestAvailable => _context.PullRequests.IsAvailable;

    /// <summary>Card menu › Create pull request… (B-18): a task, or a Subtask card with its parent's numbers.</summary>
    public Task CreatePullRequestAsync(BoardCardViewModel card) => _context.PullRequests.CreateAsync(card.Model);

    public Task AddSubtaskCardAsync(BoardCardViewModel card) => card.Model.Task is { } task ? _context.Tasks.AddSubtaskCardAsync(task) : Task.CompletedTask;

    public Task<bool> ArchiveAsync(BoardCardViewModel card) => card.Model.Task is { } task ? _context.Tasks.ArchiveAsync(task) : Task.FromResult(false);

    public Task<bool> DeleteAsync(BoardCardViewModel card) => card.Model switch
    {
        { Task: { } task } => _context.Tasks.DeleteAsync(task),
        { Card: { } subtaskCard } => _context.Tasks.DeleteSubtaskCardAsync(subtaskCard),
        _ => Task.FromResult(false),
    };

    /// <summary>The bucket that shows <paramref name="card"/>, or null when it is no longer visible.</summary>
    public BoardBucketViewModel? BucketOf(BoardCardViewModel card) => _buckets.FirstOrDefault(c => c.Cards.Contains(card));

    public void Dispose()
    {
        _isDisposed = true;
        Filters.Changed -= OnFiltersChanged;
        _context.PropertyChanged -= OnContextPropertyChanged;
        _commits.Dispose();
        _workflowSubscription.Dispose();
        foreach (var bucket in _buckets)
        {
            bucket.Dispose();
        }

        _buckets.Clear();
    }

    [RelayCommand]
    private Task NewTask() => UiTasks.RunGuardedAsync(() => NewTaskAsync());

    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private void PreviousBucket() => SelectedBucket = _buckets[_buckets.IndexOf(SelectedBucket!) - 1];

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void NextBucket() => SelectedBucket = _buckets[_buckets.IndexOf(SelectedBucket!) + 1];

    private bool CanGoPrevious() => SelectedBucket is { } c && _buckets.IndexOf(c) > 0;

    private bool CanGoNext() => SelectedBucket is { } c && _buckets.IndexOf(c) < _buckets.Count - 1;

    // Settings › Appearance › Show tags on Board cards applies at once to every open card (design §4.6).
    private void OnContextPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkspaceContext.ShowBoardCardTags))
        {
            return;
        }

        foreach (var card in _buckets.SelectMany(b => b.Cards))
        {
            card.OnShowTagsChanged();
        }
    }

    private void OnFiltersChanged(object? sender, EventArgs e)
    {
        var filter = Filters.Predicate();
        foreach (var bucket in _buckets)
        {
            bucket.SetFilter(filter, IsFiltered);
        }

        if (BoardScrollRules.ResetsBucketScroll(_appliedSearch, Filters.SearchText))
        {
            _appliedSearch = Filters.SearchText;
            RequestBucketScrollReset();
        }

        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(CanReorder));
        UpdateState();
    }

    /// <summary>
    /// A bucket applies a new filter on the store scheduler and binds the result on the UI thread. Both schedulers run
    /// work in submission order, so a marker queued on the store scheduler after the filters and then on the UI thread
    /// arrives after every bucket bound its filtered cards (the same ordering <see cref="ProjectionView{TModel, TKey, TViewModel}"/>
    /// uses for its Initialized marker). Scrolling to the top before then would be undone when the cards arrive, because
    /// a list keeps its first visible card in view as cards are inserted above it.
    /// </summary>
    private void RequestBucketScrollReset() =>
        _context.Store.Scheduler.Schedule(() => _context.UiScheduler.Schedule(() =>
        {
            if (!_isDisposed)
            {
                BucketScrollResetRequested?.Invoke(this, EventArgs.Empty);
            }
        }));

    /// <summary>
    /// Places the card before the card now at <paramref name="index"/> of the destination's visible list
    /// (the moved card itself excluded). Unfiltered, the visible list is the full bucket, so its neighbours'
    /// ranks are exact; the writer respaces the full bucket when they leave no gap (B-07).
    /// </summary>
    private Task<bool> PlaceAtAsync(BoardCardViewModel card, BoardBucketViewModel target, int index)
    {
        var others = target.Cards.Where(c => c.Key != card.Key).ToList();
        index = Math.Clamp(index, 0, others.Count);
        if (BucketOf(card) == target && target.Cards.IndexOf(card) == index)
        {
            return Task.FromResult(true);
        }

        var before = index > 0 ? others[index - 1].Model.Rank : (long?)null;
        var after = index < others.Count ? others[index].Model.Rank : (long?)null;
        return MoveAsync(card, target, BoardPlacement.Between(before, after));
    }

    private Task<bool> RefuseReorder()
    {
        _context.Announce(_context.Strings.GetString("Board_ReorderOff"), isFailure: true);
        return Task.FromResult(false);
    }

    /// <summary>
    /// Runs the move use case for the card's kind (status, B-04 dates, and rank in one transaction). The card
    /// stays where it is until the result is displayed; on failure it simply stays, the save status says
    /// Failed, and the failure is announced (B-07, design §4.2, §8.3).
    /// </summary>
    private async Task<bool> MoveAsync(BoardCardViewModel card, BoardBucketViewModel target, BoardPlacement placement)
    {
        // Design §7.7: the view keeps the Board's horizontal scroll until the moved card has been focused.
        if (_movesInProgress++ == 0)
        {
            OnPropertyChanged(nameof(IsMoveInProgress));
        }

        try
        {
            return await RunMoveAsync(card, target, placement).ConfigureAwait(true);
        }
        finally
        {
            if (--_movesInProgress == 0)
            {
                OnPropertyChanged(nameof(IsMoveInProgress));
            }
        }
    }

    private async Task<bool> RunMoveAsync(BoardCardViewModel card, BoardBucketViewModel target, BoardPlacement placement)
    {
        var source = BucketOf(card);
        var model = card.Model;
        var run = await _context.Commands.RunAsync(new CommandRequest<long>(card.IsTask ? "Record_Task" : "Record_SubtaskCard", operation => model switch
        {
            { Task: { } task } => _context.UseCases.Tasks.MoveTask.ExecuteAsync(
                new MoveTaskCommand(operation, task.Id, task.Revision, target.StatusId, placement), CancellationToken.None),
            { Card: { } subtaskCard } => _context.UseCases.SubtaskCards.MoveSubtaskCard.ExecuteAsync(
                new MoveSubtaskCardCommand(operation, subtaskCard.Id, subtaskCard.Revision, target.StatusId, placement), CancellationToken.None),
            _ => throw new InvalidOperationException("A Board card is a task or a Subtask card."),
        })
        {
            // The Board ends every failed move with Fail and names the card and the bucket it stays in.
            FailureIndicator = CommandFailureIndicator.Fail,
            FailureAnnouncement = failure => _context.Strings.Format("Board_MoveFailed", card.Title, source?.Name ?? model.Status.Name) + " " + failure.Message,
            AnnouncesBlocked = true,
            DisplayTimeout = DisplayTimeout,
            Busy = busy => card.IsMoving = busy,
        }).ConfigureAwait(true);
        if (!run.IsSuccess)
        {
            return false;
        }

        if (target.Cards.FirstOrDefault(c => c.Key == card.Key) is { } moved)
        {
            _context.Announce(_context.Strings.Format("Board_Moved", moved.Title, target.Name, target.Cards.IndexOf(moved) + 1, target.Cards.Count));
            FocusRequested?.Invoke(this, new BoardFocusRequest(target, moved));
        }
        else
        {
            // Saved, but hidden by the current search (B-10): the save message says so.
            _context.Announce(_context.Strings.Format("Board_MovedHidden", card.Title, target.Name));
        }

        return true;
    }

    /// <summary>
    /// B-04 statuses are configurable, so buckets follow the workflow: new statuses add a bucket, removed ones
    /// drop theirs, renames and reorders update in place. Lookup changes arrive with a store batch.
    /// </summary>
    private void OnWorkflow(WorkflowSnapshot workflow)
    {
        _priorityLevels = PriorityLevels.Of(workflow.Priorities);
        var statuses = workflow.TaskStatuses.OrderBy(s => s.Order).ToList();
        var removed = _buckets.Where(c => statuses.All(s => s.Id != c.StatusId)).ToList();
        KeyedCollectionSync.Sync(
            _buckets,
            statuses,
            status => status.Id,
            bucket => bucket.StatusId,
            status =>
            {
                var bucket = new BoardBucketViewModel(_context, status, LevelOf, Filters.Predicate(), IsFiltered);
                bucket.Initialized += (_, _) => UpdateState();
                bucket.CardsChanged += (_, _) => UpdateState();
                return bucket;
            },
            (bucket, status) => bucket.Update(status));
        foreach (var bucket in removed)
        {
            bucket.Dispose();
        }

        if (SelectedBucket is null || !_buckets.Contains(SelectedBucket))
        {
            SelectedBucket = _buckets.FirstOrDefault();
        }

        PreviousBucketCommand.NotifyCanExecuteChanged();
        NextBucketCommand.NotifyCanExecuteChanged();
        UpdateState();
    }

    private void OnCommitted()
    {
        if (IsFiltered)
        {
            foreach (var bucket in _buckets)
            {
                bucket.UpdateCount();
            }

            UpdateState();
        }
    }

    private PriorityLevel LevelOf(WorkItemRecord record) =>
        record.Task is { } task && _priorityLevels.TryGetValue(task.Priority.Id, out var level) ? level : PriorityLevel.Mid;


    private void UpdateState()
    {
        // The Board keeps its buckets visible even with no cards (design §4.2 Empty), so Empty only changes
        // the summary; the StateView covers loading and errors.
        var initialized = _buckets.Count > 0 && _buckets.All(c => c.IsInitialized);
        var cards = _buckets.Sum(c => c.Cards.Count);
        State = initialized ? ViewState.Populated : ViewState.Loading;
        // The subtitle always counts every active card; the status bar adds the filtered count only while filtered,
        // because an unfiltered status would repeat the subtitle (U-10, PageStatusText).
        var total = IsFiltered
            ? _context.Store.Tasks.Items.Count(t => !t.IsArchived) + _context.Store.SubtaskCards.Items.Count(c => !c.IsParentArchived)
            : cards;
        Subtitle = total == 0
            ? _context.Strings.GetString("Board_SummaryEmpty")
            : _context.Strings.Format(total == 1 ? "Board_SummaryOne" : "Board_Summary", total, _buckets.Count);
        Summary = IsFiltered ? _context.Strings.Format("Board_SummaryFiltered", cards, total) : Subtitle;
    }
}
