using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.Places;

namespace PearlPhotos.Desktop.Views;

/// <summary>Photos chosen on the map: a circle (the first 200 of <see cref="Total"/>) or one point.</summary>
public sealed class PlacesChosenEventArgs(IReadOnlyList<string> ids, int total) : EventArgs
{
    public IReadOnlyList<string> Ids { get; } = ids;

    public int Total { get; } = total;
}

/// <summary>How long the map took, from the moment the page showed (ms).</summary>
public sealed record PlacesMapTimings(double WebViewReadyMs, double PointsReadyMs, double PageLoadedMs, double MapReadyMs, int Points, int PointsBytes);

/// <summary>
/// T199 (D54, T197): the "Places" map inside Pearl's window. WebView2 shows the page Pearl gives itself
/// (<see cref="PlacesMapServer"/>): no internet, no local server on a port, and every other address refused. The WebView2
/// (and its browser processes, ~600 MB) exists only while the page is shown: it is made when the page shows and closed
/// when it is left, so the memory goes back. Without WebView2 on the computer the page says so and installs nothing.
/// </summary>
public partial class PlacesMapView : UserControl
{
    /// <summary>Microsoft's page of WebView2 Runtime (opened in the person's browser only when they click the button).</summary>
    public const string WebView2Page = "https://developer.microsoft.com/microsoft-edge/webview2/";

    /// <summary>The only link the map may open (its © OpenStreetMap credit), in the person's browser.</summary>
    public const string OsmCopyright = "https://www.openstreetmap.org/copyright";

    private WebView2? view;
    private PlacesMapServer? server;
    private Places.CountryMaps.CountryMapDownloads? countryMaps;
    private CoreWebView2Environment? environment;
    private int generation;
    private Stopwatch? openWatch;
    private TaskCompletionSource<PlacesMapTimings> mapReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<JsonElement>? pendingBench;
    private TaskCompletionSource? pendingView;
    private double webViewReadyMs, pointsReadyMs, pageLoadedMs;
    private int pointCount;

    private PlacesPageViewModel? page;

