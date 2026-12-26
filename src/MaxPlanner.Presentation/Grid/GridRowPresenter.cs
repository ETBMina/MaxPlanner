using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MaxPlanner.Presentation.Grid;

/// <summary>
/// The cells of one Grid row, created in code for the displayed columns (the column set is configurable, B-07).
/// It follows its row ViewModel: display values refresh in place, and the editing cell switches to its typed
/// inline editor; flyout editors are opened by the page. Subscriptions and cells live only while the row is loaded,
/// so recycled containers never keep a row alive (<see cref="GridRowAttachment"/>).
/// </summary>
public sealed partial class GridRowPresenter : Panel
{
    private readonly List<GridColumnViewModel> _columns = [];
    private IGridCellHost? _host;
    private GridRowViewModel? _row;

    public GridRowPresenter()
    {
        Height = GridColumnLayout.RowHeight;
        Loaded += (_, _) => UpdateAttachment();
        Unloaded += (_, _) => UpdateAttachment();
        DataContextChanged += (_, args) => SetRow(args.NewValue as GridRowViewModel);
    }

    protected override Size MeasureOverride(Size availableSize) => GridColumnLayout.Measure(Children, _columns, GridColumnLayout.RowHeight);

    protected override Size ArrangeOverride(Size finalSize)
    {
        GridColumnLayout.Arrange(Children, _columns, GridColumnLayout.RowHeight, _host?.FrozenOffset ?? 0, _host?.IsFirstColumnFrozen == true);
        return new Size(finalSize.Width, GridColumnLayout.RowHeight);
    }

    private void UpdateAttachment()
    {
        switch (GridRowAttachment.Next(IsLoaded, isAttached: _host is not null))
        {
            case GridRowAttachmentChange.Attach:
                Attach();
                break;
            case GridRowAttachmentChange.Detach:
                Detach();
                break;
            default:
                // The cells, and an open editor in them, stay; only a different row refreshes them.
                SetRow(DataContext as GridRowViewModel);
                break;
        }
    }

    private void Attach()
    {
        _host = GridVisualTree.FindHost(this);
        if (_host is null)
        {
            return;
        }

        _host.DisplayLayoutChanged += OnDisplayLayoutChanged;

        // A detached presenter has no cells, so this fills nothing; Rebuild creates and fills every cell once.
        SetRow(DataContext as GridRowViewModel);
        Rebuild();
    }

    private void Detach()
    {
        if (_host is not null)
        {
            _host.DisplayLayoutChanged -= OnDisplayLayoutChanged;
            _host = null;
        }

        // The cells go too: their content holds the row (for example the row menu's click handler).
        UnsubscribeColumns();
        Children.Clear();
        SetRow(null);
    }

    /// <summary>Follows <paramref name="row"/>; a detached presenter follows none.</summary>
    private void SetRow(GridRowViewModel? row)
    {
        if (_host is null)
        {
            row = null;
        }

        if (ReferenceEquals(row, _row))
        {
            return;
        }

        if (_row is not null)
        {
            _row.PropertyChanged -= OnRowPropertyChanged;
            _row.DisplayChanged -= OnRowDisplayChanged;
        }

        _row = row;
        if (_row is not null)
        {
            _row.PropertyChanged += OnRowPropertyChanged;
            _row.DisplayChanged += OnRowDisplayChanged;
        }

        RefreshAll();
    }

    private void OnDisplayLayoutChanged(object? sender, EventArgs e) => Rebuild();

    private void Rebuild()
    {
        UnsubscribeColumns();
        Children.Clear();
        if (_host is null)
        {
            return;
        }

        _columns.AddRange(_host.DisplayColumns);
        foreach (var column in _columns)
        {
            column.PropertyChanged += OnColumnPropertyChanged;
            Children.Add(new GridCell { Column = column.Key });
        }

        RefreshAll();
        InvalidateMeasure();
    }

    private void UnsubscribeColumns()
    {
        foreach (var column in _columns)
        {
            column.PropertyChanged -= OnColumnPropertyChanged;
        }

        _columns.Clear();
    }

    private void OnColumnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GridColumnViewModel.Width))
        {
            InvalidateMeasure();
        }
    }

    private void OnRowDisplayChanged(object? sender, EventArgs e) => RefreshAll();

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GridRowViewModel.EditingColumn) or nameof(GridRowViewModel.IsSaving))
        {
            RefreshAll();
        }
    }

    private void RefreshAll()
    {
        for (var i = 0; i < Children.Count && i < _columns.Count; i++)
        {
            if (Children[i] is GridCell cell)
            {
                Refresh(cell, _columns[i], i == 0 && _host?.IsFirstColumnFrozen == true);
            }
        }
    }

    private void Refresh(GridCell cell, GridColumnViewModel column, bool isFrozen)
    {
        cell.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[isFrozen ? "GridFrozenCellStyle" : "GridCellStyle"];
        if (_row is not { } row || _host is not { } host)
        {
            cell.Content = null;
            return;
        }

        var isInlineEditing = row.EditingColumn == column.Key && !column.UsesFlyout;
        if (isInlineEditing)
        {
            // An open editor is kept across refreshes so typing, focus, and the draft are never reset.
            if (cell.Content is not FrameworkElement { Tag: GridCellContent.EditorTag })
            {
                cell.Content = GridCellContent.CreateEditor(row, column, host);
            }

            return;
        }

        cell.Content = GridCellContent.CreateDisplay(row, column, host);
        AutomationProperties.SetName(cell, row.FullValue(column.Key));
    }
}
