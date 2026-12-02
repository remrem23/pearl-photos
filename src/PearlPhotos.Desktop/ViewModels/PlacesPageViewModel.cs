using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.Places;

namespace PearlPhotos.Desktop;

/// <summary>What the Places page asks of the rest of Pearl (the shell): the grid, the viewer, the remembered view.</summary>
public interface IPlacesHost
{
    /// <summary>"Open all N", "Show these photos": Pearl's usual grid with exactly these photos.</summary>
    void OpenPlacePhotos(string title, IReadOnlyList<string> assetIds);

    /// <summary>A photo of the panel: the usual viewer, walking the place's photos.</summary>
    Task OpenPlacePhotoAsync(LibraryAssetTileViewModel tile, IReadOnlyList<string> assetIds);

    /// <summary>Places opens as it was left (D56): the flat map the first time, then the last choice.</summary>
    bool PlacesGlobe { get; }

    void SavePlacesGlobe(bool globe);

    /// <summary>T203: the detailed country maps of the open library (null without one); the map draws those downloaded.</summary>
    Places.CountryMaps.CountryMapDownloads? CountryMaps { get; }

    /// <summary>"Detailed maps" (D56): the window where countries are downloaded and deleted (T203).</summary>
    void OpenDetailedMaps();
}

/// <summary>A year under the map (D56): its photos as a bar, chosen or not.</summary>
public sealed class PlacesYearViewModel(int year, int count, double barHeight, bool showLabel) : ObservableObject
{
    private bool isInRange = true;

    public int Year { get; } = year;

    public int Count { get; } = count;

    public double BarHeight { get; } = barHeight;

    public string Label => showLabel ? Year.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

    public string Tip => PearlText.Format(Strings.Places_YearTip, Year, PearlText.Plural(Strings.Places_PhotoCount, Count));

    /// <summary>Inside the chosen years (all of them while none is chosen).</summary>
    public bool IsInRange
    {
        get => isInRange;
        set => SetProperty(ref isInRange, value);
    }
}

/// <summary>A month of the panel of a place: "August 2024 · 9" and its newest photos.</summary>
public sealed record PlacesMonthViewModel(string Title, int Count, IReadOnlyList<LibraryAssetTileViewModel> Tiles)
{
    public string CountText => PearlFormat.Number(Count);
}

/// <summary>Where the map should fly: a point (from the viewer) or a rectangle (the panel's "Zoom in").</summary>
public sealed record PlacesFocus(double Longitude, double Latitude, double Zoom, PhotoPlaceBounds? Bounds = null, string? AssetId = null);

/// <summary>
/// T201 (D56, mock T193): the Places page. The photos and videos with a place (T200) on the map, the numbers above it,
/// the years under it (choosing them narrows the map and the numbers), a place's photos in a panel beside it ("Open all
/// N" opens Pearl's grid), the photos without a place with why, and the honest empty page. The map itself is
/// <see cref="Views.PlacesMapView"/>: it reads its points here (<see cref="IPlacesPointSource"/>) and hears of changes.
/// New and removed photos reach the map by the version of the places' data (T200), without reloading the page.
/// </summary>
public sealed class PlacesPageViewModel : ObservableObject, IPlacesPointSource
{
    /// <summary>The panel shows the newest photos of a place; the rest are in "Open all".</summary>
    public const int PanelTileLimit = 48;

    /// <summary>How often the open page asks whether the places changed (one number, a few ms).</summary>
    public static TimeSpan WatchInterval { get; set; } = TimeSpan.FromSeconds(3);

