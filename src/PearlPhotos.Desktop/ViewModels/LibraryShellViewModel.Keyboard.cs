namespace PearlPhotos.Desktop;

/// <summary>
/// Keyboard use of the photo grid (All Photos, Recently Added, Favorites, search results, an open album): a focused photo
/// that arrows, Page Up/Down and Home/End move, selection that follows it (plain), extends from the anchor (Shift) or stays
/// (Ctrl, with Ctrl+Space to toggle the focused photo), and Enter to open it. The focus is kept by asset id, so it survives
/// the sliding window loading and dropping pages and rows being recycled. Moves inside the loaded window read the existing
/// rows only; at the window's edge they load the next page like scrolling does, and Home/End load the window at the first
/// or last photo like a timeline jump. The details panel follows after a short pause, not on every key press.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>How long the focus must rest on a photo before the details panel loads it.</summary>
    internal static TimeSpan KeyboardDetailsDelay { get; set; } = TimeSpan.FromMilliseconds(180);

    private string? focusedAssetId;
    private bool isFocusRingVisible;
    private int? preferredGridColumn;
    private int keyboardDetailsVersion;
    private bool isGridMoveRunning;

    /// <summary>The grid's keyboard focus moved to this photo: the view scrolls it into sight and keeps keyboard focus on the grid.</summary>
    public event EventHandler<LibraryAssetTileViewModel>? GridFocusMoved;

    public string? FocusedAssetId => focusedAssetId;

    /// <summary>The focused photo, when its page is loaded.</summary>
    public LibraryAssetTileViewModel? FocusedAsset
        => focusedAssetId is null ? null : FindLoadedTile(focusedAssetId);

    /// <summary>
    /// Moves the keyboard focus. <paramref name="extendSelection"/> (Shift) selects from the anchor to the new photo;
    /// <paramref name="keepSelection"/> (Ctrl) moves the focus only; neither selects just the new photo, like a click.
    /// <paramref name="startIfNone"/> is where the first key press lands when nothing is focused yet (the first photo on
    /// screen).
    /// </summary>
    public async Task<bool> MoveGridFocusAsync(
        PhotoGridMove move,
        bool extendSelection = false,
        bool keepSelection = false,
        int rowsPerPage = 1,
        LibraryAssetTileViewModel? startIfNone = null)
    {
        if (!IsCatalogViewVisible || isGridMoveRunning)
        {
            return false;
        }

        var current = FocusedAsset ?? (SelectedAsset is { } selected ? FindLoadedTile(selected.AssetId) : null);
        if (current is null)
        {
            var start = startIfNone ?? EnumerateVisibleAssets().FirstOrDefault();
            if (start is null)
            {
                return false;
            }

            preferredGridColumn = null;
            ApplyKeyboardFocus(start, previous: null, extendSelection, keepSelection, anchorBefore: true);
            return true;
        }

        FlushPhotoGridRows();
        var result = PhotoGridNavigator.Move(PhotoGridRows, current.AssetId, move, preferredGridColumn, rowsPerPage);
        var forward = move is PhotoGridMove.Right or PhotoGridMove.Down or PhotoGridMove.PageDown;
        var canExtend = forward ? CanLoadMoreAssets : catalogPageOffset > 0;
        if ((result.Target is null || result.ReachedEdge) && canExtend)
        {
            // The next photo is past the loaded window: load the next page, as scrolling there would.
            isGridMoveRunning = true;
            try
            {
                await ExtendCatalogWindowAsync(forward).ConfigureAwait(true);
            }
            finally
            {
                isGridMoveRunning = false;
            }

            FlushPhotoGridRows();
            current = FindLoadedTile(current.AssetId) ?? current;
            result = PhotoGridNavigator.Move(PhotoGridRows, current.AssetId, move, preferredGridColumn, rowsPerPage);
        }

        if (result.Target is null)
        {
            return false;
        }

        preferredGridColumn = move is PhotoGridMove.Left or PhotoGridMove.Right ? null : result.PreferredColumn;
        ApplyKeyboardFocus(result.Target, current, extendSelection, keepSelection, anchorBefore: forward);
        return true;
    }

    /// <summary>Home / End: the first or last photo of the whole list, loading the window there when needed.</summary>
    public async Task<bool> MoveGridFocusToEdgeAsync(bool last, bool extendSelection = false, bool keepSelection = false)
    {
        if (!IsCatalogViewVisible || isGridMoveRunning || PhotoTimelineTotalCount <= 0)
        {
            return false;
        }

        var previous = FocusedAsset ?? SelectedAsset;
        var previousId = previous?.AssetId;
        var index = last ? PhotoTimelineTotalCount - 1 : 0;
        if (index < catalogPageOffset || index >= catalogPageOffset + CatalogLoadedCount)
        {
            isGridMoveRunning = true;
            try
            {
                await NavigatePhotoTimelineAsync(index).ConfigureAwait(true);
            }
            finally
            {
                isGridMoveRunning = false;
            }
        }

        var target = last ? EnumerateVisibleAssets().LastOrDefault() : EnumerateVisibleAssets().FirstOrDefault();
        if (target is null)
        {
            return false;
        }

        preferredGridColumn = null;
        ApplyKeyboardFocus(target, previousId is null ? null : FindLoadedTile(previousId), extendSelection, keepSelection, anchorBefore: last);
        return true;
    }

    /// <summary>Ctrl+Space: adds the focused photo to the selection or takes it out.</summary>
    public bool ToggleFocusedSelection()
    {
        if (!IsCatalogViewVisible || FocusedAsset is not { } focused)
        {
            return false;
        }

        ToggleAssetSelection(focused);
        assetSelectionAnchor = focused;
        SetGridFocus(focused, ringVisible: true);
        return true;
    }

    /// <summary>
    /// F: makes the focused photo (or the current one) a favorite, or no longer one. When that photo is part of the
    /// selection, or no photo is focused, the whole selection changes, as Favorite on the selection bar does.
    /// </summary>
    public async Task<bool> ToggleFocusedFavoriteAsync()
    {
        if (!IsCatalogViewVisible)
        {
            return false;
        }

        var focused = FocusedAsset ?? (SelectedAsset is { } selected ? FindLoadedTile(selected.AssetId) ?? selected : null);
        if (focused is not null && !multiSelectedAssetIds.Contains(focused.AssetId))
        {
            await ToggleAssetFavoriteAsync(focused).ConfigureAwait(true);
            return true;
        }

        if (multiSelectedAssetIds.Count == 0)
        {
            return false;
        }

        await ToggleSelectedFavoriteAsync().ConfigureAwait(true);
        return true;
    }

    /// <summary>Enter: opens the focused photo (or the selected one) in the viewer.</summary>
    public async Task<bool> OpenFocusedAssetAsync()
    {
        if (!IsCatalogViewVisible)
        {
            return false;
        }

        var tile = FocusedAsset ?? (SelectedAsset is { } selected ? FindLoadedTile(selected.AssetId) ?? selected : null);
        if (tile is null)
        {
            return false;
        }

        await OpenViewerAsync(tile).ConfigureAwait(true);
        return true;
    }

    /// <summary>Ctrl+A: selects every photo of the grid, loaded or not (as Select all in the menu, T91).</summary>
    public bool SelectAllInGrid()
    {
        if (!IsCatalogViewVisible || CatalogLoadedCount == 0)
        {
            return false;
        }

        ObserveBackgroundFault(SelectAllAsync());
        return true;
    }

    /// <summary>
    /// After the viewer closes: the grid's focus goes to the photo the viewer was on (it may have moved there with its own
    /// arrows), loading the window there when that photo is outside it.
    /// </summary>
    public async Task FocusAssetAfterViewerAsync(string? assetId, long catalogIndex)
    {
        if (assetId is null || !IsCatalogViewVisible || isGridMoveRunning)
        {
            return;
        }

        if (FindLoadedTile(assetId) is null && catalogIndex >= 0 && catalogIndex < PhotoTimelineTotalCount)
        {
            isGridMoveRunning = true;
            try
            {
                await NavigatePhotoTimelineAsync(catalogIndex).ConfigureAwait(true);
            }
            finally
            {
                isGridMoveRunning = false;
            }
        }

        if (FindLoadedTile(assetId) is not { } tile)
        {
            return;
        }

        preferredGridColumn = null;
        if (SelectedAsset is null || !string.Equals(SelectedAsset.AssetId, assetId, StringComparison.Ordinal) || SelectedAssetCount > 0)
        {
            ApplyKeyboardFocus(tile, previous: null, extendSelection: false, keepSelection: false, anchorBefore: true);
        }
        else
        {
            SetGridFocus(tile, ringVisible: true);
            GridFocusMoved?.Invoke(this, tile);
        }
    }

    /// <summary>A click moves the focus too, without the ring (the ring shows while the keyboard is in use).</summary>
    private void FocusFromPointer(LibraryAssetTileViewModel asset)
    {
        preferredGridColumn = null;
        SetGridFocus(asset, ringVisible: false);
    }

    private void ResetGridFocus()
    {
        if (focusedAssetId is not null && FindLoadedTile(focusedAssetId) is { } tile)
        {
            tile.IsFocusRingVisible = false;
        }

        focusedAssetId = null;
        isFocusRingVisible = false;
        preferredGridColumn = null;
    }

    private void ApplyKeyboardFocus(
        LibraryAssetTileViewModel target,
        LibraryAssetTileViewModel? previous,
        bool extendSelection,
        bool keepSelection,
        bool anchorBefore)
    {
        if (extendSelection)
        {
            assetSelectionAnchor = ResolveAnchor(previous ?? target);
            ExtendSelectionTo(target, additive: keepSelection, anchorBefore);
            SelectedAsset = target;
            ScheduleKeyboardDetails(target);
        }
        else if (!keepSelection)
        {
            // Like a click: only this photo is selected.
            ClearAssetSelection();
            assetSelectionAnchor = target;
            SelectedAsset = target;
            ScheduleKeyboardDetails(target);
        }

        SetGridFocus(target, ringVisible: true);
        GridFocusMoved?.Invoke(this, target);
    }

    /// <summary>The anchor of a Shift selection: the last clicked or toggled photo, else where the focus started.</summary>
    private LibraryAssetTileViewModel ResolveAnchor(LibraryAssetTileViewModel fallback)
        => assetSelectionAnchor is { } anchor ? FindLoadedTile(anchor.AssetId) ?? anchor : fallback;

    /// <param name="anchorBefore">The move went forward (Down, Right, Page Down, End): the anchor lies before the target.</param>
    private void ExtendSelectionTo(LibraryAssetTileViewModel target, bool additive, bool anchorBefore)
    {
        var anchor = assetSelectionAnchor!;
        if (FindLoadedTile(anchor.AssetId) is not null)
        {
            SelectAssetRange(anchor, target, additive);
            return;
        }

        // The anchor's page is no longer loaded (Shift+Home/End far away): the selection made so far stays, and the loaded
        // photos from the window's edge on the anchor's side up to the target are added.
        var loaded = EnumerateVisibleAssets().ToList();
        var targetIndex = loaded.FindIndex(tile => ReferenceEquals(tile, target));
        if (targetIndex < 0)
        {
            return;
        }

        var (first, end) = anchorBefore ? (0, targetIndex) : (targetIndex, loaded.Count - 1);
        for (var index = first; index <= end; index++)
        {
            multiSelectedAssetIds.Add(loaded[index].AssetId);
            loaded[index].IsMultiSelected = true;
        }

        UpdateSelectionCount();
    }

    private void SetGridFocus(LibraryAssetTileViewModel tile, bool ringVisible)
    {
        if (focusedAssetId is not null
            && !string.Equals(focusedAssetId, tile.AssetId, StringComparison.Ordinal)
            && FindLoadedTile(focusedAssetId) is { } old)
        {
            old.IsFocusRingVisible = false;
        }

        focusedAssetId = tile.AssetId;
        isFocusRingVisible = ringVisible;
        tile.IsFocusRingVisible = ringVisible;
    }

    /// <summary>New tiles of a loaded page show the focus ring and selection that belong to their photo.</summary>
    private void ApplyKeyboardFocusState(LibraryAssetTileViewModel tile)
    {
        if (isFocusRingVisible && focusedAssetId is not null && string.Equals(tile.AssetId, focusedAssetId, StringComparison.Ordinal))
        {
            tile.IsFocusRingVisible = true;
        }
    }

    private void ScheduleKeyboardDetails(LibraryAssetTileViewModel tile)
    {
        var version = ++keyboardDetailsVersion;
        ObserveBackgroundFault(LoadAfterPauseAsync());

        async Task LoadAfterPauseAsync()
        {
            await Task.Delay(KeyboardDetailsDelay).ConfigureAwait(true);
            if (version == keyboardDetailsVersion && string.Equals(SelectedAsset?.AssetId, tile.AssetId, StringComparison.Ordinal))
            {
                await LoadAssetDetailsCoreAsync(tile.AssetId, CancellationToken.None, waitForPreview: false).ConfigureAwait(true);
            }
        }
    }

    private LibraryAssetTileViewModel? FindLoadedTile(string assetId)
    {
        foreach (var group in TimelineGroups)
        {
            foreach (var tile in group.Items)
            {
                if (string.Equals(tile.AssetId, assetId, StringComparison.Ordinal))
                {
                    return tile;
                }
            }
        }

        return null;
    }
}
