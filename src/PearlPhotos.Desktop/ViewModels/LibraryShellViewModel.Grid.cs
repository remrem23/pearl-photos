using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>
/// The virtualized photo grid: the loaded date groups flattened into rows (date header, row of tiles) that a
/// recycling panel shows, and a sliding window over the catalog that loads pages ahead of the scroll position and
/// drops pages far behind it, so memory and element counts depend on the window, not on the library size.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>Most photos kept loaded at once; pages far from the view are dropped and loaded again when needed.</summary>
    internal const int MaxCatalogWindowSize = 3000;

    private readonly HashSet<LibraryTimelineGroupViewModel> observedGroups = new(ReferenceEqualityComparer.Instance);
    private PhotoGridLayout photoGridLayout = new(1, 220, 147);
    private double photoGridWidth;
    private bool photoGridRebuildPending;
    private int photoGridBatchDepth;
    private bool isCatalogWindowLoading;
    private int catalogWindowGeneration;

    /// <summary>Rows shown by the grid (date headers and rows of tiles); rebuilt incrementally after loads.</summary>
    public PhotoGridRowCollection PhotoGridRows { get; } = [];

    public double PhotoGridTileWidth => photoGridLayout.TileWidth;

    public double PhotoGridTileHeight => photoGridLayout.TileHeight;

    /// <summary>Height of one row of tiles including the gap below it.</summary>
    public double PhotoGridRowHeight => photoGridLayout.TileHeight + PhotoGridItemSpacing;

    public int PhotoGridColumns => photoGridLayout.Columns;

    /// <summary>Gap to the right of each tile.</summary>
    public Thickness PhotoGridTileMargin => new(0, 0, PhotoGridItemSpacing, 0);

    public CornerRadius PhotoTileCornerRadius => SelectedThumbnailCornerStyle == ThumbnailCornerStyle.Square ? new CornerRadius(0) : new CornerRadius(13);

    /// <summary>The keyboard focus ring sits 5 px outside the tile: its corners follow the tile's.</summary>
    public CornerRadius PhotoTileFocusRingCornerRadius => SelectedThumbnailCornerStyle == ThumbnailCornerStyle.Square ? new CornerRadius(3) : new CornerRadius(18);

    public CornerRadius PhotoTileInnerCornerRadius => SelectedThumbnailCornerStyle == ThumbnailCornerStyle.Square ? new CornerRadius(0) : new CornerRadius(12);

    public bool IsCatalogWindowLoading => isCatalogWindowLoading;

    private void InitializePhotoGrid()
    {
        TimelineGroups.CollectionChanged += TimelineGroups_ChangedForGrid;
        PropertyChanged += OnPropertyChangedForGrid;
    }

    /// <summary>Called by the view when the grid's width changes; recomputes columns and tile size.</summary>
    public void UpdatePhotoGridWidth(double width)
    {
        if (width <= 0 || double.IsNaN(width) || Math.Abs(width - photoGridWidth) < 0.5)
        {
            return;
        }

        photoGridWidth = width;
        UpdatePhotoGridLayout();
    }

    /// <summary>Applies pending row changes now (the view calls this before it measures positions).</summary>
    public void FlushPhotoGridRows()
    {
        if (photoGridRebuildPending)
        {
            RebuildPhotoGridRows();
        }
    }

    /// <summary>Position of the loaded tile in the loaded window, or -1.</summary>
    internal int IndexOfLoadedAsset(string assetId)
    {
        var index = 0;
        foreach (var group in TimelineGroups)
        {
            foreach (var tile in group.Items)
            {
                if (string.Equals(tile.AssetId, assetId, StringComparison.Ordinal))
                {
                    return index;
                }

                index++;
            }
        }

        return -1;
    }

    /// <summary>
    /// Loads the next page after the loaded window (<paramref name="forward"/>) or the page before it, and drops pages
    /// at the far end when the window grows past <see cref="MaxCatalogWindowSize"/>. Runs quietly (no busy state):
    /// it is driven by scrolling.
    /// </summary>
    /// <param name="beforeApply">
    /// Called after the page is read and right before the rows change (T37): the view notes what is at its top then, so it
    /// can keep exactly that pixel in place even if it scrolled while the page was loading.
    /// </param>
    public async Task<bool> ExtendCatalogWindowAsync(bool forward, CancellationToken cancellationToken = default, Action? beforeApply = null)
    {
        if (currentPaths is not { } paths || isCatalogWindowLoading || IsBusy)
        {
            return false;
        }

        int offset, limit;
        if (forward)
        {
            if (!CanLoadMoreAssets)
            {
                return false;
            }

            offset = catalogPageOffset + CatalogLoadedCount;
            limit = CatalogPageSize;
        }
        else
        {
            if (catalogPageOffset <= 0)
            {
                return false;
            }

            offset = Math.Max(0, catalogPageOffset - CatalogPageSize);
            limit = catalogPageOffset - offset;
        }

        var generation = catalogWindowGeneration;
        isCatalogWindowLoading = true;
        try
        {
            var groups = await coordinator.GetTimelineAsync(
                paths,
                BuildCurrentCatalogQuery(offset) with { Limit = limit },
                cancellationToken).ConfigureAwait(true);
            if (generation != catalogWindowGeneration || !ReferenceEquals(paths, currentPaths))
            {
                // The catalog was reloaded (filters, navigation) while this page was loading.
                return false;
            }

            beforeApply?.Invoke();

            List<LibraryAssetTileViewModel> added;
            // Adding a page and dropping one is one change for the grid: rows are rebuilt once, at the end.
            photoGridBatchDepth++;
            try
            {
                if (forward)
                {
                    added = AppendTimelineGroups(groups, paths);
                    TrimCatalogWindow(fromStart: true);
                }
                else
                {
                    catalogPageOffset = offset;
                    added = PrependTimelineGroups(groups, paths);
                    TrimCatalogWindow(fromStart: false);
                }
            }
            finally
            {
                photoGridBatchDepth--;
            }

            CatalogLoadedCount = TimelineGroups.Sum(group => group.Count);
            CanLoadMoreAssets = catalogPageOffset + CatalogLoadedCount < PhotoTimelineTotalCount;
            RequestPageThumbnails(added);
            OnPropertyChanged(nameof(CatalogPageOffset));
            OnPropertyChanged(nameof(VisibleAssetCountLabel));
            RebuildPhotoGridRows();
            CatalogLoadVersion++;
            return added.Count > 0;
        }
        finally
        {
            isCatalogWindowLoading = false;
        }
    }

    private List<LibraryAssetTileViewModel> PrependTimelineGroups(IReadOnlyList<LibraryTimelineGroup> groups, LibraryPaths paths)
    {
        var added = new List<LibraryAssetTileViewModel>();
        // Walk backwards so each group lands in front of the ones already loaded, in order.
        for (var groupIndex = groups.Count - 1; groupIndex >= 0; groupIndex--)
        {
            var group = groups[groupIndex];
            var first = TimelineGroups.FirstOrDefault();
            if (first is not null && string.Equals(first.DateKey, group.DateKey, StringComparison.Ordinal))
            {
                for (var itemIndex = group.Items.Count - 1; itemIndex >= 0; itemIndex--)
                {
                    var tile = CreateTile(group.Items[itemIndex], paths);
                    first.InsertItem(0, tile);
                    added.Add(tile);
                }

                continue;
            }

            var created = new LibraryTimelineGroupViewModel(group, paths);
            ApplySelectionState(created.Items);
            added.AddRange(created.Items);
            TimelineGroups.Insert(0, created);
        }

        return added;
    }

    /// <summary>Drops photos from one end of the loaded window once it is larger than the cap.</summary>
    private void TrimCatalogWindow(bool fromStart)
    {
        var excess = TimelineGroups.Sum(group => group.Count) - MaxCatalogWindowSize;
        while (excess > 0 && TimelineGroups.Count > 0)
        {
            var group = fromStart ? TimelineGroups[0] : TimelineGroups[^1];
            // The offset moves first: rows are numbered by catalog position, so every rebuild sees a consistent window.
            if (group.Count <= excess)
            {
                var removed = group.Count;
                if (fromStart)
                {
                    catalogPageOffset += removed;
                }

                TimelineGroups.Remove(group);
                excess -= removed;
                continue;
            }

            if (fromStart)
            {
                catalogPageOffset += excess;
            }

            group.RemoveRange(fromStart ? 0 : group.Count - excess, excess);
            excess = 0;
        }
    }

    private LibraryAssetTileViewModel CreateTile(LibraryAssetView asset, LibraryPaths paths)
    {
        var tile = new LibraryAssetTileViewModel(asset, paths);
        if (multiSelectedAssetIds.Contains(tile.AssetId))
        {
            tile.IsMultiSelected = true;
        }

        ApplyKeyboardFocusState(tile);
        return tile;
    }

    private void ApplySelectionState(IEnumerable<LibraryAssetTileViewModel> tiles)
    {
        if (multiSelectedAssetIds.Count == 0 && focusedAssetId is null)
        {
            return;
        }

        foreach (var tile in tiles)
        {
            if (multiSelectedAssetIds.Contains(tile.AssetId))
            {
                tile.IsMultiSelected = true;
            }

            ApplyKeyboardFocusState(tile);
        }
    }

    private void OnPropertyChangedForGrid(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LibraryDisplayMode):
                UpdatePhotoGridLayout(forceRebuild: true);
                break;
            case nameof(SelectedThumbnailCornerStyle):
                OnPropertyChanged(nameof(PhotoTileCornerRadius));
                OnPropertyChanged(nameof(PhotoTileInnerCornerRadius));
                OnPropertyChanged(nameof(PhotoTileFocusRingCornerRadius));
                break;
        }
    }

    /// <summary>
    /// The list view's rows leave this much room at the right for the year scrubber's month bubble, so it never covers a
    /// row (its size, its heart; T51).
    /// </summary>
    public const double ListBubbleRoom = 96;

    private void UpdatePhotoGridLayout(bool forceRebuild = false)
    {
        var layout = PhotoGridLayout.Calculate(
            IsListDisplayMode ? Math.Max(0, photoGridWidth - ListBubbleRoom) : photoGridWidth,
            PhotoGridMinItemWidth,
            PhotoGridMaxItemWidth,
            PhotoGridItemSpacing,
            PhotoGridAspectRatio);
        var columnsChanged = layout.Columns != photoGridLayout.Columns;
        if (layout != photoGridLayout)
        {
            photoGridLayout = layout;
            OnPropertyChanged(nameof(PhotoGridTileWidth));
            OnPropertyChanged(nameof(PhotoGridTileHeight));
            OnPropertyChanged(nameof(PhotoGridRowHeight));
            OnPropertyChanged(nameof(PhotoGridColumns));
        }

        if (forceRebuild)
        {
            OnPropertyChanged(nameof(PhotoGridTileMargin));
        }

        if (columnsChanged || forceRebuild)
        {
            RebuildPhotoGridRows();
        }
    }

    private void TimelineGroups_ChangedForGrid(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var group in observedGroups)
            {
                group.Items.CollectionChanged -= GroupItems_ChangedForGrid;
            }

            observedGroups.Clear();
        }

        if (e.OldItems is not null)
        {
            foreach (LibraryTimelineGroupViewModel group in e.OldItems)
            {
                if (observedGroups.Remove(group))
                {
                    group.Items.CollectionChanged -= GroupItems_ChangedForGrid;
                }
            }
        }

        foreach (var group in TimelineGroups)
        {
            if (observedGroups.Add(group))
            {
                group.Items.CollectionChanged += GroupItems_ChangedForGrid;
            }
        }

        SchedulePhotoGridRebuild();
    }

    private void GroupItems_ChangedForGrid(object? sender, NotifyCollectionChangedEventArgs e)
        => SchedulePhotoGridRebuild();

    /// <summary>Many changes in one pass (a page of items added one by one) become one row update.</summary>
    private void SchedulePhotoGridRebuild()
    {
        if (photoGridRebuildPending)
        {
            return;
        }

        photoGridRebuildPending = true;
        if (photoGridBatchDepth > 0)
        {
            // Inside a batch: the batch rebuilds once when it ends.
            return;
        }

        if (uiContext is not System.Windows.Threading.DispatcherSynchronizationContext dispatcherContext)
        {
            // No UI dispatcher (view model tests): rows must never be rebuilt from another thread.
            RebuildPhotoGridRows();
            return;
        }

        dispatcherContext.Post(_ => FlushPhotoGridRows(), null);
    }

    private void RebuildPhotoGridRows()
    {
        photoGridRebuildPending = false;
        var rows = PhotoGridRowBuilder.Build(TimelineGroups, photoGridLayout.Columns, IsListDisplayMode, null, null, PhotoGridRows, catalogPageOffset);
        PhotoGridRowBuilder.Apply(PhotoGridRows, rows);
    }
}