    private readonly DesktopLibraryCoordinator coordinator;
    private readonly Func<LibraryPaths?> paths;
    private readonly IPlacesHost host;
    private readonly DispatcherTimer watch;
    private IReadOnlyList<PhotoPlacePoint> allPoints = [];
    private IReadOnlyList<PhotoPlacePoint> shownPoints = [];
    private Dictionary<string, PhotoPlacePoint> shownById = new(StringComparer.Ordinal);
    private int withoutPlace;
    private long version = -1;
    private bool isLoaded;
    private bool isGlobe;
    private int? yearFrom;
    private int? yearTo;
    private int? yearAnchor;
    private bool isWithoutShown;
    private bool isPanelOpen;
    private string panelTitle = "";
    private string panelSubtitle = "";
    private string panelMoreText = "";
    private IReadOnlyList<string> panelIds = [];
    private PhotoPlaceBounds? panelBounds;
    private int panelVersion;
    private bool isChecking;

    public PlacesPageViewModel(DesktopLibraryCoordinator coordinator, Func<LibraryPaths?> paths, IPlacesHost host)
    {
        this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        isGlobe = host.PlacesGlobe;
        Years = [];
        PanelMonths = [];
        watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = WatchInterval };
        watch.Tick += async (_, _) => await CheckForChangesAsync().ConfigureAwait(true);

