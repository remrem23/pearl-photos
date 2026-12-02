using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>
/// The grid while the catalog changes underneath it (T95): a folder being added writes thousands of rows a second, and
/// capture dates arriving later move photos to their real place. The loaded window is read again around the photo at
/// the top of the screen and merged in place (tiles that did not change are kept, so their pictures stay), and the view
/// puts that photo back on the very pixel it was on. Nothing is emptied and loaded again from the top, also when the
/// person has scrolled far down.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>
    /// Set by the view: the photos of the top rows on screen, top left first (empty when the grid is not on screen). The
    /// window is read again around the first of them whose date did not change, so it stays loaded and in its place
    /// wherever new rows or dates put the others.
    /// </summary>
    internal Func<IReadOnlyList<string>>? GridAnchorCandidates { get; set; }

    /// <summary>The photo the last merge kept in place (the view puts it back on its pixel).</summary>
    internal string? MergeAnchorAssetId { get; private set; }

    /// <summary>How many photos of the top rows are tried as the one that stays (each costs a read of the window).</summary>
    private const int MergeAnchorTries = 3;

    /// <summary>Right before the grid's rows change in place: the view notes what is at the top of the screen.</summary>
    public event EventHandler? GridRowsChanging;

    /// <summary>Right after: the view puts that photo back where it was.</summary>
    public event EventHandler? GridRowsChanged;

    /// <summary>How many times the loaded window was merged in place (tests, performance harness).</summary>
    internal int CatalogWindowMerges { get; private set; }

    /// <summary>
    /// Brings the loaded window up to date without emptying it: the same filters, the window read again around the photo
    /// at the top of the screen (the same number of photos before it as now), new and changed tiles merged in. A full
    /// load when there is nothing to merge into (another query, an empty grid).
    /// </summary>
    internal async Task RefreshCatalogInPlaceAsync(CancellationToken cancellationToken)
    {
        await catalogRefreshGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (currentPaths is not { } paths)
            {
                return;
            }

            var query = BuildCurrentCatalogQuery(0);
            if (loadedCatalogQuery is not { } loaded || loaded != query || TimelineGroups.Count == 0)
            {
                await LoadCatalogPageCoreAsync(append: false, cancellationToken).ConfigureAwait(true);
                return;
            }

            await MergeCatalogWindowCoreAsync(paths, query, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            catalogRefreshGate.Release();
        }
    }

    private async Task MergeCatalogWindowCoreAsync(LibraryPaths paths, LibraryCatalogQuery query, CancellationToken cancellationToken)
    {
        var generation = ++catalogWindowGeneration;
        var loadedTiles = TimelineGroups.SelectMany(group => group.Items).ToList();
        var candidates = (GridAnchorCandidates?.Invoke() ?? [])
            .Select(id => (Id: id, Local: loadedTiles.FindIndex(tile => tile.AssetId == id)))
            .Where(candidate => candidate.Local >= 0)
            .Take(MergeAnchorTries)
            .ToList();
        // A window that reached the end of the catalog takes in what was added after it, up to the cap.
        var limit = !CanLoadMoreAssets ? MaxCatalogWindowSize : Math.Clamp(CatalogLoadedCount, CatalogPageSize, MaxCatalogWindowSize);
        isCatalogWindowLoading = true;
        IReadOnlyList<LibraryDateTimelineEntry> timeline;
        IReadOnlyList<LibraryTimelineGroup>? groups = null;
        var start = catalogPageOffset;
        string? anchor = null;
        try
        {
            timeline = await coordinator.GetDateTimelineAsync(paths, query, cancellationToken).ConfigureAwait(true);
            foreach (var (id, local) in candidates)
            {
                if (await coordinator.GetCatalogPositionAsync(paths, query, id, cancellationToken).ConfigureAwait(true) is not { } position)
                {
                    continue;
                }

                // As many photos before it as now, so the rows above it (and the room to scroll up) stay the same.
                start = (int)Math.Max(0, position - local);
                groups = await coordinator.GetTimelineAsync(paths, query with { Offset = start, Limit = limit }, cancellationToken).ConfigureAwait(true);
                anchor = id;
                var now = groups.SelectMany(group => group.Items).FirstOrDefault(asset => asset.AssetId == id);
                if (now is not null && now.DisplayDateUtc == loadedTiles[local].DisplayDateUtc)
                {
                    break;
                }

                // Its own capture date came: it moves to its day. The next photo of the top rows is the one that stays.
            }

            if (groups is null)
            {
                start = catalogPageOffset;
                groups = await coordinator.GetTimelineAsync(paths, query with { Offset = start, Limit = limit }, cancellationToken).ConfigureAwait(true);
            }
        }
        finally
        {
            isCatalogWindowLoading = false;
        }

        if (generation != catalogWindowGeneration || !ReferenceEquals(paths, currentPaths))
        {
            // Filters, a navigation or a jump replaced the window meanwhile: theirs is newer.
            return;
        }

        MergeAnchorAssetId = anchor;
        GridRowsChanging?.Invoke(this, EventArgs.Empty);
        SetPhotoDateTimeline(timeline);
        List<LibraryAssetTileViewModel> created;
        photoGridBatchDepth++;
        try
        {
            catalogPageOffset = start;
            created = ReplaceTimelineGroups(groups, paths);
        }
        finally
        {
            photoGridBatchDepth--;
        }

        CatalogLoadedCount = TimelineGroups.Sum(group => group.Count);
        CanLoadMoreAssets = catalogPageOffset + CatalogLoadedCount < PhotoTimelineTotalCount;
        RequestPageThumbnails(created);
        RebuildPhotoGridRows();
        OnPropertyChanged(nameof(CatalogPageOffset));
        OnPropertyChanged(nameof(VisibleAssetCountLabel));
        RaiseCatalogEmptyState();
        CatalogWindowMerges++;
        CatalogLoadVersion++;
        GridRowsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The window's new contents, in their date groups. A tile whose photo did not change is the same object as before
    /// (its picture, its selection); a changed photo gets a new tile, which finds its picture in the thumbnail cache.
    /// Returns the new tiles.
    /// </summary>
    private List<LibraryAssetTileViewModel> ReplaceTimelineGroups(IReadOnlyList<LibraryTimelineGroup> groups, LibraryPaths paths)
    {
        var kept = new Dictionary<string, LibraryAssetTileViewModel>(StringComparer.Ordinal);
        foreach (var group in TimelineGroups)
        {
            foreach (var tile in group.Items)
            {
                kept[tile.AssetId] = tile;
            }
        }

        var created = new List<LibraryAssetTileViewModel>();
        var replacement = new List<LibraryTimelineGroupViewModel>(groups.Count);
        foreach (var group in groups)
        {
            var tiles = new List<LibraryAssetTileViewModel>(group.Items.Count);
            foreach (var asset in group.Items)
            {
                if (kept.TryGetValue(asset.AssetId, out var tile) && tile.IsUpToDateWith(asset))
                {
                    if (!tile.HasThumbnail && asset.SmallThumbnailStatus == ThumbnailStatus.Completed
                        && LibraryAssetTileViewModel.ResolveThumbnailPath(paths, asset.SmallThumbnailPath, asset.SmallThumbnailStatus) is { } path)
                    {
                        // Made while the tile was off screen and its update was not seen.
                        tile.ApplyThumbnail(ThumbnailStatus.Completed, path);
                    }

                    tiles.Add(tile);
                    continue;
                }

                var fresh = CreateTile(asset, paths);
                tiles.Add(fresh);
                created.Add(fresh);
                // The photo changed (its file, its date): its thumbnail is looked at again once (T105).
                settledThumbnails.Remove(asset.AssetId);
            }

            replacement.Add(new LibraryTimelineGroupViewModel(group, tiles));
        }

        TimelineGroups.Clear();
        foreach (var group in replacement)
        {
            TimelineGroups.Add(group);
        }

        if (SelectedAsset is { } selected && !created.Contains(selected) && created.FirstOrDefault(tile => tile.AssetId == selected.AssetId) is { } newer)
        {
            SelectedAsset = newer;
        }

        return created;
    }
}
