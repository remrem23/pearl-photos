using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.Places;
using PearlPhotos.Desktop.Views;

namespace PearlPhotos.Tests;

/// <summary>
/// T199 (D54): "Places", the map inside Pearl's window (hidden for now). Pearl gives the page every file itself, in
/// pieces for the map file, and refuses any other address; without WebView2 the page says so; leaving the page closes
/// WebView2 and its processes.
/// </summary>
public sealed class PlacesMapT199Tests
{
    private static string WebRoot => Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "Places", "Web");

    [Fact]
    public void The_page_and_the_map_file_are_given_whole_or_in_pieces_and_nothing_else_is_reachable()
    {
        var server = new PlacesMapServer(WebRoot);
        var map = Path.Combine(WebRoot, "world-z7.pmtiles");
        var length = new FileInfo(map).Length;

        var page = server.Answer(PlacesMapServer.Origin + "/index.html?lang=ru&theme=dark", null)!;
        Assert.Equal(200, page.Status);
        Assert.Contains("Content-Type: text/html", page.Headers, StringComparison.Ordinal);
        page.Body!.Dispose();

        // The pieces PMTiles asks for: the start, the middle, the end ("the last n bytes"), byte for byte.
        foreach (var (range, from, to) in new[] { ("bytes=0-16383", 0L, 16383L), ($"bytes={length / 2}-{length / 2 + 99_999}", length / 2, length / 2 + 99_999), ("bytes=-1000", length - 1000, length - 1) })
        {
            var piece = server.Answer(PlacesMapServer.Origin + "/world-z7.pmtiles", range)!;
            Assert.Equal(206, piece.Status);
            Assert.Contains($"Content-Range: bytes {from}-{to}/{length}", piece.Headers, StringComparison.Ordinal);
            using var body = new MemoryStream();
            piece.Body!.CopyTo(body);
            var expected = new byte[to - from + 1];
            using (var file = File.OpenRead(map))
            {
                file.Position = from;
                file.ReadExactly(expected);
            }

            Assert.Equal(expected, body.ToArray());
        }

        Assert.Equal(416, server.Answer(PlacesMapServer.Origin + "/world-z7.pmtiles", $"bytes={length}-")!.Status);
        Assert.Equal(404, server.Answer(PlacesMapServer.Origin + "/nothing.js", null)!.Status);

        // The internet and paths outside the page's folder are refused; the page's own memory is left to WebView2.
        var refusedBefore = server.Refused;
        foreach (var outside in new[] { "https://tile.openstreetmap.org/1/0/0.png", "https://build.protomaps.com/20261117.pmtiles", "http://pearl-map.example/index.html", "https://pearl-map.example.evil.com/x",
                     PlacesMapServer.Origin + "/..%5c..%5cPearlPhotos.Desktop.csproj", PlacesMapServer.Origin + "/lib/..%5c..%5c..%5cPearlPhotos.Desktop.csproj" })
        {
            Assert.Equal(403, server.Answer(outside, null)!.Status);
        }

        Assert.Equal(refusedBefore + 6, server.Refused);
        // "../" in an address is resolved by the address itself: it stays inside the page's folder.
        Assert.Equal(404, server.Answer(PlacesMapServer.Origin + "/../../../Windows/win.ini", null)!.Status);
        Assert.Null(server.Answer("data:image/png;base64,AAAA", null));
        Assert.Null(server.Answer("blob:https://pearl-map.example/1234", null));
    }

    [Theory]
    [InlineData("bytes=0-99", 1000, 0, 99)]
    [InlineData("bytes=900-", 1000, 900, 999)]
    [InlineData("bytes=950-5000", 1000, 950, 999)]
    [InlineData("bytes=-10", 1000, 990, 999)]
    [InlineData("bytes=-5000", 1000, 0, 999)]
    public void A_range_is_read_as_the_page_means_it(string range, long length, long from, long to)
        => Assert.Equal((from, to), PlacesMapServer.ParseRange(range, length));

    [Theory]
    [InlineData("bytes=1000-", 1000)]
    [InlineData("bytes=50-10", 1000)]
    [InlineData("bytes=0-1,5-9", 1000)]
    [InlineData("items=0-9", 1000)]
    [InlineData("bytes=-0", 1000)]
    [InlineData("bytes=x-9", 1000)]
    public void A_range_that_cannot_be_given_is_refused(string range, long length)
        => Assert.Null(PlacesMapServer.ParseRange(range, length));

    [Fact]
    public async Task The_points_are_GeoJSON_with_each_photos_id_and_the_trial_set_is_the_same_every_time()
    {
        var points = await new TrialPlacesPoints().GetPointsAsync(CancellationToken.None);
        Assert.Equal(100_000, points.Count);
        Assert.Equal(points.Take(50), TrialPlacesPoints.Create(100_000).Take(50));
        Assert.All(points, point => Assert.InRange(point.Latitude, -84, 84));

        var server = new PlacesMapServer(WebRoot);
        server.SetPoints([new PlacesPoint("a\"b", 2.35, 48.86), new PlacesPoint("nan", double.NaN, 0), .. points.Take(3)]);
        var answer = server.Answer(PlacesMapServer.Origin + "/" + PlacesMapServer.PointsPath, null)!;
        using var reader = new StreamReader(answer.Body!, Encoding.UTF8);
        using var json = JsonDocument.Parse(await reader.ReadToEndAsync());
        var features = json.RootElement.GetProperty("features");
        Assert.Equal(4, features.GetArrayLength());
        Assert.Equal("a\"b", features[0].GetProperty("properties").GetProperty("id").GetString());
        Assert.Equal(48.86, features[0].GetProperty("geometry").GetProperty("coordinates")[1].GetDouble());
    }

    [Fact]
    public void The_map_files_and_their_licenses_are_shipped_and_the_page_credits_OpenStreetMap_and_reads_nothing_from_outside()
    {
        var root = WalkthroughUiTests.RepositoryRoot();
        var map = Path.Combine(WebRoot, "world-z7.pmtiles");
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(map))).ToLowerInvariant();
        var mapData = File.ReadAllText(Path.Combine(root, "docs", "MAP_DATA.md"));
        Assert.Contains(hash, mapData, StringComparison.Ordinal);
        Assert.Contains(hash, File.ReadAllText(Path.Combine(root, "tools", "map", "build-world-map.ps1")), StringComparison.Ordinal);
        Assert.Contains("Open Database License", mapData, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(root, "tools", "map", "filter.py")));

        var page = File.ReadAllText(Path.Combine(WebRoot, "index.html"));
        Assert.Contains("© OpenStreetMap", page, StringComparison.Ordinal);
        Assert.Contains("attributionControl: { compact: false }", page, StringComparison.Ordinal);
        Assert.Contains("connect-src 'self'", page, StringComparison.Ordinal);
        // Every address in the page is its own (location.origin) or the credit's link.
        foreach (System.Text.RegularExpressions.Match address in System.Text.RegularExpressions.Regex.Matches(page, "https?://[^\\s'\"<>)]+"))
        {
            Assert.Equal("https://www.openstreetmap.org/copyright", address.Value);
        }

        var notices = File.ReadAllText(Path.Combine(root, "docs", "THIRD_PARTY_NOTICES.md"));
        foreach (var license in new[] { "MAPLIBRE_LICENSE.txt", "PMTILES_LICENSE.txt", "NOTO_FONT_LICENSE.txt", "WEBVIEW2_SDK_LICENSE.txt" })
        {
            Assert.True(File.Exists(Path.Combine(root, "docs", license)), license);
            Assert.Contains(license, notices, StringComparison.Ordinal);
        }

        Assert.Contains("Copyright 2022 The Noto Project Authors", File.ReadAllText(Path.Combine(root, "docs", "NOTO_FONT_LICENSE.txt")), StringComparison.Ordinal);
        Assert.Contains("MapLibre", File.ReadAllText(Path.Combine(root, "docs", "MAPLIBRE_LICENSE.txt")), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(WebRoot, "lib", "fonts", "Noto Sans Regular", "0-255.pbf")));
    }

    [Fact]
    public void The_page_is_in_the_menu_and_the_developer_measure_keeps_its_flag()
    {
        // T201: Places is a page of the menu; the T199 preview flag is gone.
        var bench = DesktopStartupOptions.Parse(["--places-benchmark", @"C:\out"]);
        Assert.Equal(@"C:\out", bench.PlacesBenchmark);
        Assert.False(bench.IsQuickView);
        var window = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        Assert.Contains("x:Name=\"PlacesNavItem\"", window, StringComparison.Ordinal);
        var options = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "Services", "DesktopStartupOptions.cs"));
        Assert.DoesNotContain("--places-preview", options, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_WebView2_the_page_says_so_and_makes_nothing()
    {
        var before = PlacesMapView.FindRuntime;
        PlacesMapView.FindRuntime = () => null;
        try
        {
            WalkthroughUiTests.RunUi(async () =>
            {
                var view = new PlacesMapView();
                var opened = new List<string>();
                view.OpenLink = opened.Add;
                var window = Host(view);
                try
                {
                    await WalkthroughUiTests.SettleAsync();
                    Assert.True(view.IsShowingNoWebView);
                    Assert.False(view.IsMapOpen);
                    await Assert.ThrowsAsync<InvalidOperationException>(() => view.MapReady);
                    var button = (System.Windows.Controls.Button)view.FindName("WebViewPageButton");
                    button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.Equal([PlacesMapView.WebView2Page], opened);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            PlacesMapView.FindRuntime = before;
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void The_map_draws_its_points_refuses_the_internet_and_leaving_the_page_closes_WebView2()
    {
        var profile = TestLibraryFactory.CreateTempLibraryPath();
        PlacesMapView.ProfileFolderOverride = profile;
        try
        {
            WalkthroughUiTests.RunUi(async () =>
            {
                var view = new PlacesMapView { PointSource = new TrialPlacesPoints(5_000) };
                var window = Host(view);
                try
                {
                    var timings = await view.MapReady.WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.Equal(5_000, timings.Points);
                    Assert.True(view.IsMapOpen);
                    Assert.Equal(0, view.Requests.Refused);
                    Assert.True(view.Requests.Served >= 5, $"served {view.Requests.Served}");

                    // The page asks the internet: its own rules (connect-src 'self') stop it, and Pearl would refuse it too.
                    await view.Core!.ExecuteScriptAsync(
                        "window.t199 = 'waiting'; fetch('https://tile.openstreetmap.org/0/0/0.png').then(r => window.t199 = 'status ' + r.status, e => window.t199 = 'failed')");
                    var answer = "";
                    for (var i = 0; i < 100 && (answer is "" or "\"waiting\""); i++)
                    {
                        await Task.Delay(50);
                        answer = await view.Core!.ExecuteScriptAsync("window.t199");
                    }

                    Assert.Equal("\"failed\"", answer);

                    var browser = (await view.Environment!.GetProcessExtendedInfosAsync()).Select(info => info.ProcessInfo.ProcessId).ToList();
                    Assert.NotEmpty(browser);

                    // The page left: no WebView2, and its processes end.
                    view.Visibility = Visibility.Collapsed;
                    Assert.False(view.IsMapOpen);
                    var clock = Stopwatch.StartNew();
                    while (browser.Any(Running) && clock.Elapsed < TimeSpan.FromSeconds(20))
                    {
                        await Task.Delay(100);
                    }

                    Assert.False(browser.Any(Running), "WebView2 processes still running after leaving the page");
                }
                finally
                {
                    window.Close();
                }
            }, TimeSpan.FromMinutes(2));
        }
        finally
        {
            PlacesMapView.ProfileFolderOverride = null;
            TestLibraryFactory.DeleteTempLibrary(profile);
        }
    }

    private static bool Running(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static Window Host(PlacesMapView view)
    {
        var window = new Window
        {
            Content = view, Width = 900, Height = 600, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        return window;
    }
}
