using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.Places;
using PearlPhotos.Desktop.Places.CountryMaps;

namespace PearlPhotos.Tests;

/// <summary>
/// T203 (D54, D56): detailed country maps, downloaded in parts from a pretend GitHub (a local folder): pause, going on
/// after a dropped connection or a closed Pearl (HTTP Range), SHA-256 of each part and of the whole, no internet, delete,
/// several countries; nothing is downloaded without being asked.
/// </summary>
public sealed class CountryMapsT203Tests : IDisposable
{
    private const int PartSize = 100_000;
    private readonly string root = TestLibraryFactory.CreateTempLibraryPath();
    private readonly string published;
    private readonly string library;

    public CountryMapsT203Tests()
    {
        published = Path.Combine(root, "github");
        library = Path.Combine(root, "Library");
        Directory.CreateDirectory(published);
        Directory.CreateDirectory(library);
    }

    public void Dispose() => TestLibraryFactory.DeleteTempLibrary(root);

    [Fact]
    public void The_shipped_list_has_the_three_pilot_countries_with_their_sizes_parts_and_names()
    {
        var catalog = CountryMapCatalog.Load(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "Places", "Catalog", "country-maps.json"));
        Assert.Equal(["GEO", "JPN", "PRT"], catalog.Countries.Select(country => country.Id).Order());
        var georgia = catalog.Find("geo")!;
        Assert.Equal("Грузия", georgia.NameRu);
        Assert.Equal("Georgia", georgia.NameEn);
        Assert.Equal(15, georgia.MaxZoom);
        Assert.All(catalog.Countries, country =>
        {
            Assert.Equal(country.Size, country.Parts.Sum(part => part.Size));
            Assert.All(country.Parts, part => Assert.True(part.Size < 2L * 1024 * 1024 * 1024, "a GitHub release file is under 2 GiB"));
        });
        Assert.StartsWith("https://github.com/remrem23/pearl-photos-releases/releases/download/", catalog.BaseUrl, StringComparison.Ordinal);
        Assert.Equal(new Uri(catalog.BaseUrl + "GEO.pmtiles"), catalog.PartAddress(georgia.Parts[0]));
    }

    [Fact]
    public async Task A_map_in_three_parts_is_downloaded_checked_assembled_and_given_to_the_map_page()
    {
        var (catalog, bytes) = Publish("TST", 3 * PartSize - 1234, seed: 1);
        using var github = new PretendGitHub(published);
        await using var maps = Downloads(catalog, github);
        var installed = 0;
        maps.InstalledChanged += (_, _) => Interlocked.Increment(ref installed);

        maps.Start("TST");
        await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));

        var status = maps.Status("TST");
        Assert.Equal(CountryMapState.Installed, status.State);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(maps.InstalledFile("TST")!));
        Assert.Equal(1, installed);
        Assert.Equal(["TST.pmtiles.001", "TST.pmtiles.002", "TST.pmtiles.003"], github.Requests.Select(request => request.File));
        Assert.False(File.Exists(Path.Combine(maps.Folder, "TST.pmtiles.download")));

        // The map page reads the list and the map in pieces; nothing else of the Maps folder.
        var server = new PlacesMapServer(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "Places", "Web")) { CountryMaps = maps.Installed };
        using (var list = JsonDocument.Parse(server.Answer(PlacesMapServer.Origin + "/maps/index.json", null)!.Body!))
        {
            Assert.Equal("TST", list.RootElement[0].GetProperty("id").GetString());
        }

        var piece = server.Answer(PlacesMapServer.Origin + "/maps/TST.pmtiles", "bytes=100-199")!;
        Assert.Equal(206, piece.Status);
        using var body = new MemoryStream();
        piece.Body!.CopyTo(body);
        Assert.Equal(bytes.AsSpan(100, 100).ToArray(), body.ToArray());
        Assert.Equal(404, server.Answer(PlacesMapServer.Origin + "/maps/TST.json", null)!.Status);
        Assert.Equal(404, server.Answer(PlacesMapServer.Origin + "/maps/OTHER.pmtiles", null)!.Status);

        // A new start of Pearl knows it is here (and downloads nothing).
        await using var again = Downloads(catalog, github);
        Assert.Equal(CountryMapState.Installed, again.Status("TST").State);
    }

    [Fact]
    public async Task A_dropped_connection_goes_on_from_the_same_byte_with_a_range_request()
    {
        var (catalog, bytes) = Publish("TST", 3 * PartSize, seed: 2);
        using var github = new PretendGitHub(published) { DropAfter = 150_000 };
        await using var maps = Downloads(catalog, github);

        maps.Start("TST");
        await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
        var dropped = maps.Status("TST");
        Assert.Equal(CountryMapState.Interrupted, dropped.State);
        Assert.Equal(CountryMapProblem.ConnectionLost, dropped.Problem);
        Assert.InRange(dropped.Received, PartSize, 150_000 + 16_384);

        github.DropAfter = null;
        maps.RetryNow();
        await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(CountryMapState.Installed, maps.Status("TST").State);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(maps.InstalledFile("TST")!));
        var resumed = github.Requests.Single(request => request.File == "TST.pmtiles.002" && request.From > 0);
        Assert.Equal(dropped.Received - PartSize, resumed.From);
        Assert.Equal("\"v-TST.pmtiles.002\"", resumed.IfRange);
        // Only what was missing came again.
        Assert.InRange(github.BytesSent, bytes.Length, bytes.Length + 1);
    }

    [Fact]
    public async Task A_download_cut_by_closing_Pearl_goes_on_at_the_next_start_and_a_paused_one_waits_for_Continue()
    {
        var (catalog, bytes) = Publish("TST", 3 * PartSize, seed: 3);
        var (second, otherBytes) = Publish("TWO", 2 * PartSize, seed: 4);
        var both = new CountryMapCatalog(catalog.BaseUrl, [.. catalog.Countries, .. second.Countries]);
        using var github = new PretendGitHub(published) { DelayPerChunk = TimeSpan.FromMilliseconds(15) };

        await using (var first = Downloads(both, github))
        {
            first.Start("TST");
            first.Start("TWO");
            await Until(() => first.Status("TST").Received > PartSize + 20_000);
            // Pearl closes in the middle of the second part.
        }

        await using (var next = Downloads(both, github))
        {
            Assert.Equal(CountryMapState.Queued, next.Status("TST").State);
            var have = next.Status("TST").Received;
            github.DelayPerChunk = TimeSpan.Zero;
            next.ResumeAsked();
            await next.WhenIdleAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(CountryMapState.Installed, next.Status("TST").State);
            Assert.Equal(CountryMapState.Installed, next.Status("TWO").State);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(next.InstalledFile("TST")!));
            Assert.Equal(otherBytes, await File.ReadAllBytesAsync(next.InstalledFile("TWO")!));
            Assert.Contains(github.Requests, request => request.File == "TST.pmtiles.002" && request.From == have - PartSize);
        }

        // Pause: what came stays, nothing comes, a new start does not go on by itself; Continue does.
        await using (var maps = Downloads(both, github))
        {
            await maps.DeleteAsync("TST");
            github.DelayPerChunk = TimeSpan.FromMilliseconds(15);
            maps.Start("TST");
            await Until(() => maps.Status("TST").Received > 30_000);
            maps.Pause("TST");
            await Task.Delay(300);
            Assert.Equal(CountryMapState.Paused, maps.Status("TST").State);
        }

        github.DelayPerChunk = TimeSpan.Zero;
        await using (var maps = Downloads(both, github))
        {
            var count = github.Requests.Count;
            maps.ResumeAsked();
            await Task.Delay(300);
            Assert.Equal(CountryMapState.Paused, maps.Status("TST").State);
            Assert.Equal(count, github.Requests.Count);
            maps.Continue("TST");
            await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(maps.InstalledFile("TST")!));
        }
    }

    [Fact]
    public async Task A_part_that_does_not_match_its_SHA256_is_fetched_again_once_then_the_download_stops_as_damaged()
    {
        var (catalog, bytes) = Publish("TST", 3 * PartSize, seed: 5);
        using var github = new PretendGitHub(published) { Corrupt = "TST.pmtiles.002", CorruptTimes = 1 };
        await using var maps = Downloads(catalog, github);

        // Wrong once: fetched again, and the map is right.
        maps.Start("TST");
        await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(CountryMapState.Installed, maps.Status("TST").State);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(maps.InstalledFile("TST")!));
        Assert.Equal(2, github.Requests.Count(request => request.File == "TST.pmtiles.002"));

        // Wrong every time: stopped, never installed; the first part (checked) stays.
        await maps.DeleteAsync("TST");
        github.Requests.Clear();
        github.CorruptTimes = int.MaxValue;
        maps.Start("TST");
        await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
        var failed = maps.Status("TST");
        Assert.Equal(CountryMapState.Failed, failed.State);
        Assert.Equal(CountryMapProblem.Damaged, failed.Problem);
        Assert.Null(maps.InstalledFile("TST"));
        Assert.Equal(PartSize, new FileInfo(Path.Combine(maps.Folder, "TST.pmtiles.download")).Length);
        Assert.Equal(2, github.Requests.Count(request => request.File == "TST.pmtiles.002"));

        // "Try again" after the server is right: from the checked part on.
        github.CorruptTimes = 0;
        maps.Continue("TST");
        await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(CountryMapState.Installed, maps.Status("TST").State);
        Assert.Equal(1, github.Requests.Count(request => request.File == "TST.pmtiles.001"));
    }

    [Fact]
    public async Task A_part_that_changed_on_the_server_starts_again_and_the_map_is_still_checked()
    {
        var (catalog, bytes) = Publish("TST", 2 * PartSize, seed: 6);
        using var github = new PretendGitHub(published) { DropAfter = 50_000 };
        await using var maps = Downloads(catalog, github);
        maps.Start("TST");
        await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(CountryMapState.Interrupted, maps.Status("TST").State);

        // A new ETag: If-Range does not match, the server answers with the whole part (200).
        github.DropAfter = null;
        github.ETagSuffix = "-new";
        maps.RetryNow();
        await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(CountryMapState.Installed, maps.Status("TST").State);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(maps.InstalledFile("TST")!));
        Assert.Contains(github.Requests, request => request.Status == 200 && request.From > 0);
    }

    [Fact]
    public async Task Without_the_internet_the_download_waits_honestly_and_goes_on_by_itself_when_it_is_back()
    {
        var (catalog, bytes) = Publish("TST", 2 * PartSize, seed: 7);
        using var github = new PretendGitHub(published) { Offline = true };
        await using var maps = Downloads(catalog, github, retry: TimeSpan.FromMilliseconds(200));
        var dialog = new CountryMapsViewModel(maps, action => action());

        dialog.DownloadCommand.Execute(dialog.Available.Single());
        await Until(() => maps.Status("TST").State == CountryMapState.Interrupted);
        dialog.Refresh();
        Assert.Equal(CountryMapProblem.NoInternet, maps.Status("TST").Problem);
        Assert.True(dialog.IsOffline);
        var row = Assert.Single(dialog.Downloading);
        Assert.True(row.HasProblem);
        Assert.True(row.CanContinueNow);
        Assert.Null(maps.InstalledFile("TST"));

        github.Offline = false;
        await Until(() => maps.Status("TST").State == CountryMapState.Installed, TimeSpan.FromSeconds(20));
        dialog.Refresh();
        Assert.False(dialog.IsOffline);
        Assert.Equal("TST", Assert.Single(dialog.Installed).Id);
        Assert.Empty(dialog.Downloading);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(maps.InstalledFile("TST")!));
        dialog.Dispose();
    }

    [Fact]
    public async Task Delete_and_Cancel_take_the_map_away_and_nothing_is_downloaded_without_being_asked_or_without_space()
    {
        var (catalog, _) = Publish("TST", 2 * PartSize, seed: 8);
        using var github = new PretendGitHub(published);

        // Opening Pearl, the window and the map page asks for nothing.
        await using (var idle = Downloads(catalog, github))
        {
            idle.ResumeAsked();
            using var dialog = new CountryMapsViewModel(idle, action => action());
            Assert.Equal("TST", Assert.Single(dialog.Available).Id);
            Assert.Contains(PearlPhotos.Core.Localization.PearlFormat.Size(0), dialog.Footer, StringComparison.Ordinal);
            await Task.Delay(200);
            Assert.Empty(github.Requests);
        }

        // Not enough space: refused before any byte.
        await using (var full = Downloads(catalog, github, freeSpace: 1000))
        {
            var refused = full.Start("TST");
            Assert.Equal(CountryMapState.Failed, refused.State);
            Assert.Equal(CountryMapProblem.NotEnoughSpace, refused.Problem);
            Assert.Empty(github.Requests);
            await full.CancelAsync("TST");
        }

        await using var maps = Downloads(catalog, github);
        var changes = 0;
        maps.InstalledChanged += (_, _) => Interlocked.Increment(ref changes);
        maps.Start("TST");
        await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
        var file = maps.InstalledFile("TST")!;
        Assert.True(File.Exists(file));
        Assert.True(maps.UsedBytes() >= 2 * PartSize);

        await maps.DeleteAsync("TST");
        Assert.False(File.Exists(file));
        Assert.Equal(CountryMapState.NotDownloaded, maps.Status("TST").State);
        Assert.Empty(maps.Installed());
        Assert.Equal(2, changes);
        Assert.True(!Directory.EnumerateFiles(maps.Folder).Any(), string.Join(", ", Directory.EnumerateFiles(maps.Folder).Select(Path.GetFileName)));

        // Cancel in the middle: the part on its way goes too.
        github.DelayPerChunk = TimeSpan.FromMilliseconds(20);
        maps.Start("TST");
        await Until(() => maps.Status("TST").Received > 20_000);
        await maps.CancelAsync("TST");
        Assert.Equal(CountryMapState.NotDownloaded, maps.Status("TST").State);
        Assert.Empty(Directory.EnumerateFiles(maps.Folder));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void The_map_page_draws_a_downloaded_country_over_the_world_and_lets_it_go_when_it_is_deleted()
    {
        // A "country" whose file is a copy of the world map (any map file of the same layers will do).
        var world = Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "Places", "Web", "world-z7.pmtiles");
        var bytes = File.ReadAllBytes(world);
        var catalog = new CountryMapCatalog("https://github.com/remrem23/pearl-photos-releases/releases/download/maps-test/",
            [new CountryMapEntry("TST", "Test", "Тест", [40, 41, 47, 44], 15, bytes.Length, Sha(bytes), [new CountryMapPart("TST.pmtiles", bytes.Length, Sha(bytes))])]);
        Directory.CreateDirectory(Path.Combine(library, "Maps"));
        File.WriteAllBytes(Path.Combine(library, "Maps", "TST.pmtiles"), bytes);
        using var github = new PretendGitHub(published);
        PearlPhotos.Desktop.Views.PlacesMapView.ProfileFolderOverride = Path.Combine(root, "WebView2");
        try
        {
            WalkthroughUiTests.RunUi(async () =>
            {
                await using var maps = Downloads(catalog, github);
                Assert.Equal(CountryMapState.Installed, maps.Status("TST").State);
                var view = new PearlPhotos.Desktop.Views.PlacesMapView { PointSource = new TrialPlacesPoints(1_000), CountryMaps = maps };
                var window = new System.Windows.Window { Content = view, Width = 900, Height = 600, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false };
                window.Show();
                try
                {
                    await view.MapReady.WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.Contains("c_TST", await view.Core!.ExecuteScriptAsync("JSON.stringify(Object.keys(map.getStyle().sources))"), StringComparison.Ordinal);
                    Assert.Contains("TST-road-minor", await view.Core!.ExecuteScriptAsync("JSON.stringify(map.getStyle().layers.map(l => l.id))"), StringComparison.Ordinal);

                    await maps.DeleteAsync("TST");
                    var sources = "c_TST";
                    for (var i = 0; i < 200 && sources.Contains("c_TST", StringComparison.Ordinal); i++)
                    {
                        await Task.Delay(50);
                        sources = await view.Core!.ExecuteScriptAsync("JSON.stringify(Object.keys(map.getStyle().sources))");
                    }

                    Assert.DoesNotContain("c_TST", sources, StringComparison.Ordinal);
                    Assert.Contains("base", sources, StringComparison.Ordinal);
                    Assert.Empty(github.Requests);
                }
                finally
                {
                    window.Close();
                }
            }, TimeSpan.FromMinutes(2));
        }
        finally
        {
            PearlPhotos.Desktop.Views.PlacesMapView.ProfileFolderOverride = null;
        }
    }

    /// <summary>
    /// The "Detailed maps" window with a country in each section; with PEARL_T203_SHOTS=&lt;folder&gt; its pictures (Russian
    /// light and dark, English light) are saved there.
    /// </summary>
    [Trait("Category", "Slow")]
    [Fact]
    public void The_detailed_maps_window_shows_downloaded_downloading_and_all_countries()
    {
        var (first, _) = Publish("GEO", PartSize, seed: 9);
        var (second, _) = Publish("PRT", 2 * PartSize, seed: 10);
        var (third, _) = Publish("JPN", 3 * PartSize, seed: 11);
        var names = new Dictionary<string, (string En, string Ru)> { ["GEO"] = ("Georgia", "Грузия"), ["PRT"] = ("Portugal", "Португалия"), ["JPN"] = ("Japan", "Япония") };
        var catalog = new CountryMapCatalog(first.BaseUrl, first.Countries.Concat(second.Countries).Concat(third.Countries)
            .Select(entry => entry with { NameEn = names[entry.Id].En, NameRu = names[entry.Id].Ru }).ToList());
        using var github = new PretendGitHub(published);
        var shots = Environment.GetEnvironmentVariable("PEARL_T203_SHOTS");
        WalkthroughUiTests.RunUi(async () =>
        {
            await using var maps = Downloads(catalog, github);
            maps.Start("GEO");
            await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
            github.DropAfter = github.BytesSent + PartSize + PartSize / 3;
            maps.Start("PRT");
            await maps.WhenIdleAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(CountryMapState.Interrupted, maps.Status("PRT").State);
            var themes = new ThemeManager(System.Windows.Application.Current.Resources, new BackupsPicturesT114Tests.LightSystem());
            var cases = new[]
            {
                (Language: PearlPhotos.Core.Localization.UiLanguage.Russian, Theme: AppTheme.Light),
                (Language: PearlPhotos.Core.Localization.UiLanguage.Russian, Theme: AppTheme.Dark),
                (Language: PearlPhotos.Core.Localization.UiLanguage.English, Theme: AppTheme.Light)
            };
            try
            {
                foreach (var (language, theme) in cases)
                {
                    PearlPhotos.Core.Localization.PearlLanguage.Apply(language);
                    themes.Apply(theme);
                    using var dialog = new CountryMapsViewModel(maps, action => action());
                    Assert.Equal("GEO", Assert.Single(dialog.Installed).Id);
                    Assert.Equal("PRT", Assert.Single(dialog.Downloading).Id);
                    Assert.Equal("JPN", Assert.Single(dialog.Available).Id);
                    Assert.True(Assert.Single(dialog.Downloading).HasProblem);
                    var window = new PearlPhotos.Desktop.Views.CountryMapsWindow(dialog) { Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false };
                    window.Show();
                    try
                    {
                        await WalkthroughUiTests.SettleAsync();
                        if (shots is { Length: > 0 })
                        {
                            Directory.CreateDirectory(shots);
                            BackupsPicturesT114Tests.Save(window, Path.Combine(shots, $"country-maps-{language}-{theme}.png".ToLowerInvariant()), 0, background: true);
                        }

                        dialog.SearchText = language == PearlPhotos.Core.Localization.UiLanguage.Russian ? "япо" : "jap";
                        Assert.Empty(dialog.Installed);
                        Assert.Equal("JPN", Assert.Single(dialog.Available).Id);
                        dialog.SearchText = "zzz";
                        Assert.True(dialog.HasEmptyText);
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
            finally
            {
                PearlPhotos.Core.Localization.PearlLanguage.Apply(PearlPhotos.Core.Localization.UiLanguage.English);
                themes.Apply(AppTheme.Light);
            }
        });
    }

    /// <summary>
    /// The pilot maps themselves (tools\map\build-country-map.ps1 output) from their folder, as from GitHub: set
    /// PEARL_T203_PILOT to that folder (with country-maps.json). Without it this test checks nothing.
    /// </summary>
    [Trait("Category", "Slow")]
    [Fact]
    public async Task Pilot_maps_download_from_a_folder_like_the_release()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T203_PILOT") is not { Length: > 0 } folder)
        {
            return;
        }

        var catalog = CountryMapCatalog.Load(Path.Combine(folder, "country-maps.json"));
        using var github = new PretendGitHub(folder);
        await using var maps = Downloads(catalog, github);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var country in catalog.Countries)
        {
            maps.Start(country.Id);
        }

        await maps.WhenIdleAsync(TimeSpan.FromMinutes(10));
        Assert.All(catalog.Countries, country => Assert.Equal(CountryMapState.Installed, maps.Status(country.Id).State));
        File.AppendAllText(Path.Combine(folder, "pilot-download.txt"),
            $"{DateTime.Now:u}: {string.Join(", ", catalog.Countries.Select(c => $"{c.Id} {c.Size} bytes in {c.Parts.Count} part(s)"))} downloaded and checked in {clock.Elapsed.TotalSeconds:0.0} s{Environment.NewLine}");
    }

    // Helpers ---------------------------------------------------------------------------------------------------------

    private CountryMapDownloads Downloads(CountryMapCatalog catalog, PretendGitHub github, TimeSpan? retry = null, long? freeSpace = null)
        => new(library, catalog, github.Handler)
        {
            RetryDelay = retry ?? TimeSpan.FromSeconds(30),
            StallTimeout = TimeSpan.FromSeconds(10),
            FreeSpace = freeSpace is { } free ? _ => free : _ => 10L * 1024 * 1024 * 1024
        };

    /// <summary>A map of <paramref name="size"/> random bytes published in parts of <see cref="PartSize"/>.</summary>
    private (CountryMapCatalog Catalog, byte[] Bytes) Publish(string id, int size, int seed)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        var parts = new List<CountryMapPart>();
        for (int offset = 0, index = 1; offset < size; offset += PartSize, index++)
        {
            var part = bytes.AsSpan(offset, Math.Min(PartSize, size - offset)).ToArray();
            var name = $"{id}.pmtiles.{index:000}";
            File.WriteAllBytes(Path.Combine(published, name), part);
            parts.Add(new CountryMapPart(name, part.Length, Sha(part)));
        }

        var entry = new CountryMapEntry(id, id + " land", id + " страна", [10, 40, 12, 42], 15, size, Sha(bytes), parts);
        return (new CountryMapCatalog("https://github.com/remrem23/pearl-photos-releases/releases/download/maps-test/", [entry]), bytes);
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static async Task Until(Func<bool> condition, TimeSpan? limit = null)
    {
        var until = DateTime.UtcNow + (limit ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "the condition did not come in time");
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// GitHub's release files from a folder: Range and If-Range (ETag "v-&lt;file&gt;"), 200 for the whole file. It can be
    /// offline, drop the connection after some bytes, send a part with a wrong byte, be slow, or change its ETags.
    /// </summary>
    internal sealed class PretendGitHub(string folder) : IDisposable
    {
        public sealed record Request(string File, long From, string? IfRange, int Status);

        public List<Request> Requests { get; } = [];

        public long BytesSent => Interlocked.Read(ref sent);

        public bool Offline { get; set; }

        /// <summary>The connection drops after this many bytes in all (once).</summary>
        public long? DropAfter { get; set; }

        public string? Corrupt { get; set; }

        public int CorruptTimes { get; set; }

        public TimeSpan DelayPerChunk { get; set; }

        public string ETagSuffix { get; set; } = "";

        private long sent;
        private int corrupted;

        public string Folder { get; } = folder;

        public HttpMessageHandler Handler => new Answer(this);

        public void Dispose()
        {
        }

        private sealed class Answer(PretendGitHub github) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (github.Offline)
                {
                    throw new HttpRequestException("No such host is known (pretend offline).");
                }

                var name = Uri.UnescapeDataString(request.RequestUri!.Segments[^1]);
                var path = Path.Combine(github.Folder, name);
                if (!File.Exists(path))
                {
                    lock (github.Requests)
                    {
                        github.Requests.Add(new Request(name, 0, null, 404));
                    }

                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                }

                var bytes = File.ReadAllBytes(path);
                if (name == github.Corrupt && github.corrupted < github.CorruptTimes)
                {
                    github.corrupted++;
                    bytes[bytes.Length / 2] ^= 0xFF;
                }

                var etag = $"\"v-{name}{github.ETagSuffix}\"";
                var from = request.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0;
                var ifRange = request.Headers.IfRange?.EntityTag?.ToString();
                var whole = from == 0 || (ifRange is not null && ifRange != etag);
                var start = whole ? 0 : from;
                var response = new HttpResponseMessage(whole ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                {
                    Content = new StreamContent(new Sending(github, bytes, (int)start))
                };
                response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
                response.Content.Headers.ContentLength = bytes.Length - start;
                if (!whole)
                {
                    response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, bytes.Length - 1, bytes.Length);
                }

                lock (github.Requests)
                {
                    github.Requests.Add(new Request(name, from, ifRange, (int)response.StatusCode));
                }

                return Task.FromResult(response);
            }
        }

        /// <summary>The body, in chunks of 8 KB; it drops when the pretend GitHub says so.</summary>
        private sealed class Sending(PretendGitHub github, byte[] bytes, int position) : Stream
        {
            public override int Read(byte[] buffer, int offset, int count)
            {
                if (github.DelayPerChunk > TimeSpan.Zero)
                {
                    Thread.Sleep(github.DelayPerChunk);
                }

                if (github.DropAfter is { } drop && github.BytesSent >= drop)
                {
                    github.DropAfter = null;
                    throw new IOException("The connection was reset (pretend).");
                }

                var n = Math.Min(Math.Min(count, 8192), bytes.Length - position);
                Array.Copy(bytes, position, buffer, offset, n);
                position += n;
                Interlocked.Add(ref github.sent, n);
                return n;
            }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => position; set => throw new NotSupportedException(); }

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
