using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// Album management: rename, delete an album, and remove items from an open album. An album is only a catalog list:
/// none of these actions touches a photo, its file on disk, or Trash. An open album is shown by the library grid with
/// the album as its catalog filter, so it pages and scrolls exactly like All Photos whatever its size.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>Removing this many items or more from an album asks first; fewer are removed at once, with Undo.</summary>
    public const int AlbumRemovalConfirmationThreshold = 20;

    private string albumNotice = "";
    private bool isLoadingAlbumContents;
    private AlbumRemoval? lastAlbumRemoval;

    public ICommand RenameAlbumCommand { get; }

    public ICommand DeleteAlbumCommand { get; }

    public ICommand RemoveSelectedFromAlbumCommand { get; }

    public ICommand UndoAlbumRemovalCommand { get; }

    public ICommand ClearAlbumSelectionCommand { get; }

    public ICommand DismissAlbumNoticeCommand { get; }

    /// <summary>An album is open in the library grid: the selection and the bulk actions apply to its items.</summary>
    public bool IsAlbumSurfaceActive => IsLibraryPage && SelectedAlbum is not null;

    /// <summary>
    /// The open album's items currently loaded by the grid (its sliding window over the album, not necessarily all of
    /// it); empty when no album is open.
    /// </summary>
    public IReadOnlyList<LibraryAssetTileViewModel> AlbumAssets
        => IsAlbumSurfaceActive ? EnumerateVisibleAssets().ToArray() : [];

    /// <summary>Items the album actions apply to: the multi-selection (loaded or not), or else the one focused item.</summary>
    public int AlbumSelectionCount => IsAlbumSurfaceActive ? GetActionAssetIds().Count : 0;

    public bool IsAlbumSelectionBarVisible => AlbumSelectionCount > 0;

    public string AlbumSelectionSummary => PearlText.Format(Strings.Albums_SelectedCount, AlbumSelectionCount);

    /// <summary>The open album has no items (not shown while its items are still loading, so it never flashes).</summary>
    public bool IsOpenAlbumEmpty => IsAlbumSurfaceActive && !isLoadingAlbumContents && TimelineGroups.Count == 0 && !HasActiveFilterChoices;

    /// <summary>The last album action's outcome, shown on the Albums page (the window has no status bar).</summary>
    public string AlbumNotice
    {
        get => albumNotice;
        private set
        {
            if (SetProperty(ref albumNotice, value))
            {
                OnPropertyChanged(nameof(IsAlbumNoticeVisible));
                OnPropertyChanged(nameof(IsAlbumNoticeBarVisible));
            }
        }
    }

    public bool IsAlbumNoticeVisible => !string.IsNullOrEmpty(AlbumNotice);

    /// <summary>The notice that floats over an open album's photos (with Undo after Remove from Album).</summary>
    public bool IsAlbumNoticeBarVisible => IsAlbumSurfaceActive && IsAlbumNoticeVisible;

    /// <summary>The library's own title ("All Photos", "Favorites"); an open album shows its header instead.</summary>
    public bool IsLibraryGridTitleVisible => !IsAlbumSurfaceActive;

    public bool CanUndoAlbumRemoval => lastAlbumRemoval is not null;

    public Task RenameAlbumAsync(AlbumCardViewModel? album)
        => RunGuardedAsync(async () =>
        {
            if (album is null)
            {
                throw new InvalidOperationException("Choose an album to rename.");
            }

            var paths = RequirePaths();
            var otherNames = Albums
                .Where(candidate => !string.Equals(candidate.AlbumId, album.AlbumId, StringComparison.Ordinal))
                .Select(candidate => candidate.Name)
                .ToArray();
            var previousName = album.Name;
            AlbumSummary? renamed = null;
            var saved = await albumPickerService.RenameAlbumAsync(previousName, otherNames, async name =>
            {
                try
                {
                    renamed = await coordinator.RenameAlbumAsync(paths, album.AlbumId, name).ConfigureAwait(true);
                    return null;
                }
                catch (AlbumNameTakenException ex)
                {
                    return Reason(ex);
                }
                catch (ArgumentException)
                {
                    return Strings.AlbumRename_EnterName;
                }
                catch (LibraryLockException)
                {
                    return Strings.Albums_LibraryBusy;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return Reason(ex);
                }
            }).ConfigureAwait(true);

            if (!saved || renamed is null)
            {
                StatusMessage = Strings.Albums_RenameCancelled;
                return;
            }

            album.Update(renamed, album.CoverThumbnailPath);
            OnPropertyChanged(nameof(AlbumsPageTitle));
            OnPropertyChanged(nameof(LibraryGridTitle));
            StatusMessage = PearlText.Format(Strings.Albums_Renamed, previousName, renamed.Name);
            await RefreshAlbumsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Albums_RenameFailed);

    public Task DeleteAlbumAsync(AlbumCardViewModel? album)
        => RunGuardedAsync(async () =>
        {
            if (album is null)
            {
                throw new InvalidOperationException("Choose an album to delete.");
            }

            var paths = RequirePaths();
            if (!confirmationService.Confirm(PearlText.Format(Strings.Albums_DeleteConfirmTitle, album.Name), BuildDeleteAlbumMessage(album), Strings.Albums_DeleteAlbum, ConfirmationKind.Destructive))
            {
                StatusMessage = Strings.Albums_DeleteCancelled;
                return;
            }

            await coordinator.DeleteAlbumAsync(paths, album.AlbumId).ConfigureAwait(true);

            if (string.Equals(SelectedAlbum?.AlbumId, album.AlbumId, StringComparison.Ordinal))
            {
                CloseAlbum();
            }

            if (string.Equals(lastAlbumRemoval?.AlbumId, album.AlbumId, StringComparison.Ordinal))
            {
                SetLastAlbumRemoval(null);
            }

            var card = Albums.FirstOrDefault(candidate => string.Equals(candidate.AlbumId, album.AlbumId, StringComparison.Ordinal));
            if (card is not null)
            {
                Albums.Remove(card);
            }

            AlbumCount = Albums.Count;
            OnPropertyChanged(nameof(HasAlbums));
            OnPropertyChanged(nameof(HasNoAlbums));
            AlbumNotice = album.AssetCount == 0
                ? PearlText.Format(Strings.Albums_Deleted, album.Name)
                : PearlText.Plural(Strings.Albums_DeletedItemsStay, album.AssetCount, album.Name);
            StatusMessage = AlbumNotice;
            await RefreshAlbumsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Albums_DeleteFailed);

    public Task RemoveSelectedFromAlbumAsync()
        => RunGuardedAsync(async () =>
        {
            var album = IsAlbumSurfaceActive ? SelectedAlbum! : throw new InvalidOperationException("Open an album first.");
            var paths = RequirePaths();
            var assetIds = GetActionAssetIds();
            if (assetIds.Count == 0)
            {
                throw new InvalidOperationException("Select one or more items to remove from the album.");
            }

            if (assetIds.Count >= AlbumRemovalConfirmationThreshold
                && !confirmationService.Confirm(
                    PearlText.Plural(Strings.Albums_RemoveConfirmTitle, assetIds.Count, album.Name),
                    Strings.Albums_RemoveConfirmMessage,
                    PearlText.Plural(Strings.Albums_RemoveItems, assetIds.Count),
                    ConfirmationKind.Normal,
                    PearlIconKind.Albums))
            {
                StatusMessage = Strings.Albums_RemoveCancelled;
                return;
            }

            await coordinator.RemoveAssetsFromAlbumAsync(paths, album.AlbumId, assetIds).ConfigureAwait(true);

            ClearAssetSelection();
            SelectedAsset = null;
            ContextAsset = null;
            AssetDetails = AssetDetailsPanelViewModel.Empty;
            var removed = TakeTilesOutOfGrid(assetIds);
            if (removed.AllWereLoaded)
            {
                // Taken out where they are: the grid keeps its place, nothing is reloaded.
                await RefreshAlbumTimelineCountsAsync(paths).ConfigureAwait(true);
            }
            else
            {
                // Some were outside the loaded window (a selection made far away): positions before the window moved too.
                await ReloadAlbumWindowAsync(paths).ConfigureAwait(true);
            }

            SetLastAlbumRemoval(new AlbumRemoval(album.AlbumId, assetIds, removed, CaptureWindowStamp()));
            AlbumNotice = PearlText.Plural(Strings.Albums_RemovedItems, assetIds.Count, album.Name);
            StatusMessage = AlbumNotice;
            RaiseAlbumSelectionState();
            await RefreshAlbumsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Albums_RemoveFailed);

    public Task UndoAlbumRemovalAsync()
        => RunGuardedAsync(async () =>
        {
            if (lastAlbumRemoval is not { } removal)
            {
                return;
            }

            var paths = RequirePaths();
            await coordinator.AddAssetsToAlbumAsync(paths, removal.AlbumId, removal.AssetIds).ConfigureAwait(true);
            SetLastAlbumRemoval(null);

            if (IsAlbumSurfaceActive && string.Equals(SelectedAlbum!.AlbumId, removal.AlbumId, StringComparison.Ordinal))
            {
                if (removal.Grid.AllWereLoaded && removal.WindowAfter == CaptureWindowStamp())
                {
                    // The grid is as the removal left it: put the same tiles back where they were (no reload, no flicker).
                    PutTilesBackInGrid(removal.Grid);
                    await RefreshAlbumTimelineCountsAsync(paths).ConfigureAwait(true);
                }
                else
                {
                    await ReloadAlbumWindowAsync(paths).ConfigureAwait(true);
                }
            }

            AlbumNotice = PearlText.Plural(Strings.Albums_PutBack, removal.AssetIds.Count);
            StatusMessage = AlbumNotice;
            await RefreshAlbumsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Albums_UndoFailed);

    /// <summary>Hides the notice; Undo goes with it.</summary>
    public void DismissAlbumNotice()
    {
        AlbumNotice = "";
        SetLastAlbumRemoval(null);
    }

    /// <summary>Clears what the album actions apply to: the multi-selection and the focused item.</summary>
    public void ClearAlbumSelection()
    {
        if (!IsAlbumSurfaceActive)
        {
            return;
        }

        ClearAssetSelection();
        SelectedAsset = null;
        AssetDetails = AssetDetailsPanelViewModel.Empty;
        RaiseAlbumSelectionState();
    }

    private static string BuildDeleteAlbumMessage(AlbumCardViewModel album)
        // The title names the album (T66); the sentence says what stays.
        => album.AssetCount == 0
            ? Strings.Albums_DeleteMessageEmpty
            : PearlText.Plural(Strings.Albums_DeleteMessageItems, album.AssetCount);

    /// <summary>"1 item", "3 items" ("1 объект", "3 объекта").</summary>
    private static string DescribeItems(int count) => PearlText.Plural(Strings.Count_Items, count);

    /// <summary>"1 file", "3 files" ("1 файл", "3 файла").</summary>
    private static string DescribeFiles(int count) => PearlText.Plural(Strings.Count_Files, count);

    /// <summary>Opening an album: its items are a new selection surface, so nothing selected elsewhere carries over.</summary>
    private void EnterAlbumSurface()
    {
        ClearSelectionForSurfaceChange();
        AlbumNotice = "";
        SetLastAlbumRemoval(null);
    }

    /// <summary>Leaving an open album: its selection must not act on the library grid afterwards.</summary>
    private void LeaveAlbumSurface()
    {
        ClearSelectionForSurfaceChange();
        // T186: the album's Filters stay with the album.
        ResetFilterChoicesQuietly();
        AlbumNotice = "";
        SetLastAlbumRemoval(null);
    }

    private void ClearSelectionForSurfaceChange()
    {
        ResetGridFocus();
        ClearAssetSelection();
        assetSelectionAnchor = null;
        SelectedAsset = null;
        ContextAsset = null;
        AssetDetails = AssetDetailsPanelViewModel.Empty;
    }

    /// <summary>
    /// Takes the tiles of <paramref name="assetIds"/> out of the loaded window, remembering each one's place (and the
    /// date group itself when it becomes empty) so Undo can put the same objects back. One grid update at the end.
    /// </summary>
    private RemovedFromGrid TakeTilesOutOfGrid(IReadOnlyCollection<string> assetIds)
    {
        var wanted = new HashSet<string>(assetIds, StringComparer.Ordinal);
        var groups = new List<RemovedGroup>();
        photoGridBatchDepth++;
        try
        {
            for (var groupIndex = TimelineGroups.Count - 1; groupIndex >= 0; groupIndex--)
            {
                var group = TimelineGroups[groupIndex];
                var tiles = new List<RemovedTile>();
                for (var itemIndex = group.Items.Count - 1; itemIndex >= 0; itemIndex--)
                {
                    var tile = group.Items[itemIndex];
                    if (wanted.Remove(tile.AssetId))
                    {
                        tiles.Add(new RemovedTile(itemIndex, tile));
                        group.RemoveRange(itemIndex, 1);
                    }
                }

                if (tiles.Count == 0)
                {
                    continue;
                }

                tiles.Reverse();
                var groupRemoved = group.Count == 0;
                if (groupRemoved)
                {
                    TimelineGroups.RemoveAt(groupIndex);
                }

                groups.Add(new RemovedGroup(groupIndex, group, groupRemoved, tiles));
            }
        }
        finally
        {
            photoGridBatchDepth--;
        }

        groups.Reverse();
        AfterGridItemsChanged();
        return new RemovedFromGrid(groups, AllWereLoaded: wanted.Count == 0);
    }

    private void PutTilesBackInGrid(RemovedFromGrid removed)
    {
        photoGridBatchDepth++;
        try
        {
            // Ascending order: every index refers to the grid as it was, and the earlier ones are back already.
            foreach (var entry in removed.Groups)
            {
                foreach (var tile in entry.Tiles)
                {
                    entry.Group.InsertItem(Math.Min(tile.Index, entry.Group.Count), tile.Tile);
                }

                if (entry.GroupRemoved)
                {
                    TimelineGroups.Insert(Math.Min(entry.GroupIndex, TimelineGroups.Count), entry.Group);
                }
            }
        }
        finally
        {
            photoGridBatchDepth--;
        }

        AfterGridItemsChanged();
    }

    private void AfterGridItemsChanged()
    {
        CatalogLoadedCount = TimelineGroups.Sum(group => group.Count);
        OnPropertyChanged(nameof(IsOpenAlbumEmpty));
        RebuildPhotoGridRows();
        CatalogLoadVersion++;
    }

    /// <summary>The album's total and month counts after its items changed (one query; the loaded window stays).</summary>
    private async Task RefreshAlbumTimelineCountsAsync(LibraryPaths paths)
    {
        var entries = await coordinator.GetDateTimelineAsync(paths, BuildCurrentCatalogQuery(0), CancellationToken.None).ConfigureAwait(true);
        SetPhotoDateTimeline(entries);
        CanLoadMoreAssets = catalogPageOffset + CatalogLoadedCount < PhotoTimelineTotalCount;
    }

    /// <summary>Reloads the album's window near where the user is (used when an in-place update is not possible).</summary>
    private async Task ReloadAlbumWindowAsync(LibraryPaths paths)
    {
        var entries = await coordinator.GetDateTimelineAsync(paths, BuildCurrentCatalogQuery(0), CancellationToken.None).ConfigureAwait(true);
        SetPhotoDateTimeline(entries);
        var offset = (int)Math.Clamp(catalogPageOffset, 0, Math.Max(0, PhotoTimelineTotalCount - 1));
        await LoadCatalogWindowCoreAsync(offset, CancellationToken.None).ConfigureAwait(true);
        OnPropertyChanged(nameof(IsOpenAlbumEmpty));
    }

    private (int Generation, int Offset, int Loaded) CaptureWindowStamp()
        => (catalogWindowGeneration, catalogPageOffset, CatalogLoadedCount);

    private void SetAlbumContentsLoading(bool loading)
    {
        isLoadingAlbumContents = loading;
        OnPropertyChanged(nameof(IsOpenAlbumEmpty));
    }

    private void SetLastAlbumRemoval(AlbumRemoval? removal)
    {
        lastAlbumRemoval = removal;
        OnPropertyChanged(nameof(CanUndoAlbumRemoval));
        (UndoAlbumRemovalCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void RaiseAlbumSelectionState()
    {
        OnPropertyChanged(nameof(IsAlbumSurfaceActive));
        OnPropertyChanged(nameof(IsAlbumContentsVisible));
        OnPropertyChanged(nameof(IsAlbumListVisible));
        OnPropertyChanged(nameof(IsOpenAlbumEmpty));
        OnPropertyChanged(nameof(IsAlbumNoticeBarVisible));
        OnPropertyChanged(nameof(IsLibraryGridTitleVisible));
        OnPropertyChanged(nameof(IsLibrarySelectionBarVisible));
        OnPropertyChanged(nameof(IsCatalogFilterBarVisible));
        OnPropertyChanged(nameof(IsCatalogFilterBannerVisible));
        RaiseCatalogEmptyState();
        OnPropertyChanged(nameof(AlbumSelectionCount));
        OnPropertyChanged(nameof(IsAlbumSelectionBarVisible));
        OnPropertyChanged(nameof(AlbumSelectionSummary));
    }

    private void RaiseAlbumCommandState()
    {
        foreach (var command in new[] { RemoveSelectedFromAlbumCommand, UndoAlbumRemovalCommand }.OfType<AsyncRelayCommand>())
        {
            command.RaiseCanExecuteChanged();
        }

        foreach (var command in new[] { RenameAlbumCommand, DeleteAlbumCommand, ClearAlbumSelectionCommand }.OfType<RelayCommand>())
        {
            command.RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// Brings the album cards in line with the catalog in place: cards are matched by album id, updated, moved into
    /// the catalog's order, added or removed. Nothing is cleared and rebuilt, so the list does not flicker, and a
    /// card can never appear twice.
    /// </summary>
    private void ReconcileAlbumCards(IReadOnlyList<(AlbumSummary Summary, string? CoverPath)> albums)
    {
        for (var index = 0; index < albums.Count; index++)
        {
            var (summary, coverPath) = albums[index];
            var existingIndex = -1;
            for (var candidate = index; candidate < Albums.Count; candidate++)
            {
                if (string.Equals(Albums[candidate].AlbumId, summary.AlbumId, StringComparison.Ordinal))
                {
                    existingIndex = candidate;
                    break;
                }
            }

            if (existingIndex < 0)
            {
                Albums.Insert(index, new AlbumCardViewModel(summary, coverPath));
                continue;
            }

            Albums[existingIndex].Update(summary, coverPath);
            if (existingIndex != index)
            {
                Albums.Move(existingIndex, index);
            }
        }

        while (Albums.Count > albums.Count)
        {
            Albums.RemoveAt(Albums.Count - 1);
        }
    }

    private sealed record RemovedTile(int Index, LibraryAssetTileViewModel Tile);

    /// <summary>A date group that lost tiles: its place, the group object, and whether it was taken out entirely.</summary>
    private sealed record RemovedGroup(int GroupIndex, LibraryTimelineGroupViewModel Group, bool GroupRemoved, IReadOnlyList<RemovedTile> Tiles);

    private sealed record RemovedFromGrid(IReadOnlyList<RemovedGroup> Groups, bool AllWereLoaded);

    private sealed record AlbumRemoval(
        string AlbumId,
        IReadOnlyList<string> AssetIds,
        RemovedFromGrid Grid,
        (int Generation, int Offset, int Loaded) WindowAfter);
}
