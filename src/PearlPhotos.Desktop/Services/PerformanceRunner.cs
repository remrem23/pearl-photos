using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>
/// Developer-only automated interactive benchmark (--performance-run). Opens the library in the real window and
/// drives it like a user: first grid, scrolling, fast scrolling, timeline jumps, selection, the viewer and next x20,
/// search, Favorites, Albums, a large album (open, scroll to the end, select, remove, Undo), Trash, back to All Photos,
/// and optionally a long session. Measures frame pacing,
/// UI-thread stalls, realized tiles, loaded images, memory, GC and catalog queries. A CI virtual machine is a
/// regression signal only; the user-perceived result comes from a run on a real PC with a real library.
/// Nothing is sent anywhere; the report is written only to the path given.
/// </summary>
public static class PerformanceRunner
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(60);

    public static async Task<int> RunAsync(DesktopStartupOptions options)
    {
        var processStart = Process.GetCurrentProcess().StartTime.ToUniversalTime();
        var report = new PerformanceRunReport(Environment.MachineName, Environment.ProcessorCount, System.Runtime.InteropServices.RuntimeInformation.OSDescription);
        var viewModel = new LibraryShellViewModel { EnableBackgroundWork = true };
        var window = new MainWindow
        {
            DataContext = viewModel,
            Width = 1600,
            Height = 1000,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0
        };
        Application.Current.MainWindow = window;
        var rendered = new TaskCompletionSource();
        window.ContentRendered += (_, _) => rendered.TrySetResult();
        window.Show();
        await rendered.Task.WaitAsync(StepTimeout).ConfigureAwait(true);
        report.Milestone("Process start → shell visible", DateTime.UtcNow - processStart);

        using var monitor = new PerformanceMonitor(window.Dispatcher);
        monitor.ProfileSlowOperations();
        monitor.Start();
        report.RenderTier = RenderCapability.Tier >> 16;

        // Startup: open the library and wait for the first grid and its thumbnails.
        await viewModel.StartAsync(options.LibraryPath).ConfigureAwait(true);
        if (options.PerformanceImportFolder is { } importFolder)
        {
            await ImportAsync(report, window, viewModel, importFolder, options.PerformanceImportDatesOnly, options.PerformanceImportListOnly, options.PerformanceReport).ConfigureAwait(true);
            if (options.PerformanceImportListOnly || options.PerformanceImportExit)
            {
                var listReport = options.PerformanceReport ?? Path.Combine(Path.GetTempPath(), "pearl-performance-run.md");
                report.Write(listReport, options.LibraryPath);
                Console.WriteLine($"Performance report written: {listReport}");
                window.Close();
                return 0;
            }
        }

        if (options.PerformanceScrollOnly)
        {
            await ScrollOnlyAsync(report, window, viewModel).ConfigureAwait(true);
            var scrollReport = options.PerformanceReport ?? Path.Combine(Path.GetTempPath(), "pearl-performance-run.md");
            report.Write(scrollReport, options.LibraryPath);
            Console.WriteLine($"Performance report written: {scrollReport}");
            window.Close();
            return 0;
        }

        var firstGrid = await WaitUntilAsync(() => window.GetGridVisualStats().RealizedTiles > 0, StepTimeout).ConfigureAwait(true);
        report.Milestone("Process start → first photo grid visible", DateTime.UtcNow - processStart, firstGrid ? null : "no tile appeared");
        var firstViewport = await WaitUntilAsync(() => window.GetGridVisualStats().ViewportReady, StepTimeout).ConfigureAwait(true);
        report.Milestone("Process start → first viewport thumbnails ready", DateTime.UtcNow - processStart, firstViewport ? null : "timed out");
        report.Segments.Add(monitor.EndSegment("Startup (library open → first viewport)"));
        report.Memory("After startup", window);

        await SegmentAsync(report, monitor, window, "Home → All Photos", async () =>
        {
            var version = viewModel.CatalogLoadVersion;
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await WaitForCatalogAsync(viewModel, window, version).ConfigureAwait(true);
        }).ConfigureAwait(true);

        await SegmentAsync(report, monitor, window, "Scroll 10 s (steady, ~1,800 px/s)", () => ScrollAsync(viewModel, window, pixelsPerFrame: 30, TimeSpan.FromSeconds(10))).ConfigureAwait(true);
        await SegmentAsync(report, monitor, window, "Fast continuous scroll 5 s (~9,000 px/s)", () => ScrollAsync(viewModel, window, pixelsPerFrame: 150, TimeSpan.FromSeconds(5))).ConfigureAwait(true);
        report.Memory("After scrolling", window);

        var total = Math.Max(1, viewModel.PhotoTimelineTotalCount);
        foreach (var (name, fraction) in new[] { ("Jump to middle of the library", 0.5), ("Jump to end of the library", 0.999), ("Jump back to start", 0.0) })
        {
            await SegmentAsync(report, monitor, window, name, async () =>
            {
                window.PerformanceJumpToIndex((long)(total * fraction));
                await Task.Delay(50).ConfigureAwait(true);
                // A jump outside the loaded window lands after the 140 ms pause and the page load: wait for it, so the
                // next steps start from the photos it shows (not from where the view was).
                await WaitUntilAsync(() => !window.IsTimelineNavigationPending && !viewModel.IsCatalogWindowLoading, StepTimeout).ConfigureAwait(true);
                await WaitUntilAsync(() => !viewModel.IsBusy, StepTimeout).ConfigureAwait(true);
                await WaitUntilAsync(() => window.GetGridVisualStats().ViewportReady, StepTimeout).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }

        var tiles = window.GetViewportTiles();
        if (tiles.Count > 0)
        {
            await SegmentAsync(report, monitor, window, "Select a photo (details)", async () =>
            {
                await viewModel.HandleAssetClickAsync(tiles[0], controlPressed: false, shiftPressed: false).ConfigureAwait(true);
                await WaitUntilAsync(() => viewModel.AssetDetails.AssetId == tiles[0].AssetId, StepTimeout).ConfigureAwait(true);
            }).ConfigureAwait(true);

            var clicked = tiles.Take(10).ToList();
            string? note = null;
            await SegmentAsync(report, monitor, window, $"Click {clicked.Count} photos quickly", async () =>
            {
                var clicks = new List<Task>();
                foreach (var tile in clicked)
                {
                    clicks.Add(viewModel.HandleAssetClickAsync(tile, controlPressed: false, shiftPressed: false));
                    await Task.Delay(30).ConfigureAwait(true);
                }

                await Task.WhenAll(clicks).ConfigureAwait(true);
                await WaitUntilAsync(() => viewModel.AssetDetails.AssetId == clicked[^1].AssetId, StepTimeout).ConfigureAwait(true);
                note = viewModel.AssetDetails.AssetId == clicked[^1].AssetId ? "details show the last clicked photo" : "STALE details";
            }, () => note).ConfigureAwait(true);

            await ViewerAsync(report, monitor, window, viewModel, tiles[0]).ConfigureAwait(true);
        }

        if (options.PerformanceExtended)
        {
            await ExtendedAsync(report, monitor, window, viewModel).ConfigureAwait(true);
        }

        await SegmentAsync(report, monitor, window, "Search 'IMG_01'", async () =>
        {
            var version = viewModel.CatalogLoadVersion;
            viewModel.SearchText = "IMG_01";
            Execute(viewModel.ApplyFiltersCommand);
            await WaitForCatalogAsync(viewModel, window, version).ConfigureAwait(true);
        }).ConfigureAwait(true);
        await SegmentAsync(report, monitor, window, "Clear search", async () =>
        {
            var version = viewModel.CatalogLoadVersion;
            viewModel.SearchText = "";
            Execute(viewModel.ApplyFiltersCommand);
            await WaitForCatalogAsync(viewModel, window, version).ConfigureAwait(true);
        }).ConfigureAwait(true);

        await SegmentAsync(report, monitor, window, "Favorites", async () =>
        {
            var version = viewModel.CatalogLoadVersion;
            viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
            await WaitForCatalogAsync(viewModel, window, version).ConfigureAwait(true);
        }).ConfigureAwait(true);
        await SegmentAsync(report, monitor, window, "Albums", async () =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }).ConfigureAwait(true);
        await LargeAlbumAsync(report, monitor, window, viewModel, options.PerformanceAlbumEdits).ConfigureAwait(true);
        await SegmentAsync(report, monitor, window, "Trash", async () =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
            Execute(viewModel.RefreshTrashCommand);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }).ConfigureAwait(true);
        await SegmentAsync(report, monitor, window, "Return to All Photos", async () =>
        {
            var version = viewModel.CatalogLoadVersion;
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await WaitForCatalogAsync(viewModel, window, version).ConfigureAwait(true);
        }).ConfigureAwait(true);
        await SegmentAsync(report, monitor, window, "Scroll again 5 s", () => ScrollAsync(viewModel, window, pixelsPerFrame: 30, TimeSpan.FromSeconds(5))).ConfigureAwait(true);
        report.Memory("After scenario", window);

        if (options.PerformanceMinutes > 0)
        {
            await LongSessionAsync(report, monitor, window, viewModel, TimeSpan.FromMinutes(options.PerformanceMinutes)).ConfigureAwait(true);
        }

        var path = options.PerformanceReport ?? Path.Combine(Path.GetTempPath(), "pearl-performance-run.md");
        report.Write(path, options.LibraryPath);
        Console.WriteLine($"Performance report written: {path}");
        window.Close();
        return 0;
    }

    /// <summary>
    /// T07: the folder added to the library as Add folder does (indexed where it is), then Pearl's own background work
    /// until every thumbnail and every photo's details are done, read from the catalog every 5 s. Hours on a large
    /// library are expected; progress goes to the console every minute.
    /// </summary>
    private static async Task ImportAsync(PerformanceRunReport report, MainWindow window, LibraryShellViewModel viewModel, string folder, bool datesOnly, bool listOnly, string? reportPath)
    {
        var clock = Stopwatch.StartNew();
        // T95: the grid is on screen while the folder is added, as a person would watch it.
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        var walk = new WalkSampler(PearlPhotos.Core.LibraryPaths.FromRoot(viewModel.CurrentLibraryPath!), viewModel, window, clock);
        // A failed add is tried again, as a person would press Add folder again; each failure is kept in the report.
        for (var attempt = 1; ; attempt++)
        {
            viewModel.ImportSourcePath = folder;
            var adding = viewModel.AddFolderInPlaceAsync();
            while (!adding.IsCompleted || viewModel.IsLibraryIndexing)
            {
                await walk.SampleAsync().ConfigureAwait(true);
                await Task.Delay(250).ConfigureAwait(true);
            }

            await adding.ConfigureAwait(true);
            await walk.SampleAsync().ConfigureAwait(true);
            var status = viewModel.LibraryIndexingStatus ?? string.Empty;
            if (!status.StartsWith("Could not add", StringComparison.Ordinal) || attempt == 3)
            {
                break;
            }

            report.Milestone($"Import: adding the folder FAILED (attempt {attempt}), tried again", clock.Elapsed, status);
            await Task.Delay(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
        }

        report.Milestone("Import: folder indexed (items in the catalog)", clock.Elapsed, viewModel.LibraryIndexingStatus);
        walk.Report(report, reportPath);
        if (listOnly)
        {
            return;
        }

        await WhileImportingAsync(report, window, viewModel, clock).ConfigureAwait(true);

        var paths = PearlPhotos.Core.LibraryPaths.FromRoot(viewModel.CurrentLibraryPath!);
        var queries = new PearlPhotos.Storage.CatalogHealthQueries(paths);
        var nextPrint = TimeSpan.Zero;
        var quiet = 0;
        PearlPhotos.Storage.BackgroundWorkCounts counts = default!;
        var thumbnailsDoneAt = (TimeSpan?)null;
        var detailsDoneAt = (TimeSpan?)null;
        // T106: the Live Photo pass runs once the details are read; the run waits for it too (T89 closed before it).
        var liveStore = new PearlPhotos.Storage.LivePhotoLinkStore(paths);
        var livePhotosDoneAt = (TimeSpan?)null;
        var livePending = 0;
        // T87: when the photo details (capture dates) reach half, nine tenths and all of the library.
        var detailsShares = new[] { 50, 90 };
        var detailsShareAt = new TimeSpan?[detailsShares.Length];
        var busyReads = 0;
        while (true)
        {
            try
            {
                counts = await queries.CountBackgroundWorkAsync().ConfigureAwait(true);
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
            {
                // The catalog stayed locked longer than its 5 s wait: a finding, not a reason to stop measuring.
                busyReads++;
                Console.WriteLine($"Import {clock.Elapsed.TotalMinutes:0} min: the catalog was locked ({busyReads} times so far)");
                await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
                continue;
            }

            thumbnailsDoneAt ??= counts.ThumbnailsWaiting == 0 ? clock.Elapsed : null;
            detailsDoneAt ??= counts.DetailsWaiting == 0 ? clock.Elapsed : null;
            try
            {
                livePending = await liveStore.CountPendingLinkRequestsAsync().ConfigureAwait(true);
            }
            catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
            {
                livePending = 1; // read again on the next tick
            }

            livePhotosDoneAt ??= detailsDoneAt is not null && livePending == 0 ? clock.Elapsed : null;
            for (var share = 0; share < detailsShares.Length; share++)
            {
                var read = counts.DetailsTotal - counts.DetailsWaiting;
                detailsShareAt[share] ??= counts.DetailsTotal > 0 && read * 100L >= detailsShares[share] * (long)counts.DetailsTotal ? clock.Elapsed : null;
            }

            if (clock.Elapsed >= nextPrint)
            {
                Console.WriteLine($"Import {clock.Elapsed.TotalMinutes:0} min: thumbnails ready {counts.ThumbnailsReady:N0}, waiting {counts.ThumbnailsWaiting:N0}, failed {counts.ThumbnailsFailed:N0}; details waiting {counts.DetailsWaiting:N0} of {counts.DetailsTotal:N0}; Live Photo pass {(livePending == 0 ? "done" : "waiting")}");
                nextPrint = clock.Elapsed + TimeSpan.FromMinutes(1);
            }

            quiet = counts.ThumbnailsWaiting == 0 && counts.DetailsWaiting == 0 && livePending == 0 ? quiet + 1 : 0;
            if (quiet >= 2 || (datesOnly && counts.DetailsWaiting == 0) || clock.Elapsed > TimeSpan.FromHours(8))
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
        }

        var note = $"{counts.ThumbnailsReady:N0} thumbnails ready, {counts.ThumbnailsFailed:N0} failed; details for {counts.DetailsTotal - counts.DetailsWaiting:N0} of {counts.DetailsTotal:N0}; catalog locked on {busyReads} of the 5 s reads";
        if (thumbnailsDoneAt is { } thumbs)
        {
            report.Milestone("Import: all thumbnails made", thumbs);
        }

        for (var share = 0; share < detailsShares.Length; share++)
        {
            if (detailsShareAt[share] is { } at)
            {
                report.Milestone($"Import: photo details read for {detailsShares[share]} %", at);
            }
        }

        if (detailsDoneAt is { } details)
        {
            report.Milestone("Import: all photo details read", details);
        }

        if (livePhotosDoneAt is { } live)
        {
            var pairs = (await liveStore.LoadPairsAsync().ConfigureAwait(true)).Count(row => row.Status == nameof(LivePhotoPairingStatus.Complete));
            report.Milestone("Import: Live Photo pass finished", live, $"{pairs:N0} pairs");
        }

        report.Milestone("Import: background work finished", clock.Elapsed, note);
        await MeasureScrollingAsync(report, window, viewModel, clock, "Import done: 10 s of scrolling with nothing in the background").ConfigureAwait(true);
        await viewModel.RefreshCatalogAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// T95, while the photos' details and thumbnails are still being made: 10 s of steady scrolling (garbage collections
    /// counted), then a jump to the middle of the timeline the way a click on the year scrubber does, timed until every
    /// tile on screen shows its picture.
    /// </summary>
    private static async Task WhileImportingAsync(PerformanceRunReport report, MainWindow window, LibraryShellViewModel viewModel, Stopwatch clock)
    {
        await MeasureScrollingAsync(report, window, viewModel, clock, "Import: 10 s of scrolling while photos are read").ConfigureAwait(true);

        var total = viewModel.PhotoTimelineTotalCount;
        if (total <= 0)
        {
            return;
        }

        var jumped = Stopwatch.StartNew();
        window.RequestTimelineNavigation(viewModel, total / 2d, continuous: false);
        await WaitUntilAsync(() => !window.IsTimelineNavigationPending, StepTimeout).ConfigureAwait(true);
        var ready = await WaitUntilAsync(() => window.GetGridVisualStats().ViewportReady, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
        var stats = window.GetGridVisualStats();
        report.Milestone(
            "Import: a jump to the middle → every tile on screen has its picture",
            jumped.Elapsed,
            ready ? $"{stats.TilesInViewport} tiles on screen" : $"not within 30 s: {stats.ViewportTilesWithImage} of {stats.TilesInViewport} tiles had a picture");
    }

    /// <summary>
    /// T98: All Photos with nothing in the background, two runs of 10 s scrolling, each with what UI Automation did
    /// meanwhile (who listens, how often the window was asked for its tree, which elements have automation peers).
    /// </summary>
    private static async Task ScrollOnlyAsync(PerformanceRunReport report, MainWindow window, LibraryShellViewModel viewModel)
    {
        var clock = Stopwatch.StartNew();
        var version = viewModel.CatalogLoadVersion;
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitForCatalogAsync(viewModel, window, version).ConfigureAwait(true);
        await WaitUntilAsync(() => window.GetGridVisualStats().ViewportReady, StepTimeout).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        await Task.Delay(3000).ConfigureAwait(true);
        report.Milestone("UI Automation before scrolling", clock.Elapsed, AutomationCensus.Describe(window));
        // T105: first, with no thumbnail in memory yet, the wheel as a person turns it; down, then back up the same way.
        await MeasureWheelAsync(report, window, viewModel, clock, "Wheel: 10 s down, a notch every 40 ms", direction: 1).ConfigureAwait(true);
        await MeasureWheelAsync(report, window, viewModel, clock, "Wheel: 10 s back up over the same photos", direction: -1).ConfigureAwait(true);
        for (var run = 1; run <= 2; run++)
        {
            // As T95: 24 px a frame, back to the top at the end. The frame rate decides the speed (on the test PC the
            // window draws one to three thousand frames a second, and the library flies past several times).
            using var census = new AutomationCensus(window);
            await MeasureScrollingAsync(report, window, viewModel, clock, $"Idle: 10 s of scrolling, run {run}").ConfigureAwait(true);
            report.Milestone($"UI Automation during run {run}", clock.Elapsed, census.Result());
        }
    }

    /// <summary>
    /// T105: 10 s of wheel notches (the routed wheel events a mouse sends, through the grid's own smooth scrolling), one
    /// every 40 ms. Every notch looks at the tiles on screen: how often one of them had no picture yet, and the longest
    /// time that lasted; then, after the last notch, how long until every tile on screen has its picture. Also garbage
    /// collections, thumbnails decoded, and how often the thumbnail service looked at photos it had already answered for.
    /// </summary>
    private static async Task MeasureWheelAsync(PerformanceRunReport report, MainWindow window, LibraryShellViewModel viewModel, Stopwatch clock, string name, int direction)
    {
        var scroller = (SmoothScrollViewer)window.PerformanceScroller;
        await Task.Delay(500).ConfigureAwait(true);
        var collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        var (decodes, hits) = (PerformanceCounters.ThumbnailDecodes, PerformanceCounters.ThumbnailMemoryHits);
        var serviceBefore = viewModel.GetThumbnailServiceStats();
        using var allocations = new AllocationSampler(GetCurrentThreadId());
        var samples = 0;
        var travelled = 0d;
        var wraps = 0;
        var scrollEvents = 0;
        var gridVisible = 0;
        void CountScroll(object sender, System.Windows.Controls.ScrollChangedEventArgs e) => scrollEvents++;
        scroller.ScrollChanged += CountScroll;
        var navigationPending = 0;
        var largestScroll = 0d;
        var reports = viewModel.ViewportReports;
        var waitingSamples = 0;
        var waitingSince = (TimeSpan?)null;
        var longestWait = TimeSpan.Zero;
        var run = Stopwatch.StartNew();
        while (run.Elapsed < TimeSpan.FromSeconds(10))
        {
            largestScroll = Math.Max(largestScroll, scroller.ScrollableHeight);
            navigationPending += window.IsTimelineNavigationPending ? 1 : 0;
            gridVisible += viewModel.IsCatalogViewVisible && scroller.IsVisible ? 1 : 0;
            if (direction > 0 && scroller.VerticalOffset >= scroller.ScrollableHeight - 1)
            {
                wraps++;
                scroller.ScrollToTop();
            }

            var before = scroller.VerticalOffset;
            RaiseWheel(scroller, -direction * SmoothScrollViewer.NotchDelta);
            await Task.Delay(40).ConfigureAwait(true);
            travelled += Math.Abs(scroller.VerticalOffset - before);
            var stats = window.GetGridVisualStats();
            samples++;
            if (stats.ViewportTilesWaiting > 0)
            {
                waitingSamples++;
                waitingSince ??= run.Elapsed;
                longestWait = TimeSpan.FromTicks(Math.Max(longestWait.Ticks, (run.Elapsed - waitingSince.Value).Ticks));
            }
            else
            {
                waitingSince = null;
            }
        }

        scroller.ScrollChanged -= CountScroll;
        var end = window.GetGridVisualStats();
        var firstShown = window.PerformanceFirstVisible?.AssetId ?? "none";
        var where = FormattableString.Invariant($"at the end offset {scroller.VerticalOffset:0} of {scroller.ExtentHeight:0}, catalog position {window.PerformanceCatalogPosition:0}, {end.RealizedTiles} tiles realized, {end.TilesInViewport} on screen, first {firstShown}; ");
        var stopped = Stopwatch.StartNew();
        var ready = await WaitUntilAsync(() => window.GetGridVisualStats().ViewportReady, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
        var afterStop = stopped.Elapsed;
        var serviceAfter = viewModel.GetThumbnailServiceStats();
        var checkedAgain = serviceAfter is not null && serviceBefore is not null ? serviceAfter.CacheHits - serviceBefore.CacheHits : -1;
        var made = serviceAfter is not null && serviceBefore is not null ? serviceAfter.Generated - serviceBefore.Generated : -1;
        report.Milestone(
            name,
            clock.Elapsed,
            where + string.Create(CultureInfo.InvariantCulture, $"view moved {travelled:0} px (back to the top {wraps} times, at most {largestScroll:0} px to scroll, scrubber jump pending at {navigationPending} notches, {viewModel.CatalogPageOffset + viewModel.CatalogLoadedCount:N0} photos loaded up to, {scrollEvents} scroll events, grid shown at {gridVisible} notches, page {viewModel.CurrentPage}), {viewModel.ViewportReports - reports} viewport reports; a tile on screen without its picture at {waitingSamples} of {samples} notches, at most {longestWait.TotalMilliseconds:0} ms in a row; after the last notch every picture in {(ready ? $"{afterStop.TotalMilliseconds:0} ms" : "more than 30 s")}; garbage collections gen0 {GC.CollectionCount(0) - collections[0]}, gen1 {GC.CollectionCount(1) - collections[1]}, gen2 {GC.CollectionCount(2) - collections[2]} ({allocations.Collections()}); thumbnails decoded {PerformanceCounters.ThumbnailDecodes - decodes}, taken from memory {PerformanceCounters.ThumbnailMemoryHits - hits}; thumbnail service: made {made}, looked at again (already made) {checkedAgain}"));
    }

    /// <summary>A wheel notch through the routed events, as the mouse sends it (as the wheel benchmark does).</summary>
    private static void RaiseWheel(SmoothScrollViewer scroller, int delta)
    {
        var target = scroller.InputHitTest(new Point(scroller.ActualWidth / 2, scroller.ActualHeight / 2)) as UIElement ?? scroller;
        var preview = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent };
        target.RaiseEvent(preview);
        if (!preview.Handled)
        {
            target.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = System.Windows.Input.Mouse.MouseWheelEvent });
        }
    }

    /// <summary>
    /// T98: what UI Automation does to the window. Whether any UI Automation client listens on this desktop (then WPF
    /// keeps automation peers up to date after every layout pass), how often the window was asked for its automation
    /// tree (WM_GETOBJECT), how often the window's peer listed its children, and which elements have peers.
    /// </summary>
    private sealed class AutomationCensus : IDisposable
    {
        private const int WmGetObject = 0x003D;
        private readonly MainWindow window;
        private readonly System.Windows.Interop.HwndSource? source;
        private readonly int childrenListedBefore = MainWindow.AutomationChildrenListed;
        private int getObject;
        private int getObjectUiaRoot;

        public AutomationCensus(MainWindow window)
        {
            this.window = window;
            source = PresentationSource.FromVisual(window) as System.Windows.Interop.HwndSource;
            source?.AddHook(Hook);
        }

        private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmGetObject)
            {
                getObject++;
                if ((int)(long)lParam == -25)
                {
                    getObjectUiaRoot++;
                }
            }

            return IntPtr.Zero;
        }

        public string Result()
            => string.Create(CultureInfo.InvariantCulture, $"WM_GETOBJECT {getObject} (UI Automation root {getObjectUiaRoot}); the window's peer listed its children {MainWindow.AutomationChildrenListed - childrenListedBefore} times; ") + Describe(window);

        public static string Describe(MainWindow window)
        {
            var elements = 0;
            var withPeer = 0;
            var hiddenWithPeer = 0;
            var byType = new Dictionary<string, int>(StringComparer.Ordinal);
            var stack = new Stack<DependencyObject>();
            stack.Push(window);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (node is UIElement element)
                {
                    elements++;
                    if (System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(element) is not null)
                    {
                        withPeer++;
                        if (!element.IsVisible)
                        {
                            hiddenWithPeer++;
                        }

                        var name = element.GetType().Name;
                        byType[name] = byType.GetValueOrDefault(name) + 1;
                    }
                }

                for (var index = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node) - 1; index >= 0; index--)
                {
                    stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(node, index));
                }
            }

            var listening = System.Windows.Automation.Provider.AutomationInteropProvider.ClientsAreListening;
            var top = string.Join(", ", byType.OrderByDescending(pair => pair.Value).Take(8).Select(pair => $"{pair.Key} {pair.Value}"));
            return string.Create(CultureInfo.InvariantCulture, $"clients listening: {listening}; {elements} elements, {withPeer} with an automation peer ({hiddenWithPeer} of them not visible); peers: {top}")
                + (MainWindow.AutomationChildrenStack is { } trace ? "; who asked the window's peer for its children: " + trace : "");
        }

        public void Dispose() => source?.RemoveHook(Hook);
    }

    /// <summary>
    /// 10 s of steady scrolling from the top: garbage collections, memory allocated in all and by the window's thread,
    /// and what the window's thread allocated most (sampled by the runtime about every 100 KB; T95).
    /// </summary>
    private static async Task MeasureScrollingAsync(PerformanceRunReport report, MainWindow window, LibraryShellViewModel viewModel, Stopwatch clock, string name)
    {
        var frames = 0;
        void CountFrame(object? sender, EventArgs e) => frames++;
        var scroller = window.PerformanceScroller;
        scroller.ScrollToTop();
        await Task.Delay(500).ConfigureAwait(true);
        var collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        var allocated = GC.GetTotalAllocatedBytes();
        var allocatedByUi = GC.GetAllocatedBytesForCurrentThread();
        var (decodes, hits, misses) = (PerformanceCounters.ThumbnailDecodes, PerformanceCounters.ThumbnailMemoryHits, PerformanceCounters.ThumbnailMemoryMisses);
        var (invalidations, evictions, tileBitmaps) = (ThumbnailImageCache.Invalidations, ThumbnailImageCache.Evictions, ThumbnailBrush.BitmapsMade);
        using var allocations = new AllocationSampler(GetCurrentThreadId());
        CompositionTarget.Rendering += CountFrame;
        await ScrollAsync(viewModel, window, 24, TimeSpan.FromSeconds(10)).ConfigureAwait(true);
        CompositionTarget.Rendering -= CountFrame;
        var stopped = Stopwatch.StartNew();
        var ready = await WaitUntilAsync(() => window.GetGridVisualStats().ViewportReady, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
        var settle = ready ? string.Create(CultureInfo.InvariantCulture, $"{stopped.Elapsed.TotalMilliseconds:0} ms") : "more than 30 s";
        var byUi = (GC.GetAllocatedBytesForCurrentThread() - allocatedByUi) / 1048576d;
        report.Milestone(
            name,
            clock.Elapsed,
            string.Create(CultureInfo.InvariantCulture, $"{frames / 10} frames a second; after it stopped every picture on screen in {settle}; garbage collections gen0 {GC.CollectionCount(0) - collections[0]}, gen1 {GC.CollectionCount(1) - collections[1]}, gen2 {GC.CollectionCount(2) - collections[2]}; {(GC.GetTotalAllocatedBytes() - allocated) / 1048576d:0} MB allocated, {byUi:0} MB of it by the window's thread; most by the window's thread: {allocations.Top(12)}; collections by reason: {allocations.Collections()}; thumbnails decoded {PerformanceCounters.ThumbnailDecodes - decodes}, taken from memory {PerformanceCounters.ThumbnailMemoryHits - hits}, missing from memory {PerformanceCounters.ThumbnailMemoryMisses - misses}, dropped as written again {ThumbnailImageCache.Invalidations - invalidations}, dropped for the budget {ThumbnailImageCache.Evictions - evictions}, {ThumbnailImageCache.Shared.Count} in memory; tile bitmaps made {ThumbnailBrush.BitmapsMade - tileBitmaps}"));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    /// <summary>The runtime's allocation samples (one about every 100 KB) of one thread, by type.</summary>
    private sealed class AllocationSampler : System.Diagnostics.Tracing.EventListener
    {
        private readonly uint threadId;
        private readonly Dictionary<string, long> bytesByType = new(StringComparer.Ordinal);

        public AllocationSampler(uint threadId)
        {
            this.threadId = threadId;
            foreach (var source in System.Diagnostics.Tracing.EventSource.GetSources())
            {
                OnEventSourceCreated(source);
            }
        }

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource eventSource)
        {
            if (threadId != 0 && eventSource.Name == "Microsoft-Windows-DotNETRuntime")
            {
                // GC keyword, verbose: GCAllocationTick.
                EnableEvents(eventSource, System.Diagnostics.Tracing.EventLevel.Verbose, (System.Diagnostics.Tracing.EventKeywords)0x1);
            }
        }

        private static readonly string[] GcReasons =
        [
            "small allocations", "induced", "low memory", "empty", "large allocations", "out of space (SOH)", "out of space (LOH)",
            "induced, not forced", "internal", "induced low memory", "induced compacting", "low memory (host)", "PM full GC",
            "low memory (host, blocking)"
        ];

        private readonly Dictionary<string, int> collectionsByReason = new(StringComparer.Ordinal);

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs eventData)
        {
            if (eventData.EventName?.StartsWith("GCStart", StringComparison.Ordinal) == true && eventData.PayloadNames is { } names && eventData.Payload is { } payload)
            {
                // T98: why each collection ran (a gen2 collection that is induced is someone's GC.Collect).
                var depth = names.IndexOf("Depth") is var d and >= 0 ? Convert.ToInt32(payload[d], CultureInfo.InvariantCulture) : -1;
                var reason = names.IndexOf("Reason") is var r and >= 0 ? Convert.ToInt32(payload[r], CultureInfo.InvariantCulture) : -1;
                var gcType = names.IndexOf("Type") is var k and >= 0 ? Convert.ToInt32(payload[k], CultureInfo.InvariantCulture) : -1;
                var kind = gcType switch { 0 => "blocking", 1 => "background", 2 => "foreground", _ => "?" };
                var key = $"gen{depth} {kind} {(reason >= 0 && reason < GcReasons.Length ? GcReasons[reason] : reason.ToString(CultureInfo.InvariantCulture))}";
                lock (collectionsByReason)
                {
                    collectionsByReason[key] = collectionsByReason.GetValueOrDefault(key) + 1;
                }

                return;
            }

            if (eventData.EventName?.StartsWith("GCAllocationTick", StringComparison.Ordinal) != true || eventData.OSThreadId != threadId || eventData.PayloadNames is null)
            {
                return;
            }

            var type = eventData.PayloadNames.IndexOf("TypeName") is var t and >= 0 ? eventData.Payload?[t] as string ?? "?" : "?";
            var amount = eventData.PayloadNames.IndexOf("AllocationAmount64") is var a and >= 0 ? Convert.ToInt64(eventData.Payload?[a], CultureInfo.InvariantCulture) : 100_000;
            lock (bytesByType)
            {
                bytesByType[type] = bytesByType.GetValueOrDefault(type) + amount;
            }
        }

        /// <summary>The collections by generation and reason, most first.</summary>
        public string Collections()
        {
            lock (collectionsByReason)
            {
                return string.Join(", ", collectionsByReason.OrderByDescending(pair => pair.Value).Select(pair => $"{pair.Key} {pair.Value}"));
            }
        }

        public string Top(int count)
        {
            lock (bytesByType)
            {
                return string.Join(", ", bytesByType.OrderByDescending(pair => pair.Value).Take(count).Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key} {pair.Value / 1048576d:0} MB")));
            }
        }
    }

    /// <summary>T07: the steps a large library makes harder, beyond the standard scenario.</summary>
    private static async Task ExtendedAsync(PerformanceRunReport report, PerformanceMonitor monitor, MainWindow window, LibraryShellViewModel viewModel)
    {
        async Task FilterAsync(string name, Action apply)
        {
            await SegmentAsync(report, monitor, window, name, async () =>
            {
                var version = viewModel.CatalogLoadVersion;
                apply();
                Execute(viewModel.ApplyFiltersCommand);
                await WaitForCatalogAsync(viewModel, window, version).ConfigureAwait(true);
            }, () => $"{viewModel.PhotoTimelineTotalCount:N0} found").ConfigureAwait(true);
            await viewModel.ClearFiltersAsync().ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }

        await FilterAsync("Filter: videos", () => viewModel.SelectedMediaFilter = MediaFilterOption.Defaults.First(option => option.MediaType == MediaType.Video));
        await FilterAsync("Filter: this year", () => viewModel.SelectedDateFilter = DateFilterOption.Defaults.First(option => option.Kind == DateFilterKind.ThisYear));
        await FilterAsync("Filter: camera 'Canon'", () => viewModel.CameraFilterText = "Canon");
        await FilterAsync("Filter: with location", () => viewModel.HasGpsOnly = true);
        await FilterAsync("Search 'дача' (Russian, lower case)", () => viewModel.SearchText = "дача");
        await FilterAsync("Search 'Дача' (Russian, as written)", () => viewModel.SearchText = "Дача");
        await FilterAsync("Search 'IMG_1' (underscore)", () => viewModel.SearchText = "IMG_1");
        await FilterAsync("Search with no result", () => viewModel.SearchText = "nothing-is-called-this");

        await SegmentAsync(report, monitor, window, "Select all (Ctrl+A) in All Photos", () =>
        {
            viewModel.SelectAllInGrid();
            return Task.CompletedTask;
        }, () => $"{viewModel.SelectedAssetCount:N0} selected of {viewModel.PhotoTimelineTotalCount:N0} (the photos loaded in the grid)").ConfigureAwait(true);
        viewModel.ClearAssetSelection();

        await SegmentAsync(report, monitor, window, "Duplicates page", async () =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.DuplicatesPage);
            await viewModel.DuplicateListLoad.ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }, () => $"{viewModel.DuplicateGroupCount:N0} groups").ConfigureAwait(true);

        await SegmentAsync(report, monitor, window, "Library health: quick check", async () =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
            await viewModel.RunLibraryHealthCheckAsync(PearlPhotos.Import.HealthCheckDepth.Quick).ConfigureAwait(true);
        }, () => viewModel.HealthStatusTitle).ConfigureAwait(true);

        await SegmentAsync(report, monitor, window, "Library health: deep check", async () =>
        {
            await viewModel.RunLibraryHealthCheckAsync(PearlPhotos.Import.HealthCheckDepth.Deep).ConfigureAwait(true);
        }, () => viewModel.HealthStatusTitle).ConfigureAwait(true);

        await SegmentAsync(report, monitor, window, "Catalog backup (Back up now)", async () =>
        {
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            await viewModel.BackupDatabaseAsync().ConfigureAwait(true);
        }, () => viewModel.BackupResult).ConfigureAwait(true);

        await SegmentAsync(report, monitor, window, "Back to All Photos", async () =>
        {
            var version = viewModel.CatalogLoadVersion;
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await WaitForCatalogAsync(viewModel, window, version).ConfigureAwait(true);
        }).ConfigureAwait(true);
        report.Memory("After the extended steps", window);
    }

    /// <summary>
    /// The largest album, opened in the grid: open, fast scroll to its end and select photos. With
    /// <paramref name="albumEdits"/> (synthetic libraries only, passed by qa-performance.ps1) the selection is also
    /// removed from the album and put back with Undo; without it the run changes nothing, as on a user's own library.
    /// </summary>
    private static async Task LargeAlbumAsync(PerformanceRunReport report, PerformanceMonitor monitor, MainWindow window, LibraryShellViewModel viewModel, bool albumEdits)
    {
        await WaitUntilAsync(() => viewModel.Albums.Count > 0, StepTimeout).ConfigureAwait(true);
        var album = viewModel.Albums.OrderByDescending(candidate => candidate.AssetCount).FirstOrDefault();
        if (album is null || album.AssetCount == 0)
        {
            return;
        }

        var size = album.AssetCount;
        await SegmentAsync(report, monitor, window, $"Open album ({size:N0} items)", async () =>
        {
            var version = viewModel.CatalogLoadVersion;
            await viewModel.OpenAlbumAsync(album).ConfigureAwait(true);
            await WaitForCatalogAsync(viewModel, window, version).ConfigureAwait(true);
        }, () => $"{viewModel.PhotoTimelineTotalCount:N0} in the album's timeline").ConfigureAwait(true);

        var reachedEnd = false;
        await SegmentAsync(report, monitor, window, "Album: fast scroll to the end (~9,000 px/s)", async () =>
        {
            var scroller = window.PerformanceScroller;
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(90);
            while (DateTime.UtcNow < end)
            {
                await NextFrameAsync().ConfigureAwait(true);
                var atBottom = scroller.VerticalOffset >= scroller.ScrollableHeight - 1;
                if (atBottom && !viewModel.CanLoadMoreAssets && !viewModel.IsCatalogWindowLoading)
                {
                    reachedEnd = true;
                    break;
                }

                scroller.ScrollToVerticalOffset(scroller.VerticalOffset + 150);
            }
        }, () => reachedEnd
            ? $"reached the last photo ({viewModel.CatalogPageOffset + viewModel.CatalogLoadedCount:N0} of {viewModel.PhotoTimelineTotalCount:N0}); window {viewModel.CatalogLoadedCount:N0} loaded"
            : "did NOT reach the end").ConfigureAwait(true);

        var tiles = window.GetViewportTiles().Take(10).ToList();
        if (tiles.Count == 0)
        {
            return;
        }

        await SegmentAsync(report, monitor, window, $"Album: Ctrl-select {tiles.Count} photos", async () =>
        {
            foreach (var tile in tiles)
            {
                await viewModel.HandleAssetClickAsync(tile, controlPressed: true, shiftPressed: false).ConfigureAwait(true);
            }
        }, () => viewModel.AlbumSelectionSummary).ConfigureAwait(true);
        if (!albumEdits)
        {
            viewModel.ClearAlbumSelection();
            return;
        }

        await SegmentAsync(report, monitor, window, $"Album: remove {tiles.Count} from the album", async () =>
        {
            await viewModel.RemoveSelectedFromAlbumAsync().ConfigureAwait(true);
        }, () => $"{viewModel.PhotoTimelineTotalCount:N0} left").ConfigureAwait(true);
        await SegmentAsync(report, monitor, window, "Album: Undo", async () =>
        {
            await viewModel.UndoAlbumRemovalAsync().ConfigureAwait(true);
        }, () => $"{viewModel.PhotoTimelineTotalCount:N0} in the album").ConfigureAwait(true);
    }

    private static async Task ViewerAsync(PerformanceRunReport report, PerformanceMonitor monitor, MainWindow window, LibraryShellViewModel viewModel, LibraryAssetTileViewModel tile)
    {
        ViewerViewModel? viewer = null;
        await SegmentAsync(report, monitor, window, "Open Viewer (until the image is shown)", async () =>
        {
            await viewModel.OpenViewerAsync(tile).ConfigureAwait(true);
            viewer = Application.Current.Windows.OfType<ViewerWindow>().LastOrDefault()?.DataContext as ViewerViewModel;
            if (viewer is not null)
            {
                await WaitUntilAsync(() => !viewer.IsLoading, StepTimeout).ConfigureAwait(true);
            }
        }).ConfigureAwait(true);
        if (viewer is null)
        {
            return;
        }

        var steps = new List<double>();
        await SegmentAsync(report, monitor, window, "Viewer next x20", async () =>
        {
            for (var index = 0; index < 20; index++)
            {
                var before = viewer.Asset?.AssetId;
                var stopwatch = Stopwatch.StartNew();
                Execute(viewer.NextCommand);
                if (!await WaitUntilAsync(() => viewer.Asset?.AssetId != before && !viewer.IsLoading, StepTimeout).ConfigureAwait(true))
                {
                    break;
                }

                steps.Add(stopwatch.Elapsed.TotalMilliseconds);
            }
        }, () => steps.Count == 0 ? "no step" : $"per photo: median {Median(steps):0} ms, max {steps.Max():0} ms, {steps.Count} steps").ConfigureAwait(true);
        Execute(viewer.CloseCommand);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }

    private static async Task LongSessionAsync(PerformanceRunReport report, PerformanceMonitor monitor, MainWindow window, LibraryShellViewModel viewModel, TimeSpan duration)
    {
        var end = DateTime.UtcNow + duration;
        var minute = 0;
        var nextSample = DateTime.UtcNow;
        monitor.BeginSegment();
        while (DateTime.UtcNow < end)
        {
            await ScrollAsync(viewModel, window, pixelsPerFrame: 60, TimeSpan.FromSeconds(8)).ConfigureAwait(true);
            window.PerformanceJumpToIndex(Random.Shared.NextInt64(Math.Max(1, viewModel.PhotoTimelineTotalCount)));
            await Task.Delay(400).ConfigureAwait(true);
            await WaitUntilAsync(() => window.GetGridVisualStats().ViewportReady, TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            var tiles = window.GetViewportTiles();
            if (tiles.Count > 0)
            {
                await viewModel.OpenViewerAsync(tiles[0]).ConfigureAwait(true);
                if (Application.Current.Windows.OfType<ViewerWindow>().LastOrDefault()?.DataContext is ViewerViewModel viewer)
                {
                    for (var index = 0; index < 5; index++)
                    {
                        Execute(viewer.NextCommand);
                        await Task.Delay(250).ConfigureAwait(true);
                    }

                    Execute(viewer.CloseCommand);
                }
            }

            viewModel.NavigateToPage(minute % 2 == 0 ? LibraryShellViewModel.FavoritesNavigation : LibraryShellViewModel.AllPhotosNavigation);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            if (DateTime.UtcNow >= nextSample)
            {
                report.Memory($"Long session minute {minute}", window);
                minute++;
                nextSample = DateTime.UtcNow.AddMinutes(1);
            }
        }

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        report.Memory("Long session end (after full GC)", window);
        report.Segments.Add(monitor.EndSegment($"Long session {duration.TotalMinutes:0} min"));
    }

    private static async Task SegmentAsync(PerformanceRunReport report, PerformanceMonitor monitor, MainWindow window, string name, Func<Task> action, Func<string?>? note = null)
    {
        var notIdle = await WaitForIdleAsync(window.DataContext as LibraryShellViewModel).ConfigureAwait(true);
        monitor.BeginSegment();
        string? error = notIdle is null ? null : "before the step: " + notIdle;
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            error = string.Join("; ", new[] { error, $"{ex.GetType().Name}: {ex.Message}" }.Where(value => value is not null));
        }

        var stats = window.GetGridVisualStats();
        var text = string.Join("; ", new[] { note?.Invoke(), error, $"{stats.RealizedTiles} realized tiles, {stats.LoadedImages} images, {ThumbnailImageCache.Shared.SizeBytes / 1048576d:0} MB decoded thumbnails" }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var segment = monitor.EndSegment(name, text);
        report.Segments.Add(segment);
        Console.WriteLine($"{name}: {segment.ElapsedMs:0} ms, frame p95 {segment.FrameP95Ms:0.0} ms, stalls {segment.UiStallsOver50Ms}, input max {segment.InputLatencyMaxMs:0} ms");
    }

    private static async Task ScrollAsync(LibraryShellViewModel viewModel, MainWindow window, double pixelsPerFrame, TimeSpan duration)
    {
        var scroller = window.PerformanceScroller;
        var end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end)
        {
            await NextFrameAsync().ConfigureAwait(true);
            if (scroller.VerticalOffset >= scroller.ScrollableHeight - 1)
            {
                if (viewModel.LoadMoreAssetsCommand.CanExecute(null))
                {
                    // The grid of this build pages with "Load more"; a user presses it to keep going.
                    viewModel.LoadMoreAssetsCommand.Execute(null);
                    await WaitUntilAsync(() => scroller.VerticalOffset < scroller.ScrollableHeight - 1, TimeSpan.FromSeconds(10)).ConfigureAwait(true);
                    continue;
                }

                if (scroller.ScrollableHeight <= 1)
                {
                    return;
                }

                scroller.ScrollToTop();
                continue;
            }

            scroller.ScrollToVerticalOffset(scroller.VerticalOffset + pixelsPerFrame);
        }
    }

    private static Task NextFrameAsync()
    {
        var frame = new TaskCompletionSource();
        void OnRendering(object? sender, EventArgs e)
        {
            CompositionTarget.Rendering -= OnRendering;
            frame.TrySetResult();
        }

        CompositionTarget.Rendering += OnRendering;
        return frame.Task;
    }

    private static async Task WaitForCatalogAsync(LibraryShellViewModel viewModel, MainWindow window, int previousVersion)
    {
        await WaitUntilAsync(() => viewModel.CatalogLoadVersion != previousVersion, StepTimeout).ConfigureAwait(true);
        await WaitUntilAsync(() => !viewModel.IsBusy, StepTimeout).ConfigureAwait(true);
        await WaitUntilAsync(() => window.GetGridVisualStats() is { } stats && (stats.ViewportReady || stats.RealizedTiles == 0), StepTimeout).ConfigureAwait(true);
    }

    /// <summary>
    /// Waits until the window is idle and Pearl is not busy, at most <see cref="StepTimeout"/> each. T97: a window that
    /// never goes idle (the UI thread busy without a pause) hung a T94 run for 12 minutes here with no word in the
    /// report; now the step goes on and says so, with how many layout passes the window made meanwhile.
    /// </summary>
    private static async Task<string?> WaitForIdleAsync(LibraryShellViewModel? viewModel)
    {
        var window = Application.Current?.MainWindow;
        var layoutPasses = 0;
        EventHandler countLayout = (_, _) => layoutPasses++;
        if (window is not null)
        {
            window.LayoutUpdated += countLayout;
        }

        // What keeps the window from going idle: the work posted to the UI thread meanwhile, by priority and method.
        var dispatcher = Dispatcher.CurrentDispatcher;
        var posted = new Dictionary<string, int>(StringComparer.Ordinal);
        var postedFrom = new Dictionary<string, string>(StringComparer.Ordinal);
        DispatcherHookEventHandler countPosted = (_, args) =>
        {
            var key = $"{args.Operation.Priority} {DescribeOperation(args.Operation)}";
            var count = posted.TryGetValue(key, out var seen) ? seen + 1 : 1;
            posted[key] = count;
            if (count == 500 && !postedFrom.ContainsKey(key))
            {
                // T108: who keeps posting it (the hook runs on the thread that posts).
                postedFrom[key] = string.Join(" ← ", new StackTrace(2, false).GetFrames()
                    .Select(frame => frame.GetMethod())
                    .Where(method => method?.DeclaringType is { } type && type.Namespace?.StartsWith("System.Windows.Threading", StringComparison.Ordinal) != true)
                    .Take(8)
                    .Select(method => $"{method!.DeclaringType!.Name}.{method.Name}"));
            }
        };
        dispatcher.Hooks.OperationPosted += countPosted;
        var clock = Stopwatch.StartNew();
        try
        {
            var idle = dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
            if (await Task.WhenAny(idle, Task.Delay(StepTimeout)).ConfigureAwait(true) != idle)
            {
                var seconds = clock.Elapsed.TotalSeconds;
                var top = string.Join(", ", posted.OrderByDescending(pair => pair.Value).Take(4).Select(pair => $"{pair.Key} {pair.Value / seconds:0}/s"));
                var from = string.Join(" | ", posted.OrderByDescending(pair => pair.Value).Take(4)
                    .Where(pair => postedFrom.ContainsKey(pair.Key)).Select(pair => $"{pair.Key}: {postedFrom[pair.Key]}"));
                var problem = $"the window did not go idle in {StepTimeout.TotalSeconds:0} s ({layoutPasses / seconds:0} layout passes/s; busy: {viewModel?.IsBusy}; posted: {top}; posted from: {from}; last scroll changes: {string.Join(" ", MainWindow.RecentScrollChanges)})";
                Console.WriteLine($"WARNING: {problem}");
                return problem;
            }
        }
        finally
        {
            dispatcher.Hooks.OperationPosted -= countPosted;
            if (window is not null)
            {
                window.LayoutUpdated -= countLayout;
            }
        }

        if (viewModel is not null && !await WaitUntilAsync(() => !viewModel.IsBusy, StepTimeout).ConfigureAwait(true))
        {
            return $"Pearl stayed busy for {StepTimeout.TotalSeconds:0} s";
        }

        return null;
    }

    /// <summary>
    /// T94: what a person sees while a folder is walked, every 250 ms: rows in the catalog, the item count of the grid
    /// and the walk's own line ("N files checked · M added"). Reads the catalog read-only. T95: once the grid shows items it
    /// is scrolled three screens down, as a person would look further; then, every sample: how often the grid was loaded
    /// again from the top, whether the first photo on screen moved by itself, and when the tiles on screen had pictures.
    /// </summary>
    private sealed class WalkSampler(PearlPhotos.Core.LibraryPaths paths, LibraryShellViewModel viewModel, MainWindow window, Stopwatch clock)
    {
        private readonly List<(TimeSpan At, long Rows, long Grid, string Status)> samples = [];
        private readonly List<string> firstVisibleTrace = [];
        private readonly int reloadsAtStart = viewModel.FullCatalogReloads;
        private TimeSpan? scrolledAt;
        private TimeSpan? firstScreenReadyAt;
        private TimeSpan? scrolledScreenReadyAt;
        private (string AssetId, double Top)? lastFirstVisible;
        private int firstVisibleMoves;
        private int pushedAlongItsRow;
        private int firstVisibleSamples;
        private double largestMove;

        public async Task SampleAsync()
        {
            // As a person sees it: after the layout pass (a frame is never drawn between a change of the rows and the photo
            // put back on its pixel).
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var stats = window.GetGridVisualStats();
            if (stats.ViewportReady)
            {
                firstScreenReadyAt ??= clock.Elapsed;
                if (scrolledAt is not null)
                {
                    scrolledScreenReadyAt ??= clock.Elapsed;
                }
            }

            if (scrolledAt is null && clock.Elapsed > TimeSpan.FromSeconds(3) && stats.RealizedTiles > 0)
            {
                var scroller = window.PerformanceScroller;
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset + scroller.ViewportHeight * 3);
                scrolledAt = clock.Elapsed;
                lastFirstVisible = null;
            }
            else if (scrolledAt is { } at && clock.Elapsed - at > TimeSpan.FromSeconds(1) && window.PerformanceFirstVisible is { } now)
            {
                // Nobody scrolls from here on: the first photo on screen should stay exactly where it is.
                if (lastFirstVisible is { } before)
                {
                    firstVisibleSamples++;
                    var moved = !string.Equals(before.AssetId, now.AssetId, StringComparison.Ordinal) ? double.PositiveInfinity : Math.Abs(now.Top - before.Top);
                    if (double.IsInfinity(moved) && Math.Abs(now.Top - before.Top) <= 1 && window.PerformanceTopOf(before.AssetId) is { } stillAt && Math.Abs(stillAt - before.Top) <= 1)
                    {
                        // The row stayed on its pixel; a newer photo of the same day came in before this one in that row.
                        pushedAlongItsRow++;
                    }
                    else if (moved > 1)
                    {
                        firstVisibleMoves++;
                        largestMove = Math.Max(largestMove, moved);
                    }
                }

                lastFirstVisible = now;
                firstVisibleTrace.Add(string.Create(CultureInfo.InvariantCulture, $"{clock.Elapsed.TotalSeconds:0.00}\t{now.AssetId}\t{now.Top:0.0}\t{viewModel.FullCatalogReloads}\t{viewModel.CatalogLoadVersion}"));
            }

            long rows;
            try
            {
                rows = await Task.Run(() =>
                {
                    using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={paths.DatabaseFile};Mode=ReadOnly;Pooling=False");
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = "SELECT COUNT(*) FROM assets;";
                    return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                }).ConfigureAwait(true);
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                rows = samples.Count > 0 ? samples[^1].Rows : 0;
            }

            samples.Add((clock.Elapsed, rows, viewModel.PhotoTimelineTotalCount, viewModel.LibraryIndexingStatus ?? ""));
        }

        public void Report(PerformanceRunReport report, string? reportPath)
        {
            if (samples.Count == 0)
            {
                return;
            }

            var total = samples[^1].Rows;
            TimeSpan? First(Func<(TimeSpan At, long Rows, long Grid, string Status), bool> condition)
            {
                foreach (var sample in samples)
                {
                    if (condition(sample))
                    {
                        return sample.At;
                    }
                }

                return null;
            }

            void Add(string name, TimeSpan? at) => report.Milestone(name, at ?? clock.Elapsed, at is null ? "not reached" : null);
            Add("Walk: first rows in the catalog", First(sample => sample.Rows > 0));
            Add("Walk: rows in the catalog for 50 %", First(sample => total > 0 && sample.Rows * 2 >= total));
            Add("Walk: all rows in the catalog", First(sample => total > 0 && sample.Rows >= total));
            Add("Walk: the grid shows items", First(sample => sample.Grid > 0));
            var grew = samples.Select(sample => sample.Grid).Distinct().Count();
            report.Milestone("Walk: rows written", clock.Elapsed, $"{total:N0} rows; the grid count took {grew:N0} different values while the walk ran");
            Add("Walk: every tile of the first screen has its picture", firstScreenReadyAt);
            Add("Walk: scrolled 3 screens down, every tile there has its picture", scrolledScreenReadyAt);
            report.Milestone("Walk: the grid loaded again from the top", clock.Elapsed, $"{viewModel.FullCatalogReloads - reloadsAtStart} times");
            report.Milestone(
                "Walk: the first photo on screen moved by itself",
                clock.Elapsed,
                firstVisibleSamples == 0
                    ? "not measured (the grid was not on screen after the scroll)"
                    : $"{firstVisibleMoves} times in {firstVisibleSamples} samples{(firstVisibleMoves > 0 ? (double.IsInfinity(largestMove) ? "; another photo took its place" : $"; up to {largestMove:0} px") : "")}"
                      + $"; the row stayed but a new photo of its day came in before it {pushedAlongItsRow} times");
            if (reportPath is not null)
            {
                var lines = new List<string> { "seconds	rows	grid	status" };
                lines.AddRange(samples.Select(sample => string.Create(CultureInfo.InvariantCulture, $"{sample.At.TotalSeconds:0.00}	{sample.Rows}	{sample.Grid}	{sample.Status}")));
                File.WriteAllLines(Path.ChangeExtension(reportPath, ".walk.tsv"), lines);
                File.WriteAllLines(Path.ChangeExtension(reportPath, ".first-visible.tsv"), firstVisibleTrace.Prepend("seconds\tfirst photo\ttop\tfull reloads\tgrid loads"));
            }
        }
    }

    /// <summary>The method behind a dispatcher operation (WPF keeps it private), for the diagnostics above.</summary>
    private static string DescribeOperation(DispatcherOperation operation)
    {
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var method = typeof(DispatcherOperation).GetField("_method", Private)?.GetValue(operation) as Delegate;
        var argument = typeof(DispatcherOperation).GetField("_args", Private)?.GetValue(operation);
        // An awaited continuation is posted as a callback whose argument is the state machine: name that.
        var state = argument switch
        {
            null => null,
            Delegate callback => $"{callback.Method.DeclaringType?.FullName}.{callback.Method.Name}",
            _ => argument.GetType().FullName
        };
        return method is null ? "?" : $"{method.Method.DeclaringType?.Name}.{method.Method.Name}" + (state is null ? "" : $" [{state}]");
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(15).ConfigureAwait(true);
        }

        return true;
    }

    private static void Execute(ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(value => value).ToList();
        return sorted[sorted.Count / 2];
    }

    private sealed class PerformanceRunReport(string machine, int cpus, string os)
    {
        private readonly List<(string Name, double Ms, string? Note)> milestones = [];
        private readonly List<string> memory = [];

        public List<PerformanceSegment> Segments { get; } = [];

        public int RenderTier { get; set; }

        public void Milestone(string name, TimeSpan elapsed, string? note = null)
        {
            milestones.Add((name, elapsed.TotalMilliseconds, note));
            Console.WriteLine($"{name}: {elapsed.TotalMilliseconds:0} ms {note}");
        }

        public void Memory(string label, MainWindow window)
        {
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            var stats = window.GetGridVisualStats();
            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"| {label} | {process.WorkingSet64 / 1048576d:0} | {process.PrivateMemorySize64 / 1048576d:0} | {GC.GetTotalMemory(false) / 1048576d:0} | {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} | {process.HandleCount} | {process.Threads.Count} | {stats.RealizedTiles} | {stats.LoadedImages} | {stats.VisualElements} |");
            memory.Add(line);
            Console.WriteLine(line);
        }

        public void Write(string path, string? library)
        {
            var text = new StringBuilder();
            text.AppendLine("# Pearl Photos performance run");
            text.AppendLine();
            text.AppendLine($"- Machine: {machine}, {cpus} logical CPUs, {os}; WPF render tier {RenderTier} (0 = software rendering, 2 = full GPU)");
            text.AppendLine($"- Library: {(library is null ? "(last used)" : Path.GetFileName(library.TrimEnd('\\', '/')))}");
            text.AppendLine("- Frame times come from CompositionTarget.Rendering; input latency is how long the UI thread takes to run an input-priority callback (a stall is > 50 ms).");
            text.AppendLine();
            text.AppendLine("## Milestones");
            text.AppendLine();
            text.AppendLine("| Milestone | ms | Note |");
            text.AppendLine("|---|---|---|");
            foreach (var (name, ms, note) in milestones)
            {
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {ms:0} | {note} |"));
            }

            text.AppendLine();
            text.AppendLine("## Interactions");
            text.AppendLine();
            text.AppendLine("| Step | Elapsed ms | Frames | Frame p50 / p95 / p99 / max ms | Frames > 33 / > 50 ms | UI stalls > 50 ms | Input latency p95 / max ms | DB connections | Catalog queries (ms) | Decodes | GC 0/1/2 | Note |");
            text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
            foreach (var s in Segments)
            {
                text.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"| {s.Name} | {s.ElapsedMs:0} | {s.Frames} | {s.FrameP50Ms:0.0} / {s.FrameP95Ms:0.0} / {s.FrameP99Ms:0.0} / {s.FrameMaxMs:0} | {s.FramesOver33Ms} / {s.FramesOver50Ms} | {s.UiStallsOver50Ms} | {s.InputLatencyP95Ms:0} / {s.InputLatencyMaxMs:0} | {s.Counters.DbConnectionsOpened} | {s.Counters.CatalogQueries} ({s.Counters.CatalogQueryTotalMs:0}) | {s.Counters.ThumbnailDecodes} | {s.Counters.Gen0Collections}/{s.Counters.Gen1Collections}/{s.Counters.Gen2Collections} | {s.Note} |"));
            }

            text.AppendLine();
            text.AppendLine("## Memory and resources");
            text.AppendLine();
            text.AppendLine("| When | Working set MB | Private MB | Managed heap MB | GC 0/1/2 (cumulative) | Handles | Threads | Realized tiles | Loaded images | Visual elements |");
            text.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
            foreach (var line in memory)
            {
                text.AppendLine(line);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, text.ToString());
            File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonSerializer.Serialize(new { milestones = milestones.Select(item => new { item.Name, item.Ms, item.Note }), Segments, memory }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