        ShowFlatCommand = new RelayCommand(() => IsGlobe = false);
        ShowGlobeCommand = new RelayCommand(() => IsGlobe = true);
        AllYearsCommand = new RelayCommand(() => SetYears(null, null), () => yearFrom is not null);
        ChooseYearCommand = new RelayCommand(parameter =>
        {
            if (parameter is PlacesYearViewModel year)
            {
                ChooseYear(year.Year, extend: (System.Windows.Input.Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            }
        });
        ShowWithoutCommand = new RelayCommand(() => IsWithoutShown = true);
        BackToMapCommand = new RelayCommand(() => IsWithoutShown = false);
        ShowWithoutPhotosCommand = new AsyncRelayCommand(ShowWithoutPhotosAsync, () => withoutPlace > 0);
        ClosePanelCommand = new RelayCommand(ClosePanel);
        OpenAllCommand = new RelayCommand(() => host.OpenPlacePhotos(Strings.Places_GridTitle, panelIds), () => panelIds.Count > 0);
        ZoomToPanelCommand = new RelayCommand(() =>
        {
            if (panelBounds is { } bounds)
            {
                FocusRequested?.Invoke(this, new PlacesFocus((bounds.West + bounds.East) / 2, (bounds.South + bounds.North) / 2, 0, bounds));
            }
        }, () => panelBounds is not null);
        OpenTileCommand = new RelayCommand(parameter => { if (parameter is LibraryAssetTileViewModel tile) { _ = host.OpenPlacePhotoAsync(tile, panelIds); } });
        OpenDetailedMapsCommand = new RelayCommand(host.OpenDetailedMaps, () => ShowDetailedMaps);
        OpenWithoutTileCommand = new RelayCommand(parameter => { if (parameter is LibraryAssetTileViewModel tile) { _ = host.OpenPlacePhotoAsync(tile, withoutIds); } });
        WithoutTiles = [];
    }

    /// <summary>The points on the map changed (the years, new photos): the map reads them again, the page stays.</summary>
    public event EventHandler? PointsChanged;

    /// <summary>Flat map or globe.</summary>
    public event EventHandler? ProjectionChanged;

    /// <summary>The map flies to a place (the viewer's "Show on the map", the panel's "Zoom in").</summary>
    public event EventHandler<PlacesFocus>? FocusRequested;

    /// <summary>T203: the country maps the map draws over the world map (those of the library open).</summary>
    public Places.CountryMaps.CountryMapDownloads? CountryMaps => host.CountryMaps;

    public ICommand ShowFlatCommand { get; }

    public ICommand ShowGlobeCommand { get; }

    public ICommand AllYearsCommand { get; }

    public ICommand ChooseYearCommand { get; }

    public ICommand ShowWithoutCommand { get; }

    public ICommand BackToMapCommand { get; }

    public ICommand ShowWithoutPhotosCommand { get; }

    public ICommand ClosePanelCommand { get; }

    public ICommand OpenAllCommand { get; }

    public ICommand ZoomToPanelCommand { get; }

    public ICommand OpenTileCommand { get; }

    public ICommand OpenDetailedMapsCommand { get; }

    public ObservableCollection<PlacesYearViewModel> Years { get; }

    public ObservableCollection<PlacesMonthViewModel> PanelMonths { get; }

    /// <summary>The page has read the library's places at least once.</summary>
    public bool IsLoaded
    {
        get => isLoaded;
        private set
        {
            if (SetProperty(ref isLoaded, value))
            {
                RaiseStates();
            }
        }
    }

    /// <summary>The map is a globe (else flat); remembered (D56).</summary>
    public bool IsGlobe
    {
        get => isGlobe;
        set
        {
            if (SetProperty(ref isGlobe, value))
            {
                OnPropertyChanged(nameof(IsFlat));
                host.SavePlacesGlobe(value);
                ProjectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool IsFlat => !IsGlobe;

    /// <summary>A focus waiting for the map to open (the viewer's "Show on the map" before the page was shown).</summary>
    public PlacesFocus? PendingFocus { get; private set; }

    /// <summary>The library's photos with a place: none at all (the explaining page, not an empty map).</summary>
    public bool IsEmpty => IsLoaded && allPoints.Count == 0;

    public bool HasNoLibrary => paths() is null;

    /// <summary>
    /// D58 (Beta 13 without detailed maps): the "Detailed maps" button of Places is hidden. The one place to bring it
    /// back: true here. T203's downloads stay as they are; without the button nothing is downloaded and no Maps folder is
    /// made (a download starts only on "Download" in its window).
    /// </summary>
    public static bool ShowDetailedMaps { get; internal set; }

    public bool IsDetailedMapsShown => ShowDetailedMaps;

    /// <summary>T204: "N photos without a place" shows the newest of them; a click opens the usual viewer.</summary>
    public ObservableCollection<LibraryAssetTileViewModel> WithoutTiles { get; }

    public bool HasWithoutTiles => WithoutTiles.Count > 0;

    public ICommand OpenWithoutTileCommand { get; }

    /// <summary>How many of the photos without a place the page shows (two rows on a wide window).</summary>
    public const int WithoutTileLimit = 24;

    /// <summary>The newest photos without a place shown (tests wait for it).</summary>
    public Task WithoutLoad { get; private set; } = Task.CompletedTask;

    private IReadOnlyList<string> withoutIds = [];
    private int withoutVersion;

    private async Task LoadWithoutTilesAsync()
    {
        var mine = ++withoutVersion;
        if (paths() is not { } library)
        {
            return;
        }

        IReadOnlyList<string> ids;
        IReadOnlyList<LibraryTimelineGroup> groups;
        try
        {
            ids = (await coordinator.GetPhotosWithoutPlaceAsync(library).ConfigureAwait(true)).Select(point => point.AssetId).ToList();
            var first = ids.Take(WithoutTileLimit).ToList();
            groups = first.Count == 0 ? [] : await coordinator.GetTimelineAsync(library, new LibraryCatalogQuery(Limit: first.Count, AssetIds: first, Grouping: LibraryTimelineGrouping.None), CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("places", "Could not read the photos without a place.", ex);
            return;
        }

        if (mine != withoutVersion || !ReferenceEquals(library, paths()))
        {
            return;
        }

        withoutIds = ids;
        var assets = groups.SelectMany(group => group.Items).ToDictionary(asset => asset.AssetId, StringComparer.Ordinal);
        WithoutTiles.Clear();
        // Newest first, as the list behind them (D56).
        foreach (var id in ids.Take(WithoutTileLimit))
        {
            if (assets.TryGetValue(id, out var asset))
            {
                WithoutTiles.Add(new LibraryAssetTileViewModel(asset, library));
            }
        }

        OnPropertyChanged(nameof(HasWithoutTiles));
    }

    /// <summary>The map shows (not the list without a place, not the empty page).</summary>
    public bool IsMapShown => !IsEmpty && !IsWithoutShown && !HasNoLibrary;

    /// <summary>"N photos without a place": what it is and why, with "Show these photos".</summary>
    public bool IsWithoutShown
    {
        get => isWithoutShown;
        set
        {
            if (SetProperty(ref isWithoutShown, value))
            {
                if (value)
                {
                    ClosePanel();
                    WithoutLoad = LoadWithoutTilesAsync();
                }

                RaiseStates();
            }
        }
    }

    public IReadOnlyList<PhotoPlacePoint> ShownPoints => shownPoints;

    public int PhotosOnMap => shownPoints.Count(point => !point.IsVideo);

    public int VideosOnMap => shownPoints.Count(point => point.IsVideo);

    public int WithoutPlace => withoutPlace;

    public bool HasWithoutPlace => withoutPlace > 0;

    /// <summary>
    /// T204: what the page is, not a number: the numbers are in the strip under it (photos and videos apart), where
    /// "6,120 photos on the map" above "5,447 photos on the map" read as a contradiction.
    /// </summary>
    public string SubtitleText => HasNoLibrary ? Strings.Places_EmptyNoLibrary : Strings.Places_Subtitle;

    public string PhotosNumber => PearlFormat.Number(PhotosOnMap);

    public string PhotosLabel => PearlText.Plural(Strings.Places_StatPhotos, PhotosOnMap);

    public string VideosNumber => PearlFormat.Number(VideosOnMap);

    public string VideosLabel => PearlText.Plural(Strings.Places_StatVideos, VideosOnMap);

    public string YearsNumber
    {
        get
        {
            var years = shownPoints.Where(point => point.Date.Year > 1).Select(point => YearOf(point)).ToList();
            if (years.Count == 0)
            {
                return "—";
            }

            var (first, last) = (years.Min(), years.Max());
            return first == last ? first.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{first}–{last}";
        }
    }

    public string YearsLabel => YearsNumber.Contains('–', StringComparison.Ordinal) ? Strings.Places_StatYears : Strings.Places_StatYear;

    public string WithoutNumber => PearlFormat.Number(withoutPlace);

    public string WithoutTitle => PearlText.Plural(Strings.Places_WithoutTitle, withoutPlace);

    public bool HasYears => Years.Count > 1;

    public bool HasYearFilter => yearFrom is not null;

    public int? YearFrom => yearFrom;

    public int? YearTo => yearTo;

    public bool IsPanelOpen
    {
        get => isPanelOpen;
        private set => SetProperty(ref isPanelOpen, value);
    }

    public string PanelTitle
    {
        get => panelTitle;
        private set => SetProperty(ref panelTitle, value);
    }

    public string PanelSubtitle
    {
        get => panelSubtitle;
        private set => SetProperty(ref panelSubtitle, value);
    }

    public string PanelMoreText
    {
        get => panelMoreText;
        private set
        {
            if (SetProperty(ref panelMoreText, value))
            {
                OnPropertyChanged(nameof(HasPanelMore));
            }
        }
    }

    public bool HasPanelMore => PanelMoreText.Length > 0;

    public string OpenAllText => PearlText.Format(Strings.Places_OpenAll, panelIds.Count);

    /// <summary>The ids of the place in the panel, newest first ("Open all", the viewer's walk).</summary>
    public IReadOnlyList<string> PanelIds => panelIds;

    /// <summary>The page opens: the places are read (again, when they changed) and watched while it is shown.</summary>
    public async Task OpenAsync()
    {
        OnPropertyChanged(nameof(HasNoLibrary));
        RaiseStates();
        await ReloadAsync(force: !IsLoaded).ConfigureAwait(true);
        watch.Interval = WatchInterval;
        watch.Start();
    }

    /// <summary>The page is left: nothing is watched.</summary>
    public void Leave() => watch.Stop();

    /// <summary>Another library (or none): everything is read anew when the page opens.</summary>
    public void Reset()
    {
        watch.Stop();
        allPoints = [];
        withoutPlace = 0;
        version = -1;
        yearFrom = yearTo = yearAnchor = null;
        Years.Clear();
        ClosePanel();
        isWithoutShown = false;
        withoutVersion++;
        withoutIds = [];
        WithoutTiles.Clear();
        IsLoaded = false;
        ApplyYears();
    }

    /// <summary>The version of the places moved (an import, Trash, a folder away): the points are read again.</summary>
    public async Task CheckForChangesAsync()
    {
        if (isChecking || paths() is not { } library || !IsLoaded)
        {
            return;
        }

        isChecking = true;
        try
        {
            var now = await coordinator.GetPhotoPlacesVersionAsync(library).ConfigureAwait(true);
            if (now != version)
            {
                await ReloadAsync(force: true).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("places", "Could not ask whether the places changed.", ex);
        }
        finally
        {
            isChecking = false;
        }
    }

    private async Task ReloadAsync(bool force)
    {
        if (paths() is not { } library)
        {
            return;
        }

        if (!force)
        {
            var now = await coordinator.GetPhotoPlacesVersionAsync(library).ConfigureAwait(true);
            if (now == version)
            {
                return;
            }
        }

        var set = await coordinator.GetPhotoPlacesAsync(library).ConfigureAwait(true);
        if (!ReferenceEquals(library, paths()))
        {
            return;
        }

        allPoints = set.Points;
        withoutPlace = set.WithoutPlace;
        version = set.Version;
        BuildYears();
        if (yearFrom is { } from && yearTo is { } to && !Years.Any(year => year.Year >= from && year.Year <= to))
        {
            yearFrom = yearTo = yearAnchor = null;
        }

        IsLoaded = true;
        ApplyYears();
        PearlLog.Info("places", $"Places: {allPoints.Count} on the map, {withoutPlace} without a place (version {version}).");
    }

    Task<IReadOnlyList<PlacesPoint>> IPlacesPointSource.GetPointsAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<PlacesPoint>>(shownPoints.Select(point => new PlacesPoint(point.AssetId, point.Longitude, point.Latitude)).ToList());

    /// <summary>A year chosen under the map: only it; Shift: the span from the year chosen before; it again: all years.</summary>
    public void ChooseYear(int year, bool extend)
    {
        if (extend && yearAnchor is { } anchor)
        {
            SetYears(Math.Min(anchor, year), Math.Max(anchor, year), keepAnchor: true);
            return;
        }

        if (yearFrom == year && yearTo == year)
        {
            SetYears(null, null);
            return;
        }

        yearAnchor = year;
        SetYears(year, year, keepAnchor: true);
    }

    public void SetYears(int? from, int? to, bool keepAnchor = false)
    {
        yearFrom = from;
        yearTo = to ?? from;
        if (!keepAnchor)
        {
            yearAnchor = from;
        }

        ApplyYears();
    }

    private void BuildYears()
    {
        var counts = allPoints.Where(point => point.Date.Year > 1).GroupBy(YearOf).ToDictionary(group => group.Key, group => group.Count());
        Years.Clear();
        if (counts.Count == 0)
        {
            OnPropertyChanged(nameof(HasYears));
            return;
        }

        var (first, last) = (counts.Keys.Min(), counts.Keys.Max());
        var most = counts.Values.Max();
        var every = last - first + 1 > 30 ? 5 : last - first + 1 > 16 ? 2 : 1;
        for (var year = first; year <= last; year++)
        {
            var count = counts.GetValueOrDefault(year);
            // The bar: its share of the busiest year, at least a thin line where there are photos.
            var height = count == 0 ? 0 : Math.Max(3, 28.0 * count / most);
            Years.Add(new PlacesYearViewModel(year, count, height, (year - first) % every == 0 || year == last));
        }

        OnPropertyChanged(nameof(HasYears));
    }

    private void ApplyYears()
    {
        shownPoints = yearFrom is { } from && yearTo is { } to
            ? allPoints.Where(point => point.Date.Year > 1 && YearOf(point) >= from && YearOf(point) <= to).ToList()
            : allPoints;
        shownById = new Dictionary<string, PhotoPlacePoint>(shownPoints.Count, StringComparer.Ordinal);
        foreach (var point in shownPoints)
        {
            shownById[point.AssetId] = point;
        }

        foreach (var year in Years)
        {
            year.IsInRange = yearFrom is null || (year.Year >= yearFrom && year.Year <= yearTo);
        }

        ClosePanel();
        OnPropertyChanged(nameof(ShownPoints));
        OnPropertyChanged(nameof(PhotosOnMap));
        OnPropertyChanged(nameof(VideosOnMap));
        OnPropertyChanged(nameof(PhotosNumber));
        OnPropertyChanged(nameof(PhotosLabel));
        OnPropertyChanged(nameof(VideosNumber));
        OnPropertyChanged(nameof(VideosLabel));
        OnPropertyChanged(nameof(YearsNumber));
        OnPropertyChanged(nameof(YearsLabel));
        OnPropertyChanged(nameof(WithoutPlace));
        OnPropertyChanged(nameof(WithoutNumber));
        OnPropertyChanged(nameof(WithoutTitle));
        OnPropertyChanged(nameof(HasWithoutPlace));
        OnPropertyChanged(nameof(SubtitleText));
        OnPropertyChanged(nameof(HasYearFilter));
        OnPropertyChanged(nameof(YearFrom));
        OnPropertyChanged(nameof(YearTo));
        RaiseStates();
        RaiseCommands();
        PointsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static int YearOf(PhotoPlacePoint point) => point.Date.ToLocalTime().Year;

    /// <summary>A circle or a point chosen on the map (D56): its photos in the panel, by month, newest first.</summary>
    public async Task ChooseAsync(IReadOnlyList<string> assetIds)
    {
        var points = assetIds.Select(id => shownById.GetValueOrDefault(id)).Where(point => point.AssetId is not null)
            .OrderByDescending(point => point.Date).ThenBy(point => point.AssetId, StringComparer.Ordinal).ToList();
        if (points.Count == 0 || paths() is not { } library)
        {
            ClosePanel();
            return;
        }

        var mine = ++panelVersion;
        panelIds = points.Select(point => point.AssetId).ToList();
        panelBounds = new PhotoPlaceBounds(points.Min(p => p.Latitude), points.Min(p => p.Longitude), points.Max(p => p.Latitude), points.Max(p => p.Longitude));
        PanelTitle = PearlText.Plural(Strings.Places_PhotoCount, points.Count);
        var dated = points.Where(point => point.Date.Year > 1).Select(point => point.Date.ToLocalTime()).ToList();
        PanelSubtitle = dated.Count == 0 ? "" : PearlText.Format(Strings.Places_PanelHere, MonthSpan(dated.Min(), dated.Max()));
        OnPropertyChanged(nameof(OpenAllText));
        IsPanelOpen = true;
        RaiseCommands();

        var first = panelIds.Take(PanelTileLimit).ToList();
        IReadOnlyList<LibraryTimelineGroup> groups;
        try
        {
            groups = await coordinator.GetTimelineAsync(library, new LibraryCatalogQuery(Limit: first.Count, AssetIds: first, Grouping: LibraryTimelineGrouping.None), CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("places", "Could not read the photos of a place.", ex);
            groups = [];
        }

        if (mine != panelVersion)
        {
            return;
        }

        var assets = groups.SelectMany(group => group.Items).ToDictionary(asset => asset.AssetId, StringComparer.Ordinal);
        var counts = points.GroupBy(point => MonthKey(point)).ToDictionary(group => group.Key, group => group.Count());
        PanelMonths.Clear();
        var shown = 0;
        foreach (var month in first.Select(id => shownById[id]).GroupBy(MonthKey))
        {
            var tiles = month.Select(point => assets.GetValueOrDefault(point.AssetId)).Where(asset => asset is not null)
                .Select(asset => new LibraryAssetTileViewModel(asset!, library)).ToList();
            if (tiles.Count == 0)
            {
                continue;
            }

            shown += tiles.Count;
            PanelMonths.Add(new PlacesMonthViewModel(MonthTitle(month.First()), counts[month.Key], tiles));
        }

        PanelMoreText = points.Count > shown ? PearlText.Format(Strings.Places_PanelMore, points.Count - shown) : "";
        RaiseCommands();
    }

    /// <summary>The buttons that depend on the years, the panel and the photos without a place.</summary>
    private void RaiseCommands()
    {
        foreach (var command in new[] { AllYearsCommand, OpenAllCommand, ZoomToPanelCommand })
        {
            (command as RelayCommand)?.RaiseCanExecuteChanged();
        }

        (ShowWithoutPhotosCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void ClosePanel()
    {
        panelVersion++;
        panelIds = [];
        panelBounds = null;
        PanelMonths.Clear();
        PanelTitle = PanelSubtitle = "";
        PanelMoreText = "";
        IsPanelOpen = false;
        RaiseCommands();
    }

    private static (int, int) MonthKey(PhotoPlacePoint point)
        => point.Date.Year > 1 ? (point.Date.ToLocalTime().Year, point.Date.ToLocalTime().Month) : (0, 0);

    private static string MonthTitle(PhotoPlacePoint point)
        => point.Date.Year > 1 ? Capitalize(PearlText.Date(point.Date.ToLocalTime().DateTime, "MMMM yyyy")) : "—";

    private static string MonthSpan(DateTimeOffset first, DateTimeOffset last)
    {
        // Inside a line: "здесь · май 2019 — август 2024" (Russian months are small there; English ones stay capital).
        string Month(DateTimeOffset date)
        {
            var text = PearlText.Date(date.DateTime, "MMMM yyyy");
            return PearlLanguage.IsRussian && text.Length > 0 ? char.ToLower(text[0], PearlFormat.Culture) + text[1..] : text;
        }

        var from = Month(first);
        var to = Month(last);
        return from == to ? from : $"{from} — {to}";
    }

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpper(text[0], PearlFormat.Culture) + text[1..];

    /// <summary>
    /// The viewer's "Show on the map": the page at this photo's place. A year choice that hides it is let go; the map
    /// flies there when it is open (or as soon as it opens).
    /// </summary>
    public void ShowOnMap(string assetId, double latitude, double longitude)
    {
        IsWithoutShown = false;
        var point = allPoints.FirstOrDefault(candidate => string.Equals(candidate.AssetId, assetId, StringComparison.Ordinal));
        if (yearFrom is not null && (point.AssetId is null || !shownById.ContainsKey(assetId)))
        {
            SetYears(null, null);
        }

        var focus = new PlacesFocus(longitude, latitude, 15, AssetId: assetId);
        PendingFocus = focus;
        FocusRequested?.Invoke(this, focus);
    }

    /// <summary>The map took the focus (it flew there).</summary>
    public void FocusTaken() => PendingFocus = null;

    private async Task ShowWithoutPhotosAsync()
    {
        if (paths() is not { } library)
        {
            return;
        }

        var list = await coordinator.GetPhotosWithoutPlaceAsync(library).ConfigureAwait(true);
        if (list.Count > 0)
        {
            host.OpenPlacePhotos(Strings.Places_WithoutGridTitle, list.Select(point => point.AssetId).ToList());
        }
    }

    /// <summary>The words the map page shows itself: the circles' thousands and the line about photos without a place.</summary>
    public string ChipText => withoutPlace > 0 ? WithoutTitle : "";

    private void RaiseStates()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsMapShown));
        OnPropertyChanged(nameof(HasNoLibrary));
        OnPropertyChanged(nameof(ChipText));
    }

    /// <summary>A place in words: "50.0874° N, 14.4213° E" ("50,0874° с. ш., 14,4213° в. д.").</summary>
    public static string Coordinates(double latitude, double longitude)
        => PearlText.Format(Strings.Places_Coordinates, Math.Abs(latitude), latitude >= 0 ? Strings.Places_North : Strings.Places_South,
            Math.Abs(longitude), longitude >= 0 ? Strings.Places_East : Strings.Places_West);
}
