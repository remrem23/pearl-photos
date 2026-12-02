using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T199 (D54) and T201 (D56): "Places", the map of where photos were taken: a page of the menu
/// (<see cref="PlacesPageViewModel"/>, <see cref="Views.PlacesMapView"/>). Its "Open all N" and "Show these photos" open
/// Pearl's usual grid with exactly those photos (<see cref="PlacesPhotosNavigation"/>, "Back to the map" returns); the
/// viewer's "Show on the map" opens the page at the photo's place.
/// </summary>
public sealed partial class LibraryShellViewModel : IPlacesHost
{
    public const string PlacesPage = "Places";

    /// <summary>The grid of a place's photos (or of those without a place), opened from Places.</summary>
    public const string PlacesPhotosNavigation = "PlacesPhotos";

    private PlacesPageViewModel? places;
    private IReadOnlyList<string>? placesPhotoIds;
    private string placesPhotosTitle = "";
    private ICommand? backToPlacesCommand;

    public bool IsPlacesPage => CurrentPage == PlacesPage;

    /// <summary>T206: the grid of chosen photos is also People's ("Open all N", "Together with…"): where "Back" goes.</summary>
    private bool chosenPhotosFromPeople;

    /// <summary>The menu's "Places" is lit on the map and on the grid opened from it.</summary>
    public bool IsPlacesNavigation => ActiveNavigation == PlacesPage || (ActiveNavigation == PlacesPhotosNavigation && !chosenPhotosFromPeople);

    /// <summary>T206: "Back to the map", or "Back to People" when the photos came from People.</summary>
    public string ChosenPhotosBackText => chosenPhotosFromPeople ? Strings.People_BackToPeople : Strings.Places_BackToMap;

    /// <summary>The library page shows the photos chosen on Places.</summary>
    public bool IsPlacesPhotosActive => IsLibraryPage && ActiveNavigation == PlacesPhotosNavigation && placesPhotoIds is not null;

    public PlacesPageViewModel Places => places ??= new PlacesPageViewModel(coordinator, () => currentPaths, this);

    /// <summary>The Places page's own load (tests wait for it).</summary>
    public Task PlacesPageLoad { get; private set; } = Task.CompletedTask;

    public ICommand BackToPlacesCommand => backToPlacesCommand ??= new RelayCommand(() => NavigateToPage(chosenPhotosFromPeople ? PeoplePage : PlacesPage));

    /// <summary>Settings → About → Licenses and map data: the local list of open-source parts and the map's data.</summary>
    public static string LicensesPath => Path.Combine(AppContext.BaseDirectory, "Docs", "THIRD_PARTY_NOTICES.md");

    private ICommand? openLicensesCommand;

    public ICommand OpenLicensesCommand => openLicensesCommand ??= new RelayCommand(_ => OpenLicenses());

    private void OpenLicenses()
    {
        try
        {
            folderActionService.OpenDocument(LicensesPath);
            SettingsNotice = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SettingsNotice = PearlText.Format(Strings.Settings_CouldNotOpenLicenses, ex.Message);
        }
    }

    /// <summary>The page shows: its places read (again when they changed) and watched; another page: not watched.</summary>
    private void OnPlacesPageShown() => PlacesPageLoad = RunQuietlyAsync(OpenPlacesPageAsync, Strings.Shell_FailPlaces);

    /// <summary>The "new" tag beside Places in the menu until it is first opened (as Similar photos, T160).</summary>
    public bool IsPlacesNew => !appSettings.PlacesOpened;

    private async Task OpenPlacesPageAsync()
    {
        if (!appSettings.PlacesOpened)
        {
            await SaveUpdateSettingsAsync(settings => settings with { PlacesOpened = true }).ConfigureAwait(true);
            OnPropertyChanged(nameof(IsPlacesNew));
        }

        await Places.OpenAsync().ConfigureAwait(true);
    }

    private void OnPlacesPageLeft()
    {
        if (CurrentPage != PlacesPage)
        {
            places?.Leave();
        }
    }

    /// <summary>Another library: Places reads everything anew.</summary>
    private void ResetPlaces()
    {
        places?.Reset();
        placesPhotoIds = null;
    }

    /// <summary>The grid query of the photos chosen on Places: exactly them, newest first, by day.</summary>
    private LibraryCatalogQuery BuildPlacesPhotosQuery(int offset)
        => new(Limit: CatalogPageSize, Offset: offset, AssetIds: placesPhotoIds, SortMode: LibraryCatalogSortMode.NewestFirst);

    private string PlacesPhotosTitle => placesPhotosTitle;

    void IPlacesHost.OpenPlacePhotos(string title, IReadOnlyList<string> assetIds)
    {
        if (assetIds.Count == 0)
        {
            return;
        }

        OpenChosenPhotos(title, assetIds, fromPeople: false);
    }

    /// <summary>Pearl's usual grid with exactly these photos (Places' and People's "Open all N").</summary>
    private void OpenChosenPhotos(string title, IReadOnlyList<string> assetIds, bool fromPeople)
    {
        placesPhotoIds = assetIds;
        placesPhotosTitle = title;
        chosenPhotosFromPeople = fromPeople;
        OnPropertyChanged(nameof(ChosenPhotosBackText));
        NavigateToPage(PlacesPhotosNavigation);
        OnPropertyChanged(nameof(IsPlacesNavigation));
        OnPropertyChanged(nameof(IsPeopleNavigation));
    }

    async Task IPlacesHost.OpenPlacePhotoAsync(LibraryAssetTileViewModel tile, IReadOnlyList<string> assetIds)
    {
        var paths = RequirePaths();
        var viewer = CreateViewer(paths, new LibraryCatalogQuery(Limit: CatalogPageSize, AssetIds: assetIds));
        await viewer.LoadAsync(tile.AssetId).ConfigureAwait(true);
        viewerWindowService.ShowViewer(viewer);
    }

    bool IPlacesHost.PlacesGlobe => appSettings.PlacesGlobe;

    void IPlacesHost.OpenDetailedMaps() => OpenCountryMapsCommand.Execute(null);

    void IPlacesHost.SavePlacesGlobe(bool globe)
    {
        if (appSettings.PlacesGlobe == globe)
        {
            return;
        }

        appSettings = appSettings with { PlacesGlobe = globe };
        ObserveBackgroundFault(SavePlacesGlobeAsync(globe));
    }

    private async Task SavePlacesGlobeAsync(bool globe)
    {
        // On top of what the file holds now (another setting may have been saved meanwhile).
        var stored = await appSettingsService.LoadAsync().ConfigureAwait(true);
        await appSettingsService.SaveAsync(stored with { PlacesGlobe = globe }).ConfigureAwait(true);
    }

    /// <summary>The viewer's "Show on the map" (T201): Places at this photo's place; the viewer closes.</summary>
    internal void ShowPhotoOnMap(string assetId, double latitude, double longitude)
    {
        if (!HasLibrary)
        {
            return;
        }

        Places.ShowOnMap(assetId, latitude, longitude);
        if (CurrentPage != PlacesPage)
        {
            NavigateToPage(PlacesPage);
        }

        MainWindowActivationRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The main window comes to the front (from the viewer's "Show on the map").</summary>
    public event EventHandler? MainWindowActivationRequested;
}