    public PlacesMapView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachPage(DataContext as PlacesPageViewModel);
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                _ = OpenAsync();
            }
            else
            {
                Close();
            }
        };
    }

    /// <summary>The installed WebView2 Runtime's version, or null when there is none (tests replace it).</summary>
    public static Func<string?> FindRuntime { get; set; } = FindInstalledRuntime;

    /// <summary>Where the points come from: the Places page (T201); trial points for the developer measure.</summary>
    public IPlacesPointSource PointSource { get; set; } = new TrialPlacesPoints();

    /// <summary>
    /// T201: the page's model (the DataContext): its points are the map's, and the map hears when they change (the years, new
    /// photos), the projection, a place to fly to and the line about photos without a place.
    /// </summary>
    private void AttachPage(PlacesPageViewModel? next)
    {
        if (page is { } old)
        {
            old.PointsChanged -= OnPagePointsChanged;
            old.ProjectionChanged -= OnPageProjectionChanged;
            old.FocusRequested -= OnPageFocusRequested;
            old.PropertyChanged -= OnPagePropertyChanged;
        }

        page = next;
        if (next is null)
        {
            return;
        }

        PointSource = next;
        next.PointsChanged += OnPagePointsChanged;
        next.ProjectionChanged += OnPageProjectionChanged;
        next.FocusRequested += OnPageFocusRequested;
        next.PropertyChanged += OnPagePropertyChanged;
    }

    private void OnPagePointsChanged(object? sender, EventArgs e) => _ = RefreshPointsAsync();

    private void OnPageProjectionChanged(object? sender, EventArgs e)
        => Core?.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "projection", value = page?.IsGlobe == true ? "globe" : "mercator" }));

    private void OnPageFocusRequested(object? sender, PlacesFocus focus)
    {
        if (Core is null || !mapReady.Task.IsCompletedSuccessfully)
        {
            // The map is still opening: it flies there once it has drawn (PendingFocus).
            return;
        }

        PostFocus(focus);
    }

    private void PostFocus(PlacesFocus focus)
    {
        object? bounds = focus.Bounds is { } b ? new { south = b.South, west = b.West, north = b.North, east = b.East } : null;
        Core?.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "focus", lon = focus.Longitude, lat = focus.Latitude, zoom = focus.Zoom, bounds, ring = focus.AssetId is not null }));
        if (focus.AssetId is not null)
        {
            page?.FocusTaken();
        }
    }

    private void OnPagePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlacesPageViewModel.ChipText))
        {
            Core?.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "chip", text = page?.ChipText ?? "", button = Strings.Places_ChipShow }));
        }
    }

    /// <summary>D57: "About the map" says how the map is drawn (also on hover), on a click too.</summary>
    private void AboutMap_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement button)
        {
            button.ToolTip = new ToolTip { Content = Strings.Places_AboutMapText, PlacementTarget = button, MaxWidth = 420, StaysOpen = false, IsOpen = true };
        }
    }

    /// <summary>Opens a link in the person's browser (Microsoft's WebView2 page, the OpenStreetMap credit).</summary>
    public Action<string> OpenLink { get; set; } = uri => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();

    /// <summary>Photos chosen on the map (T200 shows them).</summary>
    public event EventHandler<PlacesChosenEventArgs>? PointsChosen;

    /// <summary>The map is open (a WebView2 exists).</summary>
    public bool IsMapOpen => view is not null;

    /// <summary>WebView2 is missing: the page says so.</summary>
    public bool IsShowingNoWebView => NoWebViewPanel.Visibility == Visibility.Visible;

    /// <summary>The map has drawn its first full picture with the points (developer measures, tests).</summary>
    public Task<PlacesMapTimings> MapReady => mapReady.Task;

    /// <summary>The page's own requests answered by Pearl and refused (anything not the page's own address).</summary>
    public (long Served, long Refused) Requests => server is { } s ? (s.Served, s.Refused) : (0, 0);

    internal CoreWebView2? Core => view?.CoreWebView2;

    internal CoreWebView2Environment? Environment => environment;

    internal WebView2? WebView => view;

    /// <summary>
    /// WebView2's own switches: nothing of the browser itself goes to the internet (no background updates of its parts,
    /// no pings). PEARL_PLACES_BROWSER_ARGS (developer measures only) is added after them.
    /// </summary>
    internal static string BrowserArguments
        => ("--disable-background-networking --disable-component-update --disable-domain-reliability --no-pings --no-proxy-server "
            + System.Environment.GetEnvironmentVariable("PEARL_PLACES_BROWSER_ARGS")).Trim();

    /// <summary>Tests: WebView2's profile in a folder of their own.</summary>
    internal static string? ProfileFolderOverride { get; set; }

    /// <summary>WebView2's profile: beside Pearl's settings (its own folder), never in the library.</summary>
    public static string ProfileFolder
    {
        get
        {
            if (ProfileFolderOverride is { Length: > 0 } given)
            {
                return given;
            }

            var settings = System.Environment.GetEnvironmentVariable(PearlPhotos.Storage.AppSettingsService.SettingsPathEnvironmentVariable);
            var folder = !string.IsNullOrWhiteSpace(settings) && Path.GetDirectoryName(Path.GetFullPath(settings)) is { Length: > 0 } settingsFolder
                ? settingsFolder
                : Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Pearl Photos");
            return Path.Combine(folder, "WebView2");
        }
    }

    private static string? FindInstalledRuntime()
    {
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or DllNotFoundException or BadImageFormatException or FileNotFoundException)
        {
            return null;
        }
    }

    private async Task OpenAsync()
    {
        var mine = ++generation;
        openWatch = Stopwatch.StartNew();
        mapReady = new TaskCompletionSource<PlacesMapTimings>(TaskCreationOptions.RunContinuationsAsynchronously);
        FailedText.Visibility = Visibility.Collapsed;
        NoWebViewPanel.Visibility = Visibility.Collapsed;
        OpeningText.Visibility = Visibility.Visible;
        if (FindRuntime() is not { Length: > 0 } version)
        {
            OpeningText.Visibility = Visibility.Collapsed;
            NoWebViewPanel.Visibility = Visibility.Visible;
            PearlLog.Info("places", "The map needs Microsoft Edge WebView2, which is not on this computer: the page says so (nothing is installed).");
            mapReady.TrySetException(new InvalidOperationException("WebView2 Runtime is not installed."));
            return;
        }

        try
        {
            server = new PlacesMapServer(PlacesMapServer.DefaultWebRoot);
            // T203: the detailed country maps of the open library (none without one).
            countryMaps = CountryMaps ?? page?.CountryMaps;
            if (countryMaps is { } maps)
            {
                server.CountryMaps = maps.Installed;
                maps.InstalledChanged += OnCountryMapsChanged;
            }

            var points = PointSource.GetPointsAsync(CancellationToken.None);
            var options = new CoreWebView2EnvironmentOptions
            {
                Language = PearlLanguage.IsRussian ? "ru" : "en",
                // Nothing of the browser's own goes to the internet: no background updates of its parts, no pings.
                AdditionalBrowserArguments = BrowserArguments
            };
            var env = await CoreWebView2Environment.CreateAsync(null, ProfileFolder, options).ConfigureAwait(true);
            if (mine != generation)
            {
                return;
            }

            environment = env;
            view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent };
            MapHost.Children.Add(view);
            await view.EnsureCoreWebView2Async(env).ConfigureAwait(true);
            if (mine != generation || view?.CoreWebView2 is not { } core)
            {
                return;
            }

            webViewReadyMs = openWatch.Elapsed.TotalMilliseconds;
            Configure(core);
            await points.ConfigureAwait(true);
            // The latest points (the page may have read new ones meanwhile).
            var list = await PointSource.GetPointsAsync(CancellationToken.None).ConfigureAwait(true);
            if (mine != generation || server is null)
            {
                return;
            }

            server.SetPoints(list);
            pointCount = list.Count;
            pointsReadyMs = openWatch.Elapsed.TotalMilliseconds;
            core.Navigate(PageAddress());
            PearlLog.Info("places", $"The map opens (WebView2 {version}, {list.Count} points, {server.PointsBytes / 1024} KB).");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (mine == generation)
            {
                PearlLog.Warning("places", "The map could not open.", ex);
                Close();
                OpeningText.Visibility = Visibility.Collapsed;
                FailedText.Text = PearlText.Format(Strings.Places_MapFailed, ex.Message);
                FailedText.Visibility = Visibility.Visible;
                mapReady.TrySetException(ex);
            }
        }
    }

    /// <summary>The page with Pearl's language, theme, projection and words (from Pearl's own text resources).</summary>
    private string PageAddress()
        => $"{PlacesMapServer.Origin}/index.html?lang={(PearlLanguage.IsRussian ? "ru" : "en")}&theme={(IsDark ? "dark" : "light")}"
           + $"&proj={(page?.IsGlobe == true ? "globe" : "mercator")}&k={Uri.EscapeDataString(Strings.Places_Thousands)}&m={Uri.EscapeDataString(Strings.Places_Millions)}"
           + $"&chip={Uri.EscapeDataString(page?.ChipText ?? "")}&chipShow={Uri.EscapeDataString(Strings.Places_ChipShow)}";

    private static bool IsDark => ThemeManager.Current?.IsDark == true;

    private void Configure(CoreWebView2 core)
    {
        var settings = core.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = Debugger.IsAttached;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        // SmartScreen would send the page's addresses to Microsoft.
        settings.IsReputationCheckingRequired = false;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.WebMessageReceived += OnWebMessageReceived;
        core.NavigationCompleted += OnNavigationCompleted;
        if (ThemeManager.Current is { } themes)
        {
            themes.Changed += OnThemeChanged;
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (server is not { } own || environment is not { } env)
        {
            return;
        }

        var headers = e.Request.Headers;
        var answer = own.Answer(e.Request.Uri, headers.Contains("Range") ? headers.GetHeader("Range") : null);
        if (answer is null)
        {
            return;
        }

        if (answer.Status == 403)
        {
            PearlLog.Info("places", $"The map asked for an address outside Pearl; refused: {e.Request.Uri}");
        }

        e.Response = env.CreateWebResourceResponse(answer.Body, answer.Status, answer.Reason, answer.Headers);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (PlacesMapServer.IsOwnAddress(e.Uri))
        {
            return;
        }

        e.Cancel = true;
        OpenAllowedLink(e.Uri);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        OpenAllowedLink(e.Uri);
    }

    private void OpenAllowedLink(string uri)
    {
        if (uri.StartsWith(OsmCopyright, StringComparison.OrdinalIgnoreCase))
        {
            OpenLink(OsmCopyright);
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (openWatch is { } watch && pageLoadedMs == 0)
        {
            pageLoadedMs = watch.Elapsed.TotalMilliseconds;
        }

        if (!e.IsSuccess)
        {
            PearlLog.Warning("places", $"The map page did not load ({e.WebErrorStatus}).");
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var message = document.RootElement;
            switch (message.GetProperty("kind").GetString())
            {
                case "mark" when message.GetProperty("name").GetString() == "first-idle" && openWatch is { } watch:
                    OpeningText.Visibility = Visibility.Collapsed;
                    var timings = new PlacesMapTimings(webViewReadyMs, pointsReadyMs, pageLoadedMs, watch.Elapsed.TotalMilliseconds, pointCount, server?.PointsBytes ?? 0);
                    PearlLog.Info("places", $"The map is ready in {timings.MapReadyMs:0} ms (WebView2 {timings.WebViewReadyMs:0} ms, points {timings.PointsReadyMs:0} ms).");
                    mapReady.TrySetResult(timings);
                    if (page?.PendingFocus is { } waiting)
                    {
                        PostFocus(waiting);
                    }

                    break;
                case "chosen":
                    var ids = message.GetProperty("ids").EnumerateArray().Select(id => id.ToString()).ToList();
                    PointsChosen?.Invoke(this, new PlacesChosenEventArgs(ids, message.GetProperty("total").GetInt32()));
                    if (page is { } chosenPage)
                    {
                        _ = chosenPage.ChooseAsync(ids);
                    }

                    break;
                case "without" when page is { } withoutPage:
                    withoutPage.IsWithoutShown = true;
                    break;
                case "error":
                    PearlLog.Warning("places", "The map page: " + message.GetProperty("message").GetString());
                    break;
                case "bench":
                    pendingBench?.TrySetResult(message.GetProperty("data").Clone());
                    break;
                case "view-ready":
                    pendingView?.TrySetResult();
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            PearlLog.Warning("places", "The map page sent a message Pearl could not read.", ex);
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
        => Core?.PostWebMessageAsJson(IsDark ? """{"kind":"theme","value":"dark"}""" : """{"kind":"theme","value":"light"}""");

    /// <summary>The points changed (T200): the page reads them again.</summary>
    public async Task RefreshPointsAsync(CancellationToken cancellationToken = default)
    {
        // Before the page loaded, the points wait in Pearl's handler: the page reads them when it loads.
        if (server is not { } own)
        {
            return;
        }

        var list = await PointSource.GetPointsAsync(cancellationToken).ConfigureAwait(true);
        own.SetPoints(list);
        pointCount = list.Count;
        Core?.PostWebMessageAsJson("""{"kind":"points"}""");
    }

    /// <summary>Developer measure: the page moves the map as a mouse would and counts its frames.</summary>
    internal Task<JsonElement> RunBenchmarkAsync()
    {
        pendingBench = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        Core?.PostWebMessageAsJson("""{"kind":"bench"}""");
        return pendingBench.Task;
    }

    /// <summary>Developer pictures: a view of the map (flat or globe), when it has drawn it.</summary>
    internal Task ShowViewAsync(double longitude, double latitude, double zoom, bool globe)
    {
        pendingView = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Core?.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "view", center = new[] { longitude, latitude }, zoom, projection = globe ? "globe" : "mercator" }));
        return pendingView.Task;
    }

    /// <summary>Tests: the country maps the page shows (otherwise those of the library open in Pearl).</summary>
    internal Places.CountryMaps.CountryMapDownloads? CountryMaps { get; set; }

    /// <summary>A country map was downloaded or deleted: the page reads their list again.</summary>
    private void OnCountryMapsChanged(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(() => Core?.PostWebMessageAsJson("""{"kind":"countries"}"""));

    /// <summary>The page left: the WebView2 and its browser processes close, so their memory goes back.</summary>
    private void Close()
    {
        generation++;
        if (countryMaps is { } maps)
        {
            maps.InstalledChanged -= OnCountryMapsChanged;
            countryMaps = null;
        }

        if (ThemeManager.Current is { } themes)
        {
            themes.Changed -= OnThemeChanged;
        }

        if (view is { } closing)
        {
            if (closing.CoreWebView2 is { } core)
            {
                core.WebResourceRequested -= OnWebResourceRequested;
                core.NavigationStarting -= OnNavigationStarting;
                core.NewWindowRequested -= OnNewWindowRequested;
                core.WebMessageReceived -= OnWebMessageReceived;
                core.NavigationCompleted -= OnNavigationCompleted;
            }

            MapHost.Children.Remove(closing);
            closing.Dispose();
            PearlLog.Info("places", "The map closed (the page was left).");
        }

        view = null;
        server = null;
        environment = null;
        webViewReadyMs = pointsReadyMs = pageLoadedMs = 0;
        pendingBench?.TrySetCanceled();
        pendingView?.TrySetCanceled();
        OpeningText.Visibility = Visibility.Visible;
    }

    private void WebViewPageButton_Click(object sender, RoutedEventArgs e) => OpenLink(WebView2Page);
}
