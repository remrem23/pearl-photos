using System.Collections.ObjectModel;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>Where the library page goes: Home (the top, with the hero) or All Photos (the start of the grid).</summary>
public sealed record LibraryScrollRequest(string Target, bool Smoothly);

/// <summary>A type chip of the gallery's filter row: "Videos 59".</summary>
public sealed class MediaFilterChipViewModel : ObservableObject
{
    private long? count;
    private bool isSelected;

    public MediaFilterChipViewModel(MediaFilterOption option, string label)
    {
        Option = option;
        Label = label;
    }

    public MediaFilterOption Option { get; }

    public string Label { get; }

    /// <summary>How many photos of this type match the other filters (shown after the label; empty while counting).</summary>
    public long? Count
    {
        get => count;
        set
        {
            if (SetProperty(ref count, value))
            {
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public string CountText => count is { } value ? PearlFormat.Number(value) : "";

    public bool IsSelected
    {
        get => isSelected;
        set => SetProperty(ref isSelected, value);
    }
}

/// <summary>
/// The gallery of the library page (T41): Home and All Photos are one page with two anchors (the hero on top, the grid of
/// the whole library under it); the gallery's toolbar sticks to the top and carries the tile sizes, the sort and the
/// Filters row; every filter applies at once.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private const string LivePhotosChipLabel = "Live";

    private bool isFilterRowOpen;
    private ICommand? toggleFilterRowCommand;
    private ICommand? selectMediaFilterCommand;
    private ICommand? clearFilterChoicesCommand;
    private int filterApplyGeneration;
    private bool isFilterApplyRunning;
    private bool isFilterApplyAgain;
    private int mediaFilterCountGeneration;

    /// <summary>A filter was applied (the grid shows its first page): the view shows the start of the filtered grid.</summary>
    public event EventHandler? CatalogFiltered;

    private bool HasPendingImportSessionNavigation => pendingImportSessionFilter is not null;

    /// <summary>Home or All Photos: the one page that has the hero on top and the whole library under it.</summary>
    public bool IsLibraryAnchorPage
        => IsLibraryPage && SelectedAlbum is null && ActiveNavigation is HomeNavigation or AllPhotosNavigation;

    /// <summary>The window's title follows the active anchor or page ("Pearl Photos — All Photos").</summary>
    public string WindowTitle
    {
        get
        {
            if (!HasLibrary || IsOnboardingVisible)
            {
                return "Pearl Photos";
            }

            var page = ActiveNavigation switch
            {
                HomeNavigation => Strings.Nav_Home,
                AllPhotosNavigation => Strings.Nav_AllPhotos,
                RecentlyAddedNavigation => Strings.Nav_RecentlyAdded,
                FavoritesNavigation => Strings.Nav_Favorites,
                AlbumsNavigation when SelectedAlbum is not null => SelectedAlbum.Name,
                AlbumsNavigation => Strings.Nav_Albums,
                _ => null
            };
            return page is null ? "Pearl Photos" : PearlText.Format(Strings.Shell_WindowTitle, page);
        }
    }

    /// <summary>
    /// The scroll moved the library page past the gallery's anchor (true: the toolbar is stuck, All Photos) or back above
    /// it (Home). Only the highlight changes: same catalog, filters and selection.
    /// </summary>
    public void SetLibraryAnchor(bool atGallery)
    {
        if (!IsLibraryAnchorPage)
        {
            return;
        }

        ActiveNavigation = atGallery ? AllPhotosNavigation : HomeNavigation;
    }

    /// <summary>The Filters row of the gallery's toolbar is open (it sticks with the toolbar).</summary>
    public bool IsFilterRowOpen
    {
        get => isFilterRowOpen;
        set
        {
            if (SetProperty(ref isFilterRowOpen, value))
            {
                // The open row shows the filters itself: the banner then only says which import the grid shows.
                RaiseCatalogFilterBanner();
            }
        }
    }

    public ICommand ToggleFilterRowCommand
        => toggleFilterRowCommand ??= new RelayCommand(_ => IsFilterRowOpen = !IsFilterRowOpen);

    /// <summary>
    /// The filters chosen in the Filters row: type, favorites (not on the Favorites page, where it is the page), date,
    /// camera, source (an import) and GPS. The badge of the Filters button shows the number.
    /// </summary>
    public int ActiveFilterCount
    {
        get
        {
            var count = 0;
            if (SelectedMediaFilter.MediaType is not null || SelectedMediaFilter.IsLivePhotoFilter)
            {
                count++;
            }

            if (FavoriteOnly && ActiveNavigation != FavoritesNavigation)
            {
                count++;
            }

            if (SelectedDateFilter != DateFilterOption.Defaults[0])
            {
                count++;
            }

            if (!string.IsNullOrWhiteSpace(CameraFilterText))
            {
                count++;
            }

            if (SelectedImportSessionFilter.ImportSessionId is not null)
            {
                count++;
            }

            if (HasGpsOnly)
            {
                count++;
            }

            if (HasPeopleFilterChosen)
            {
                count++;
            }

            return count;
        }
    }

    public bool HasActiveFilterChoices => ActiveFilterCount > 0;

    /// <summary>On Favorites the page is the favorites filter: no Favorites chip there.</summary>
    public bool IsFavoritesFilterChipVisible => ActiveNavigation != FavoritesNavigation;

    public string ActiveFilterCountText => ActiveFilterCount.ToString();

    /// <summary>"1,284 items", or with a filter "59 of 1,284 items" (of the whole library).</summary>
    public string GalleryCountText
    {
        get
        {
            var shown = PhotoTimelineTotalCount;
            if (IsAlbumSurfaceActive || !IsCatalogNarrowedForCount())
            {
                return PearlText.Plural(Strings.Count_Items, shown);
            }

            // The word follows the library's total ("1 of 1 item", "59 of 1,284 items"): {0} is the total, {1} the shown.
            return PearlText.Plural(Strings.Gallery_CountOfTotal, AssetCount, shown);
        }
    }

    /// <summary>The type chips: All, Photos, Live, Videos (and Raw when the library has raw files), with counts.</summary>
    public ObservableCollection<MediaFilterChipViewModel> MediaFilterChips { get; } =
    [
        new(MediaFilterOption.Defaults[0], Strings.Filter_All),
        new(MediaFilterOption.Defaults[1], Strings.Filter_Photos),
        new(MediaFilterOption.Defaults[4], LivePhotosChipLabel),
        new(MediaFilterOption.Defaults[2], Strings.Filter_Videos)
    ];

    public ICommand SelectMediaFilterCommand
        => selectMediaFilterCommand ??= new RelayCommand(parameter =>
        {
            var option = parameter switch
            {
                MediaFilterChipViewModel chip => chip.Option,
                MediaFilterOption value => value,
                _ => null
            };
            if (option is not null)
            {
                SelectedMediaFilter = option;
            }
        });

    /// <summary>Clear in the Filters row: every chosen filter off (the page's own filter, like Favorites, stays).</summary>
    public ICommand ClearFilterChoicesCommand
        => clearFilterChoicesCommand ??= new RelayCommand(_ => ClearFilterChoices());

    /// <summary>
    /// T186: an album opened or left starts with no filter chosen (the library's do not narrow an album, nor an album's
    /// the library); nothing is loaded here, the page loads itself.
    /// </summary>
    private void ResetFilterChoicesQuietly()
    {
        var applying = isApplyingLibraryNavigation;
        isApplyingLibraryNavigation = true;
        try
        {
            SelectedMediaFilter = MediaFilterOption.Defaults[0];
            SelectedDateFilter = DateFilterOption.Defaults[0];
            SelectedImportSessionFilter = ImportSessionFilterOption.All;
            CameraFilterText = "";
            HasGpsOnly = false;
            FavoriteOnly = false;
            IsFilterRowOpen = false;
        }
        finally
        {
            isApplyingLibraryNavigation = applying;
        }

        RaiseGalleryFilterState();
    }

    private void ClearFilterChoices()
    {
        isApplyingLibraryNavigation = true;
        try
        {
            SelectedMediaFilter = MediaFilterOption.Defaults[0];
            SelectedDateFilter = DateFilterOption.Defaults[0];
            SelectedImportSessionFilter = ImportSessionFilterOption.All;
            CameraFilterText = "";
            HasGpsOnly = false;
            foreach (var choice in PeopleFilterChoices)
            {
                choice.IsChosen = false;
            }

            if (ActiveNavigation != FavoritesNavigation)
            {
                FavoriteOnly = false;
            }
        }
        finally
        {
            isApplyingLibraryNavigation = false;
        }

        RaiseGalleryFilterState();
        ScheduleFilterApply(0);
    }

    /// <summary>A filter or a search narrows the grid ("N of M"); a page's own choice (Favorites) does not.</summary>
    private bool IsCatalogNarrowedForCount()
        => ActiveFilterCount > 0 || !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>The Camera field shows "Camera" while it is empty.</summary>
    public bool IsCameraFilterPlaceholderVisible => string.IsNullOrEmpty(CameraFilterText);

    private void RaiseGalleryFilterState()
    {
        OnPropertyChanged(nameof(ActiveFilterCount));
        OnPropertyChanged(nameof(ActiveFilterCountText));
        OnPropertyChanged(nameof(HasActiveFilterChoices));
        OnPropertyChanged(nameof(IsFavoritesFilterChipVisible));
        OnPropertyChanged(nameof(IsCameraFilterPlaceholderVisible));
        OnPropertyChanged(nameof(GalleryCountText));
        foreach (var chip in MediaFilterChips)
        {
            chip.IsSelected = chip.Option == SelectedMediaFilter;
        }
    }

    /// <summary>
    /// The grid shows the changed filters (T41: no Apply button) after <paramref name="delayMs"/> (typing). One load at a
    /// time: a change while one runs loads once more after it, with the newest filters.
    /// </summary>
    private void ScheduleFilterApply(int delayMs)
    {
        // T186: an open album too (its Filters and its order; before, a new order waited for the next load).
        if (isApplyingLibraryNavigation || !HasLibrary || !IsLibraryPage || IsOnboardingVisible)
        {
            return;
        }

        var generation = ++filterApplyGeneration;
        lastFilterApply = ApplyFiltersLaterAsync(generation, delayMs);
        ObserveBackgroundFault(lastFilterApply);
    }

    private Task lastFilterApply = Task.CompletedTask;
    private Task mediaFilterCounts = Task.CompletedTask;

    /// <summary>Tests: the filters applied on their own are in the grid (and no load for them is waiting).</summary>
    internal async Task WaitForFiltersAppliedAsync()
    {
        while (true)
        {
            var pending = lastFilterApply;
            await pending.ConfigureAwait(true);
            if (!isFilterApplyRunning && ReferenceEquals(pending, lastFilterApply))
            {
                return;
            }

            await Task.Delay(10).ConfigureAwait(true);
        }
    }

    /// <summary>Tests: the type chips' counts are in.</summary>
    internal Task WaitForMediaFilterCountsAsync() => mediaFilterCounts;

    private async Task ApplyFiltersLaterAsync(int generation, int delayMs)
    {
        if (delayMs > 0)
        {
            await Task.Delay(delayMs).ConfigureAwait(true);
            if (generation != filterApplyGeneration)
            {
                return;
            }
        }

        if (isFilterApplyRunning)
        {
            isFilterApplyAgain = true;
            return;
        }

        isFilterApplyRunning = true;
        try
        {
            do
            {
                isFilterApplyAgain = false;
                if (!HasLibrary || !IsLibraryPage)
                {
                    return;
                }

                var loaded = false;
                await RunGuardedAsync(
                    async () => loaded = await RefreshCatalogCoreAsync(onlyIfChanged: true, CancellationToken.None).ConfigureAwait(true),
                    Strings.Shell_FailApplyFilters).ConfigureAwait(true);
                if (loaded)
                {
                    CatalogFiltered?.Invoke(this, EventArgs.Empty);
                }
            }
            while (isFilterApplyAgain);
        }
        finally
        {
            isFilterApplyRunning = false;
        }
    }

    /// <summary>
    /// The type chips' counts for the other filters as they are (one date-timeline query per type, after the grid is
    /// loaded; a newer load drops an older count).
    /// </summary>
    private void RefreshMediaFilterCounts()
    {
        // T186: in an open album, the counts of the album (its query holds the album).
        if (!HasLibrary)
        {
            return;
        }

        var generation = ++mediaFilterCountGeneration;
        mediaFilterCounts = RefreshMediaFilterCountsAsync(generation);
        ObserveBackgroundFault(mediaFilterCounts);
    }

    private async Task RefreshMediaFilterCountsAsync(int generation)
    {
        var paths = RequirePaths();
        var query = BuildCurrentCatalogQuery(0);
        var options = MediaFilterChips.Select(chip => chip.Option).Append(MediaFilterOption.Defaults[3]).ToArray();
        var counts = new long[options.Length];
        for (var i = 0; i < options.Length; i++)
        {
            var option = options[i];
            var typed = query with
            {
                MediaType = option.MediaType,
                IsLivePhoto = option.IsLivePhotoFilter ? true : null
            };
            var entries = await coordinator.GetDateTimelineAsync(paths, typed, CancellationToken.None).ConfigureAwait(true);
            if (generation != mediaFilterCountGeneration)
            {
                return;
            }

            counts[i] = entries.Sum(entry => entry.ItemCount);
        }

        for (var i = 0; i < MediaFilterChips.Count; i++)
        {
            MediaFilterChips[i].Count = counts[i];
        }

        // Raw only when the library has raw files (or it is the chosen type).
        var raw = MediaFilterOption.Defaults[3];
        var rawChip = MediaFilterChips.FirstOrDefault(chip => chip.Option == raw);
        var showRaw = counts[^1] > 0 || SelectedMediaFilter == raw;
        if (showRaw && rawChip is null)
        {
            rawChip = new MediaFilterChipViewModel(raw, Strings.Filter_Raw);
            MediaFilterChips.Add(rawChip);
        }
        else if (!showRaw && rawChip is not null)
        {
            MediaFilterChips.Remove(rawChip);
            rawChip = null;
        }

        if (rawChip is not null)
        {
            rawChip.Count = counts[^1];
        }

        RaiseGalleryFilterState();
    }
}
