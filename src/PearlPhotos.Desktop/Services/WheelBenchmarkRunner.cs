using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ImageMagick;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>
/// Developer-only benchmark of the wheel animation (--wheel-benchmark, scripts/qa-wheel.ps1). Unlike the performance run,
/// which scrolls by setting the offset, it sends real wheel notches (routed mouse wheel events through the grid's own
/// handlers, timed by a 1 ms clock off the UI thread) and records every frame of the animation: the frame interval, what
/// the UI thread did in it (rows realized, thumbnails handed to tiles, layout and render, other dispatcher work, the
/// scroll handlers), garbage collections and allocations. Library: real full-size JPEGs made from the design-capture
/// samples (--wheel-benchmark-prepare), in a temporary folder only.
/// <para>Passes: cold (thumbnails on disk, none decoded in memory yet) and warm (the same notches over the same photos
/// again). Series: single notches, a slow series (150 ms apart, the animations overlap) and a fast series (40 ms apart),
/// down and up. The mouse pointer is not moved: the hover a pointer over the grid would cause is shown on the tile under
/// the middle of the view, as the mouse would (PhotoTile.ShowHoverState).</para>
/// </summary>
public static class WheelBenchmarkRunner
{
    /// <summary>The benchmark's work folder (the library's parent, under %TEMP%) carries this file.</summary>
    public const string MarkerName = ".pearl-wheel-benchmark";

    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    private static readonly WheelSeries[] Series =
    [
        new("Single notches down", 6, 650, 1),
        new("Slow series down (150 ms apart)", 10, 150, 1),
        new("Fast series down (40 ms apart)", 16, 40, 1),
        new("Fast series up (40 ms apart)", 16, 40, -1),
        new("Slow series up (150 ms apart)", 10, 150, -1),
        new("Single notches up", 6, 650, -1)
    ];

    /// <summary>The work folder when <paramref name="libraryPath"/> is a benchmark library in %TEMP%; otherwise null.</summary>
    public static string? TryGetWorkRoot(string? libraryPath)
    {
        if (string.IsNullOrWhiteSpace(libraryPath))
        {
            return null;
        }

        var library = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryPath));
        var workRoot = Path.GetDirectoryName(library);
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        return workRoot is not null
               && workRoot.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
               && File.Exists(Path.Combine(workRoot, MarkerName))
            ? workRoot
            : null;
    }

    /// <summary>
    /// Makes the library: <paramref name="options"/>.WheelBenchmarkPhotos full-size JPEGs (4032 × 3024, a quarter of them
    /// portrait) from the samples, over days of 1 to 40 photos, then indexes them and waits for every thumbnail.
    /// </summary>
    public static async Task<int> PrepareAsync(DesktopStartupOptions options)
    {
        if (TryGetWorkRoot(options.LibraryPath) is not { } workRoot || options.WheelBenchmarkSamples is not { } samplesRoot)
        {
            Console.WriteLine("Wheel benchmark: the library must be in a work folder under %TEMP% with a .pearl-wheel-benchmark file.");
            return 2;
        }

        var samples = Directory.EnumerateFiles(samplesRoot, "*.jpg", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (samples.Count == 0)
        {
            Console.WriteLine($"Wheel benchmark: no JPEG samples in {samplesRoot}.");
            return 2;
        }

        var photos = Path.Combine(workRoot, "Photos");
        var plan = PlanPhotos(options.WheelBenchmarkPhotos, photos);
        var clock = Stopwatch.StartNew();
        Parallel.ForEach(plan, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 2) }, item =>
        {
            if (!File.Exists(item.Path))
            {
                MakeFullSizePhoto(samples[item.Number % samples.Count], item.Path, item.Date, item.Number);
            }
        });
        var bytes = plan.Sum(item => new FileInfo(item.Path).Length);
        Console.WriteLine($"Wheel benchmark: {plan.Count} photos ({bytes / 1048576d:0} MB) in {clock.Elapsed.TotalSeconds:0} s.");

        var coordinator = new DesktopLibraryCoordinator();
        var viewModel = new LibraryShellViewModel(coordinator: coordinator) { EnableBackgroundWork = true };
        var window = new MainWindow { DataContext = viewModel, Width = 1200, Height = 800, ShowActivated = false, Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual };
        Application.Current.MainWindow = window;
        window.Show();
        await viewModel.StartAsync(options.LibraryPath).ConfigureAwait(true);
        var paths = LibraryPaths.FromRoot(options.LibraryPath!);
        clock.Restart();
        await coordinator.AddAndIndexLibraryFolderAsync(paths, photos).ConfigureAwait(true);
        for (var pass = 0; pass < 100 && await coordinator.RunBackgroundJobsAsync(paths, 500).ConfigureAwait(true) > 0; pass++)
        {
        }

        Console.WriteLine($"Wheel benchmark: indexed in {clock.Elapsed.TotalSeconds:0} s.");
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitUntilAsync(() => viewModel.PhotoTimelineTotalCount >= plan.Count, StepTimeout).ConfigureAwait(true);
        var done = await WaitUntilAsync(
            () => viewModel.GetThumbnailServiceStats() is { Queued: 0, Processing: 0 } stats && stats.Generated + stats.CacheHits >= plan.Count,
            TimeSpan.FromMinutes(20)).ConfigureAwait(true);
        var final = viewModel.GetThumbnailServiceStats();
        Console.WriteLine($"Wheel benchmark: thumbnails {(done ? "ready" : "NOT all ready")} in {clock.Elapsed.TotalSeconds:0} s ({final}).");
        await viewModel.ShutdownAsync().ConfigureAwait(true);
        window.Close();
        return done ? 0 : 1;
    }

    public static async Task<int> RunAsync(DesktopStartupOptions options)
    {
        if (TryGetWorkRoot(options.LibraryPath) is null)
        {
            Console.WriteLine("Wheel benchmark: the library must be in a work folder under %TEMP% with a .pearl-wheel-benchmark file.");
            return 2;
        }

        var (width, height) = options.WheelBenchmarkWindow ?? (1920, 1200);
        // As in the app: Library Health checks itself in the background after the library opens.
        var viewModel = new LibraryShellViewModel { EnableBackgroundWork = true, EnableHealthAutoCheck = true };
        var window = new MainWindow
        {
            DataContext = viewModel,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            ShowActivated = false
        };
        Application.Current.MainWindow = window;
        var rendered = new TaskCompletionSource();
        window.ContentRendered += (_, _) => rendered.TrySetResult();
        window.Show();
        await rendered.Task.WaitAsync(StepTimeout).ConfigureAwait(true);
        await viewModel.StartAsync(options.LibraryPath).ConfigureAwait(true);
        var version = viewModel.CatalogLoadVersion;
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitUntilAsync(() => viewModel.CatalogLoadVersion != version && !viewModel.IsBusy, StepTimeout).ConfigureAwait(true);
        await WaitUntilAsync(() => window.GetGridVisualStats().ViewportReady, StepTimeout).ConfigureAwait(true);
        var scroller = (SmoothScrollViewer)window.PerformanceScroller;
        var report = new StringBuilder();
        var allFrames = new List<object>();
        var summaries = new List<SeriesSummary>();
        var drags = new List<string>();
        Console.WriteLine($"Wheel benchmark: {viewModel.PhotoTimelineTotalCount} photos, {viewModel.PhotoGridRows.Count} rows, window {width} × {height}, wheel step {scroller.WheelStep:0} px.");

        using var recorder = new FrameRecorder(window, scroller);
        // PEARL_WHEEL_BENCHMARK_HEALTH=loop: quick health checks back to back for the whole run (the worst case of the
        // background check; the automatic one waits until the grid is idle).
        using var healthLoopStop = new CancellationTokenSource();
        var healthChecks = 0;
        var healthLoop = Environment.GetEnvironmentVariable("PEARL_WHEEL_BENCHMARK_HEALTH") == "loop" && viewModel.LibraryHealthMonitor is { } monitor
            ? Task.Run(async () =>
            {
                while (!healthLoopStop.IsCancellationRequested)
                {
                    if (await monitor.CheckAsync(PearlPhotos.Import.HealthCheckDepth.Quick).ConfigureAwait(false) is not null)
                    {
                        Interlocked.Increment(ref healthChecks);
                    }
                    else
                    {
                        await Task.Delay(100).ConfigureAwait(false);
                    }
                }
            })
            : Task.CompletedTask;
        FrameProfiler.Enabled = true;
        try
        {
            var start = (long)(viewModel.PhotoTimelineTotalCount * 0.3);

            // A flick (a free-spinning wheel) right after a jump, into the end of the one page loaded there: the glide
            // must not wait at that end and go on when the next page comes (a move after it seemed to stop).
            var only = Environment.GetEnvironmentVariable("PEARL_WHEEL_BENCHMARK_ONLY");
            if (only != "drags")
            {
                window.PerformanceJumpToIndex((long)(viewModel.PhotoTimelineTotalCount * 0.75));
                await SettleAsync(window, viewModel).ConfigureAwait(true);
                var frames = await RunSeriesAsync(window, scroller, recorder, EdgeFlick).ConfigureAwait(true);
                var summary = SeriesSummary.From("edge", EdgeFlick.Name, frames) with { MaxEndJump = recorder.TakeEndJump() };
                summaries.Add(summary);
                allFrames.Add(new { pass = "edge", series = EdgeFlick.Name, frames });
                Console.WriteLine(summary.ToConsole());
            }

            foreach (var pass in only is "edge" or "drags" ? [] : new[] { "cold", "warm" })
            {
                window.PerformanceJumpToIndex(start);
                await SettleAsync(window, viewModel).ConfigureAwait(true);
                // PEARL_WHEEL_BENCHMARK_QUICK=1 (trying things out): two series only.
                var quick = Environment.GetEnvironmentVariable("PEARL_WHEEL_BENCHMARK_QUICK") == "1";
                foreach (var series in quick ? Series.Where(item => item.Name.StartsWith("Single notches down", StringComparison.Ordinal) || item.Name.StartsWith("Fast series down", StringComparison.Ordinal)) : Series)
                {
                    var frames = await RunSeriesAsync(window, scroller, recorder, series).ConfigureAwait(true);
                    var summary = SeriesSummary.From(pass, series.Name, frames) with { MaxEndJump = recorder.TakeEndJump() };
                    summaries.Add(summary);
                    allFrames.Add(new { pass, series = series.Name, frames });
                    Console.WriteLine(summary.ToConsole());
                    await SettleAsync(window, viewModel).ConfigureAwait(true);
                }
            }

            if (Environment.GetEnvironmentVariable("PEARL_WHEEL_BENCHMARK_QUICK") != "1" && only is not ("edge" or "drags"))
            {
                window.PerformanceJumpToIndex(start);
                await SettleAsync(window, viewModel).ConfigureAwait(true);
                var frames = await RunSeriesAsync(window, scroller, recorder, LongScroll).ConfigureAwait(true);
                var summary = SeriesSummary.From("long", LongScroll.Name, frames) with { MaxEndJump = recorder.TakeEndJump() };
                summaries.Add(summary);
                allFrames.Add(new { pass = "long", series = LongScroll.Name, frames });
                Console.WriteLine(summary.ToConsole());
            }

            if (Environment.GetEnvironmentVariable("PEARL_WHEEL_BENCHMARK_QUICK") != "1" && only != "edge")
            {
                drags = await MeasureScrubberDragsAsync(window, viewModel, scroller, recorder, start).ConfigureAwait(true);
            }

            if (options.WheelBenchmarkVideo is { } video)
            {
                await RecordVideoAsync(window, viewModel, scroller, video.Ffmpeg, video.Output, start).ConfigureAwait(true);
            }
        }
        finally
        {
            FrameProfiler.Enabled = false;
            healthLoopStop.Cancel();
            await healthLoop.ConfigureAwait(true);
        }

        Console.WriteLine($"Wheel benchmark: library health checks during the run: {healthChecks} (loop), automatic check {(viewModel.LibraryHealth.LastCheckedAtUtc is null ? "not run" : "ran")}.");
        var path = options.PerformanceReport ?? Path.Combine(Path.GetTempPath(), "pearl-wheel-benchmark.md");
        Write(path, viewModel, window, scroller, summaries, allFrames, recorder.FramePeriodMs, recorder.Allocations, drags);
        Console.WriteLine($"Wheel benchmark report written: {path}");
        await viewModel.ShutdownAsync().ConfigureAwait(true);
        window.Close();
        return 0;
    }

    private static async Task<List<FrameRecord>> RunSeriesAsync(MainWindow window, SmoothScrollViewer scroller, FrameRecorder recorder, WheelSeries series)
    {
        recorder.Begin();
        var sent = 0;
        using var clock = new WheelClock(window.Dispatcher, () =>
        {
            var direction = series.FlipEvery > 0 && sent / series.FlipEvery % 2 == 1 ? -series.Direction : series.Direction;
            sent++;
            RaiseWheel(scroller, -direction * SmoothScrollViewer.NotchDelta, recorder);
        });
        await clock.RunAsync(series.Notches, series.IntervalMs).ConfigureAwait(true);
        // Until the motion is over and the content has rested 400 ms (the last end check).
        await WaitUntilAsync(() => !scroller.IsAnimating, TimeSpan.FromSeconds(10)).ConfigureAwait(true);
        await Task.Delay(520).ConfigureAwait(true);
        return recorder.End();
    }

    /// <summary>A wheel notch through the routed events, as the mouse sends it: preview, then the wheel event, on the tile under the middle of the view.</summary>
    private static void RaiseWheel(SmoothScrollViewer scroller, int delta, FrameRecorder recorder)
    {
        recorder.Notch();
        var target = scroller.InputHitTest(new Point(scroller.ActualWidth / 2, scroller.ActualHeight / 2)) as UIElement ?? scroller;
        var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
        target.RaiseEvent(preview);
        if (preview.Handled)
        {
            return;
        }

        target.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = Mouse.MouseWheelEvent });
    }

    /// <summary>
    /// Waits until the grid is still and its thumbnails are shown, then collects the garbage the waiting made (the walks
    /// of the visual tree), so a series starts as after any pause and its collections are its own.
    /// </summary>
    private static async Task SettleAsync(MainWindow window, LibraryShellViewModel viewModel)
    {
        await Task.Delay(300).ConfigureAwait(true);
        await WaitUntilAsync(() => !window.IsTimelineNavigationPending && !viewModel.IsCatalogWindowLoading && !viewModel.IsBusy, StepTimeout).ConfigureAwait(true);
        var deadline = DateTime.UtcNow + StepTimeout;
        while (!window.GetGridVisualStats().ViewportReady && DateTime.UtcNow < deadline)
        {
            await Task.Delay(150).ConfigureAwait(true);
        }

        await Task.Delay(900).ConfigureAwait(true);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// A screen recording at real speed (ffmpeg, the window's area on screen): single notches, a fast series, a slow
    /// drag of the year scrubber and a fast one. The window is kept on top while it records (not activated).
    /// </summary>
    private static async Task RecordVideoAsync(MainWindow window, LibraryShellViewModel viewModel, SmoothScrollViewer scroller, string ffmpeg, string output, long start)
    {
        window.PerformanceJumpToIndex(start);
        await SettleAsync(window, viewModel).ConfigureAwait(true);
        window.Topmost = true;
        await Task.Delay(500).ConfigureAwait(true);
        var dpi = VisualTreeHelper.GetDpi(window);
        var origin = scroller.PointToScreen(new Point(0, 0));
        var size = new Size(scroller.ActualWidth * dpi.DpiScaleX + (window.YearScrubber.ActualWidth * dpi.DpiScaleX), scroller.ActualHeight * dpi.DpiScaleY);
        var w = (int)size.Width / 2 * 2;
        var h = (int)size.Height / 2 * 2;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-y", "-hide_banner", "-loglevel", "error", "-f", "gdigrab", "-framerate", "60", "-draw_mouse", "0",
                     "-offset_x", $"{(int)origin.X}", "-offset_y", $"{(int)origin.Y}", "-video_size", $"{w}x{h}", "-i", "desktop",
                     "-vf", "scale=iw/2:-2", "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", output
                 })
        {
            info.ArgumentList.Add(argument);
        }

        using var recorder = Process.Start(info)!;
        var errors = recorder.StandardError.ReadToEndAsync();
        await Task.Delay(1200).ConfigureAwait(true);
        var noop = new FrameRecorder(window, scroller);
        using (noop)
        {
            foreach (var series in new[] { new WheelSeries("singles", 5, 500, 1), new WheelSeries("fast", 14, 45, 1), new WheelSeries("slow up", 8, 160, -1) })
            {
                using var clock = new WheelClock(window.Dispatcher, () => RaiseWheel(scroller, -series.Direction * SmoothScrollViewer.NotchDelta, noop));
                await clock.RunAsync(series.Notches, series.IntervalMs).ConfigureAwait(true);
                await WaitUntilAsync(() => !scroller.IsAnimating, TimeSpan.FromSeconds(10)).ConfigureAwait(true);
                await Task.Delay(700).ConfigureAwait(true);
            }
        }

        // The scrubber: a drag over it, then the hand goes left into the ×¼ band and the ×1/12 band (finer and finer), back
        // over the scrubber, and lets go (the grid finishes its glide, the capsule with it).
        await ScrubberDragAsync(window, [(80, 0.8, 10), (0, 0.4, -110), (60, 1.0, -110), (0, 0.4, -320), (60, 1.2, -320), (0, 0.4, 10), (-60, 0.6, 10)]).ConfigureAwait(true);
        await Task.Delay(1200).ConfigureAwait(true);
        window.Topmost = false;
        try
        {
            // ffmpeg stops on "q"; it may have stopped already (the screen locked or turned off): then say why.
            recorder.StandardInput.Write('q');
            recorder.StandardInput.Flush();
            await recorder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            Console.WriteLine($"Wheel benchmark video: {output}");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            Console.WriteLine($"Wheel benchmark video FAILED ({ex.Message}): {(errors.IsCompleted ? errors.Result.Trim() : "ffmpeg still running")}");
        }
    }

    /// <summary>
    /// Drags of the scrubber's capsule: over the scrubber (×1) slowly and fast, and slowly in the ×¼ and ×1/12 bands left
    /// of it, each from the same place and let go as the mouse stops: how far the grid moved against what the gain asks
    /// for, its largest step in one frame, how far the drawn capsule ever was from the grid's place on the track (every
    /// frame, also while the grid finishes after the release), frames where the capsule moved and the grid did not,
    /// frames where the grid went back, and how long the grid took to rest after the last move.
    /// </summary>
    private static async Task<List<string>> MeasureScrubberDragsAsync(MainWindow window, LibraryShellViewModel viewModel, SmoothScrollViewer scroller, FrameRecorder recorder, long start)
    {
        var rows = new List<string>();
        foreach (var (name, pixels, seconds, x) in new[] { ("×1, slow", 30d, 1.0, 10d), ("×1, fast", 260d, 0.35, 10d), ("×¼ band, slow", 30d, 1.0, -110d), ("×1/12 band, slow", 30d, 1.0, -320d) })
        {
            window.PerformanceJumpToIndex(start);
            await SettleAsync(window, viewModel).ConfigureAwait(true);
            var scrubber = window.YearScrubber;
            var track = Math.Max(1, scrubber.ActualHeight - (2 * PearlYearScrubber.TrackInset));
            var last = Math.Max(1, viewModel.PhotoTimelineTotalCount - 1);
            // Grid pixels per catalog position, on average over what is loaded.
            var gpp = window.PhotoRowsPanel?.Geometry is { Height: > 0 } geometry && viewModel.CatalogLoadedCount > 0 ? geometry.Height / viewModel.CatalogLoadedCount : 40;
            var askedPx = pixels * PearlYearScrubber.GainFor(-x) / track * last * gpp;
            // Each frame: the grid's catalog position (pages loading above shift the offset, not the position) and the drawn capsule.
            var samples = new List<(double Position, double Capsule)> { (window.PerformanceCatalogPosition, scrubber.DrawnThumbCenter) };
            void Sample(object? sender, EventArgs e) => samples.Add((window.PerformanceCatalogPosition, scrubber.DrawnThumbCenter));
            recorder.Begin();
            recorder.Notch();
            CompositionTarget.Rendering += Sample;
            var restMs = 0d;
            try
            {
                // Over the band first (no movement), then the movement, then let go at once.
                await ScrubberDragAsync(window, [(0, 0.1, x), (pixels, seconds, x)]).ConfigureAwait(true);
                var still = Stopwatch.StartNew();
                await WaitUntilAsync(() => !scroller.IsAnimating, TimeSpan.FromSeconds(5)).ConfigureAwait(true);
                restMs = still.Elapsed.TotalMilliseconds;
                await Task.Delay(200).ConfigureAwait(true);
            }
            finally
            {
                CompositionTarget.Rendering -= Sample;
            }

            var frames = recorder.End();
            var moved = (samples[^1].Position - samples[0].Position) * gpp;
            var steps = samples.Zip(samples.Skip(1), (a, b) => (b.Position - a.Position) * gpp).ToList();
            var largest = steps.Select(Math.Abs).DefaultIfEmpty(0).Max();
            // Back: on screen, a tile moving down (the content going against the drag) by a device pixel or more.
            var screen = frames.Zip(frames.Skip(1), (a, b) => b.TileY - a.TileY).Where(step => !double.IsNaN(step)).ToList();
            var back = screen.Count(step => step >= 1);
            // The capsule's centre for the grid's position, against where it is drawn (track px; drawn to the whole pixel).
            var apart = samples.Select(sample => Math.Abs(sample.Capsule - (PearlYearScrubber.TrackInset + (Math.Clamp(sample.Position / last, 0, 1) * track)))).Max();
            var alone = samples.Zip(samples.Skip(1), (a, b) => Math.Abs(b.Capsule - a.Capsule) >= 1 && Math.Abs(b.Position - a.Position) < 1e-9).Count(value => value);
            rows.Add(string.Create(CultureInfo.InvariantCulture, $"| {name} | {pixels:0} px in {seconds * 1000:0} ms, {(x < 0 ? -x : 0):0} px left of the scrubber | {moved:0} | {askedPx:0} | {largest:0.0} | {back} | {apart:0.0} px | {alone} | {restMs:0} ms |"));
            Console.WriteLine($"Scrubber drag {name}: grid {moved:0} px (asked {askedPx:0}), largest frame step {largest:0.0} px, back {back} (largest {screen.DefaultIfEmpty(0).Max():0.0} px on screen), capsule off the grid {apart:0.0} px, capsule alone {alone}, rest {restMs:0} ms after letting go");
        }

        return rows;
    }

    /// <summary>
    /// Drags the scrubber's capsule as the mouse would (one move per 8 ms, a 125 Hz mouse, captured: also far left of it):
    /// each leg moves the hand by Dy over Seconds while it is X px from the scrubber's left edge (negative: left of it);
    /// then lets go.
    /// </summary>
    internal static async Task ScrubberDragAsync(MainWindow window, IReadOnlyList<(double Dy, double Seconds, double X)> legs)
    {
        var scrubber = window.YearScrubber;
        var y = scrubber.ThumbCenter;
        scrubber.BeginDragAt(y);
        var clock = Stopwatch.StartNew();
        var x = 10d;
        WheelClock.HighResolution(true);
        try
        {
            foreach (var (dy, seconds, toX) in legs)
            {
                var fromY = y;
                var fromX = x;
                var startMs = clock.Elapsed.TotalMilliseconds;
                while (clock.Elapsed.TotalMilliseconds - startMs < seconds * 1000)
                {
                    await Task.Delay(8).ConfigureAwait(true);
                    var t = Math.Min(1, (clock.Elapsed.TotalMilliseconds - startMs) / (seconds * 1000));
                    y = fromY + (dy * t);
                    x = fromX + ((toX - fromX) * Math.Min(1, t * 3));
                    scrubber.DragMoveTo(y, x);
                }
            }
        }
        finally
        {
            WheelClock.HighResolution(false);
        }

        scrubber.EndDrag();
    }

    private static List<(string Path, DateTime Date, int Number)> PlanPhotos(int count, string root)
    {
        var plan = new List<(string, DateTime, int)>(count);
        var day = new DateTime(2026, 9, 30, 0, 0, 0, DateTimeKind.Local);
        var number = 0;
        var seed = 7;
        while (number < count)
        {
            seed = (seed * 1103515245 + 12345) & 0x7fffffff;
            var perDay = Math.Min(count - number, 1 + (seed % 40));
            for (var index = 0; index < perDay; index++, number++)
            {
                var date = day.AddHours(19).AddMinutes(-index * 11);
                plan.Add((Path.Combine(root, $"{day:yyyy-MM}", $"IMG_{number:0000}.JPG"), date, number));
            }

            day = day.AddDays(-(1 + (seed % 3)));
        }

        return plan;
    }

    /// <summary>A 4032 × 3024 (or 3024 × 4032) JPEG of a sample, its own crop and colours, dated by its file times.</summary>
    private static void MakeFullSizePhoto(string sample, string target, DateTime date, int number)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var portrait = number % 4 == 3;
        using (var image = new MagickImage(sample))
        {
            image.AutoOrient();
            image.Strip();
            var aspect = portrait ? 3d / 4d : 4d / 3d;
            var cropWidth = (uint)Math.Min(image.Width, image.Height * aspect * (0.7 + (number % 7) * 0.04));
            var cropHeight = (uint)Math.Min(image.Height, cropWidth / aspect);
            var x = (int)((image.Width - cropWidth) * ((number * 37) % 100) / 100d);
            var y = (int)((image.Height - cropHeight) * ((number * 53) % 100) / 100d);
            image.Crop(new MagickGeometry(x, y, cropWidth, cropHeight));
            image.ResetPage();
            image.Resize(new MagickGeometry(portrait ? 3024u : 4032u, portrait ? 4032u : 3024u) { IgnoreAspectRatio = true });
            image.Modulate(new Percentage(88 + (number % 25)), new Percentage(80 + ((number * 7) % 45)), new Percentage(85 + ((number * 13) % 31)));
            image.Quality = 88;
            image.Write(target, MagickFormat.Jpeg);
        }

        File.SetCreationTime(target, date);
        File.SetLastWriteTime(target, date);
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

    private static void Write(string path, LibraryShellViewModel viewModel, MainWindow window, SmoothScrollViewer scroller, List<SeriesSummary> summaries, List<object> frames, double framePeriod, IReadOnlyDictionary<(bool Ui, string Type), long> allocations, List<string> drags)
    {
        var text = new StringBuilder();
        text.AppendLine("# Pearl Photos wheel benchmark");
        text.AppendLine();
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- Machine: {Environment.MachineName}, {Environment.ProcessorCount} logical CPUs, {RuntimeInformation.OSDescription}; WPF render tier {RenderCapability.Tier >> 16}; frame period {framePeriod:0.00} ms ({1000 / Math.Max(1, framePeriod):0} Hz)"));
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- Library: {viewModel.PhotoTimelineTotalCount:N0} full-size JPEGs (4032 × 3024), {viewModel.PhotoGridRows.Count:N0} rows; window {window.ActualWidth:0} × {window.ActualHeight:0}; wheel step {scroller.WheelStep:0} px; build {(typeof(WheelBenchmarkRunner).Assembly.GetName().Version)}"));
        text.AppendLine("- Frames: every CompositionTarget.Rendering (one per frame) while the wheel animation runs. Interval = time since the previous frame; a frame over the period means a missed frame.");
        text.AppendLine("- Cold: thumbnails generated on disk, none decoded in memory yet (the first pass over these photos). Warm: the same notches over the same photos again.");
        text.AppendLine();
        text.AppendLine("## Frame times during the wheel animation");
        text.AppendLine();
        text.AppendLine("| Pass | Series | Frames | p50 / p95 / p99 / max ms | > 16.7 / > 25 / > 33 ms | Missed frames | UI work p95 / max ms | Rows realized | Thumbnails set | GC 0/1/2 (pause) | Alloc KB/frame | Notch → first frame p95 / max ms | Speed jitter p50 / p95 % | Moved after the motion ended, max px | Moved on after a pause without a notch, max px | Landing step over the step before, max px | Reversed / jumped frames |");
        text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var group in summaries.GroupBy(summary => summary.Pass))
        {
            foreach (var summary in group)
            {
                text.AppendLine(summary.ToRow(framePeriod));
            }

            text.AppendLine(SeriesSummary.Merge(group.Key, $"**All {group.Key}**", group).ToRow(framePeriod));
        }

        text.AppendLine();
        text.AppendLine("## The most expensive frames");
        text.AppendLine();
        text.AppendLine("| Pass | Series | Frame | Interval ms | UI work ms | What ran |");
        text.AppendLine("|---|---|---|---|---|---|");
        foreach (var (summary, frame) in summaries
                     .SelectMany(summary => summary.Frames.Select(frame => (summary, frame)))
                     .OrderByDescending(item => item.frame.IntervalMs)
                     .Take(25))
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| {summary.Pass} | {summary.Series} | {frame.Index} | {frame.IntervalMs:0.0} | {frame.UiWorkMs:0.0} | {frame.Causes()} |"));
        }

        if (drags.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("## Dragging the year scrubber (a 125 Hz mouse, one move every 8 ms)");
            text.AppendLine();
            text.AppendLine("| Drag | Hand | Grid moved px | Asked (proportion × gain) px | Largest step of the grid in one frame px | Frames the grid went back | Capsule off the grid's place, max | Capsule moved, grid did not (frames) | Let go → grid at rest |");
            text.AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var row in drags)
            {
                text.AppendLine(row);
            }
        }

        text.AppendLine();
        text.AppendLine("## Allocations (sampled every ~100 KB, whole run)");
        text.AppendLine();
        text.AppendLine("| Thread | Type | MB |");
        text.AppendLine("|---|---|---|");
        foreach (var ((ui, type), bytes) in allocations.OrderByDescending(item => item.Value).Take(25))
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| {(ui ? "UI" : "other")} | {type} | {bytes / 1048576d:0.0} |"));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, text.ToString());
        File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonSerializer.Serialize(new { framePeriod, summaries = summaries.Select(summary => summary with { Frames = [] }), frames }, new JsonSerializerOptions { WriteIndented = false, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
    }

    private sealed record WheelSeries(string Name, int Notches, int IntervalMs, int Direction, int FlipEvery = 0);

    /// <summary>A free-spinning wheel right after a jump: 70 notches 20 ms apart, into the end of the page loaded there.</summary>
    private static readonly WheelSeries EdgeFlick = new("Flick into the end of a fresh page (70 notches 20 ms apart)", 70, 20, 1);

    /// <summary>A long scroll without a pause (its collections are real): a notch every 70 ms for 20 s, turning every 4 s.</summary>
    private static readonly WheelSeries LongScroll = new("Long scroll 20 s (a notch every 70 ms, turning every 4 s)", 285, 70, 1, 57);

    /// <summary>Posts the notches at their times (a 1 ms timer off the UI thread, as the mouse would, not on frame boundaries).</summary>
    private sealed class WheelClock(Dispatcher dispatcher, Action notch) : IDisposable
    {
        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint period);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint period);

        /// <summary>A 1 ms system timer while the benchmark moves the mouse itself (Task.Delay(8) is 8 ms, not 16).</summary>
        public static void HighResolution(bool on)
        {
            if (on)
            {
                timeBeginPeriod(1);
            }
            else
            {
                timeEndPeriod(1);
            }
        }

        public Task RunAsync(int notches, int intervalMs)
        {
            var done = new TaskCompletionSource();
            var thread = new Thread(() =>
            {
                timeBeginPeriod(1);
                try
                {
                    var clock = Stopwatch.StartNew();
                    for (var index = 0; index < notches; index++)
                    {
                        while (clock.Elapsed.TotalMilliseconds < index * intervalMs)
                        {
                            Thread.Sleep(1);
                        }

                        dispatcher.BeginInvoke(DispatcherPriority.Input, notch);
                    }
                }
                finally
                {
                    timeEndPeriod(1);
                    done.TrySetResult();
                }
            })
            { IsBackground = true, Name = "Pearl wheel benchmark clock", Priority = ThreadPriority.AboveNormal };
            thread.Start();
            return done.Task;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>The reasons of the garbage collections since the last call (runtime GC events: allocation, induced, low memory…).</summary>
    private sealed class GcReasonListener : System.Diagnostics.Tracing.EventListener
    {
        private static readonly string[] Names = ["alloc", "induced", "low memory", "empty", "alloc LOH", "out of space", "out of space LOH", "induced (not forced)", "internal", "induced low memory", "induced compacting", "low memory (host)", "PM full", "BGC stepping"];
        private readonly object gate = new();
        private readonly List<string> seen = [];

        public string? Take()
        {
            lock (gate)
            {
                if (seen.Count == 0)
                {
                    return null;
                }

                var text = string.Join(", ", seen);
                seen.Clear();
                return text;
            }
        }

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
            {
                // Verbose: also the allocation ticks (one about every 100 KB allocated, with the type), a sampling profile.
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose, (System.Diagnostics.Tracing.EventKeywords)1);
            }
        }

        /// <summary>The UI thread (its allocations are counted apart).</summary>
        public long UiThreadId { get; set; }

        public Dictionary<(bool Ui, string Type), long> Allocations { get; } = [];

        /// <summary>Allocations are counted only while a series runs (not while the benchmark waits between them).</summary>
        public bool Recording { get; set; }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (e.Payload is null || e.PayloadNames is null)
            {
                return;
            }

            if (e.EventName?.StartsWith("GCAllocationTick", StringComparison.Ordinal) == true)
            {
                if (!Recording)
                {
                    return;
                }

                var type = e.PayloadNames.IndexOf("TypeName") is var t and >= 0 ? e.Payload[t] as string ?? "?" : "?";
                var amount = e.PayloadNames.IndexOf("AllocationAmount64") is var a and >= 0 ? Convert.ToInt64(e.Payload[a], CultureInfo.InvariantCulture) : 100_000;
                lock (gate)
                {
                    var key = (e.OSThreadId == UiThreadId, type);
                    Allocations[key] = Allocations.GetValueOrDefault(key) + amount;
                }

                return;
            }

            if (e.EventName?.StartsWith("GCStart", StringComparison.Ordinal) != true)
            {
                return;
            }

            var depth = e.PayloadNames.IndexOf("Depth") is var d and >= 0 ? Convert.ToInt32(e.Payload[d], CultureInfo.InvariantCulture) : -1;
            var reason = e.PayloadNames.IndexOf("Reason") is var r and >= 0 ? Convert.ToInt32(e.Payload[r], CultureInfo.InvariantCulture) : -1;
            lock (gate)
            {
                seen.Add($"gen{depth} {(reason >= 0 && reason < Names.Length ? Names[reason] : reason.ToString(CultureInfo.InvariantCulture))}");
            }
        }
    }

    /// <summary>One frame: its interval and what the UI thread did since the previous frame.</summary>
    public sealed record FrameRecord(
        int Index,
        double TimeMs,
        double IntervalMs,
        double RenderingTimeDeltaMs,
        bool Animating,
        double Offset,
        double UiWorkMs,
        double LayoutMs,
        double RenderMs,
        double OtherWorkMs,
        string? TopOther,
        double TopOtherMs,
        int RowsRealized,
        int RowsRecycled,
        double PanelMeasureMs,
        int ThumbnailsReady,
        double ThumbnailFlushMs,
        int ImagesAssigned,
        double ScrollHandlerMs,
        int Gen0,
        int Gen1,
        int Gen2,
        double AllocatedKb,
        long Decodes,
        int Notches,
        double GcPauseMs = 0,
        string? GcReasons = null,
        bool FirstAfterInput = false,
        double TileY = double.NaN)
    {
        public string Causes()
        {
            var parts = new List<string>();
            if (Gen0 + Gen1 + Gen2 > 0)
            {
                var generation = Gen2 > 0 ? 2 : Gen1 > 0 ? 1 : 0;
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"GC gen{generation} ({GcReasons ?? "?"}) paused {GcPauseMs:0.0} ms"));
            }

            if (RowsRealized > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{RowsRealized} rows realized ({PanelMeasureMs:0.0} ms in the grid's measure)"));
            }

            if (ThumbnailsReady > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{ThumbnailsReady} thumbnails ready ({ThumbnailFlushMs:0.0} ms)"));
            }

            if (ImagesAssigned > 0)
            {
                parts.Add($"{ImagesAssigned} thumbnails bound");
            }

            parts.Add(string.Create(CultureInfo.InvariantCulture, $"layout {LayoutMs:0.0} ms, render {RenderMs:0.0} ms"));
            if (TopOther is not null && TopOtherMs >= 1)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{TopOther} {TopOtherMs:0.0} ms"));
            }

            if (ScrollHandlerMs >= 0.5)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"scroll handlers {ScrollHandlerMs:0.0} ms"));
            }

            if (Decodes > 0)
            {
                parts.Add($"{Decodes} decodes (background)");
            }

            if (UiWorkMs < IntervalMs * 0.5)
            {
                parts.Add("UI thread mostly idle (render thread / composition)");
            }

            return string.Join("; ", parts);
        }
    }

    public sealed record SeriesSummary(
        string Pass,
        string Series,
        int Count,
        double P50,
        double P95,
        double P99,
        double Max,
        int Over16,
        int Over25,
        int Over33,
        int Missed,
        double UiP95,
        double UiMax,
        int Rows,
        int Thumbnails,
        int Gen0,
        int Gen1,
        int Gen2,
        double AllocPerFrameKb,
        List<FrameRecord> Frames,
        double LatencyP95 = 0,
        double LatencyMax = 0,
        double JitterP50 = 0,
        double JitterP95 = 0)
    {
        /// <summary>After each motion ended: how far the content moved on screen later (device px; must be 0).</summary>
        public double MaxEndJump { get; init; }

        /// <summary>The content's last step on screen when a motion lands, against the steps just before it (device px).</summary>
        public double MaxLandingStep { get; init; }

        /// <summary>Frames where the content moved against the scroll on screen (≥ 1 device px; flips of direction excluded).</summary>
        public int Reversals { get; init; }

        /// <summary>Frames where the content jumped on screen: more than twice the larger neighbouring step, and 3 px more.</summary>
        public int Spikes { get; init; }

        /// <summary>The content stood still 60 ms or more with no notch and then moved on: how far (device px; must be 0).</summary>
        public double MovedAfterPause { get; init; }

        /// <summary>On-screen motion of the tracked tile, frame by frame (device px; NaN where another tile is tracked).</summary>
        internal static (double LandingStep, int Reversals, int Spikes, double MovedAfterPause) ScreenMotion(List<FrameRecord> frames)
        {
            // The content stood still for 60 ms or more with no notch, then moved again (a glide that waited at the end
            // of a loaded page and went on): how far it moved after such a pause, in device px (must be 0).
            double movedAfterPause = 0, stillMs = 0, resumed = 0;
            for (var k = 1; k < frames.Count; k++)
            {
                var step = frames[k].TileY - frames[k - 1].TileY;
                if (double.IsNaN(step) || frames[k].Notches > 0 || frames[k - 1].Notches > 0 || !frames[k - 1].Animating)
                {
                    stillMs = 0;
                    resumed = 0;
                    continue;
                }

                if (Math.Abs(step) < 0.5)
                {
                    stillMs += frames[k].RenderingTimeDeltaMs;
                    if (resumed > 0)
                    {
                        movedAfterPause = Math.Max(movedAfterPause, resumed);
                        resumed = 0;
                    }

                    continue;
                }

                if (stillMs >= 60 || resumed > 0)
                {
                    resumed += Math.Abs(step);
                    movedAfterPause = Math.Max(movedAfterPause, resumed);
                }

                stillMs = 0;
            }

            var steps = new List<(double Step, bool Animating, bool Landing)>();
            for (var k = 1; k < frames.Count; k++)
            {
                var step = frames[k].TileY - frames[k - 1].TileY;
                if (!double.IsNaN(step))
                {
                    // Frame k shows what frame k - 1 wrote: the landing is the first frame shown after the motion stopped.
                    steps.Add((step, frames[k - 1].Animating, frames[k - 1].Animating && !frames[k].Animating));
                }
                else
                {
                    steps.Add((double.NaN, false, false));
                }
            }

            double landing = 0;
            int reversals = 0, spikes = 0;
            for (var i = 0; i < steps.Count; i++)
            {
                var (step, animating, isLanding) = steps[i];
                if (double.IsNaN(step) || !animating)
                {
                    continue;
                }

                var before = i > 0 ? steps[i - 1].Step : double.NaN;
                var after = i + 1 < steps.Count ? steps[i + 1].Step : double.NaN;
                if (isLanding)
                {
                    landing = Math.Max(landing, Math.Abs(step) - (double.IsNaN(before) ? 0 : Math.Abs(before)));
                }

                // Against both neighbours' direction (a turn of the wheel turns all three).
                if (Math.Abs(step) >= 1 && !double.IsNaN(before) && !double.IsNaN(after) && Math.Sign(step) != Math.Sign(before) && Math.Sign(step) != Math.Sign(after) && Math.Abs(before) >= 0.5 && Math.Abs(after) >= 0.5)
                {
                    reversals++;
                }

                var neighbour = Math.Max(double.IsNaN(before) ? 0 : Math.Abs(before), double.IsNaN(after) ? 0 : Math.Abs(after));
                if (Math.Abs(step) > (2 * neighbour) + 3)
                {
                    spikes++;
                }
            }

            return (landing, reversals, spikes, movedAfterPause);
        }

        /// <summary>
        /// How unevenly the view moves from frame to frame, in % (sorted): the speed over each frame (its step over the
        /// frame's own time) against the mean of the frames before and after it, where it moves faster than 0.25 px/ms.
        /// A smooth glide is near 0 whatever the frame rate; a view placed by the wrong clock shows it here. A frame k
        /// records the offset written in frame k - 1, so the step written in frame k (over frame k's own time) is the
        /// next record's offset minus its own.
        /// </summary>
        private static double[] SpeedJitter(List<FrameRecord> frames)
        {
            var speeds = new List<double?>();
            for (var k = 0; k + 1 < frames.Count; k++)
            {
                var dt = frames[k].RenderingTimeDeltaMs;
                speeds.Add(frames[k].Animating && frames[k + 1].Animating && dt > 0 && !frames[k].FirstAfterInput
                    ? (frames[k + 1].Offset - frames[k].Offset) / dt
                    : null);
            }

            var result = new List<double>();
            for (var k = 1; k + 1 < speeds.Count; k++)
            {
                if (speeds[k - 1] is { } before && speeds[k] is { } now && speeds[k + 1] is { } after && Math.Abs(now) > 0.25)
                {
                    result.Add(Math.Abs(now - ((before + after) / 2)) / Math.Abs(now) * 100);
                }
            }

            return [.. result.Order()];
        }

        public static SeriesSummary From(string pass, string series, List<FrameRecord> all)
        {
            // The first frame after a notch while still: its "interval" is the input latency, counted on its own.
            var frames = all.Where(frame => frame.Animating && !frame.FirstAfterInput).ToList();
            var latencies = all.Where(frame => frame.FirstAfterInput).Select(frame => frame.IntervalMs).Order().ToArray();
            var intervals = frames.Select(frame => frame.IntervalMs).Order().ToArray();
            var work = frames.Select(frame => frame.UiWorkMs).Order().ToArray();
            var jitter = SpeedJitter(all);
            var motion = ScreenMotion(all);
            return new SeriesSummary(
                pass,
                series,
                frames.Count,
                Percentile(intervals, 0.5),
                Percentile(intervals, 0.95),
                Percentile(intervals, 0.99),
                intervals.Length == 0 ? 0 : intervals[^1],
                intervals.Count(value => value > 16.7),
                intervals.Count(value => value > 25),
                intervals.Count(value => value > 33.4),
                0,
                Percentile(work, 0.95),
                work.Length == 0 ? 0 : work[^1],
                frames.Sum(frame => frame.RowsRealized),
                frames.Sum(frame => frame.ImagesAssigned + frame.ThumbnailsReady),
                frames.Sum(frame => frame.Gen0),
                frames.Sum(frame => frame.Gen1),
                frames.Sum(frame => frame.Gen2),
                frames.Count == 0 ? 0 : frames.Average(frame => frame.AllocatedKb),
                frames,
                Percentile(latencies, 0.95),
                latencies.Length == 0 ? 0 : latencies[^1],
                Percentile(jitter, 0.5),
                Percentile(jitter, 0.95))
            {
                Latencies = all.Where(frame => frame.FirstAfterInput).ToList(),
                MaxLandingStep = motion.LandingStep,
                Reversals = motion.Reversals,
                Spikes = motion.Spikes,
                MovedAfterPause = motion.MovedAfterPause
            };
        }

        public static SeriesSummary Merge(string pass, string name, IEnumerable<SeriesSummary> parts)
        {
            var list = parts.ToList();
            return From(pass, name, list.SelectMany(part => part.Frames.Concat(part.Latencies)).OrderBy(frame => frame.TimeMs).ToList()) with
            {
                MaxEndJump = list.Select(part => part.MaxEndJump).DefaultIfEmpty(0).Max(),
                MaxLandingStep = list.Select(part => part.MaxLandingStep).DefaultIfEmpty(0).Max(),
                Reversals = list.Sum(part => part.Reversals),
                Spikes = list.Sum(part => part.Spikes),
                MovedAfterPause = list.Select(part => part.MovedAfterPause).DefaultIfEmpty(0).Max()
            };
        }

        /// <summary>The first frames after a notch while still (kept for merging).</summary>
        public List<FrameRecord> Latencies { get; init; } = [];

        public string ToRow(double framePeriod)
        {
            var missed = Frames.Sum(frame => Math.Max(0, (int)Math.Round(frame.IntervalMs / framePeriod) - 1));
            return string.Create(CultureInfo.InvariantCulture, $"| {Pass} | {Series} | {Count} | {P50:0.0} / {P95:0.0} / {P99:0.0} / {Max:0.0} | {Over16} / {Over25} / {Over33} | {missed} | {UiP95:0.0} / {UiMax:0.0} | {Rows} | {Thumbnails} | {Gen0}/{Gen1}/{Gen2} ({Frames.Sum(frame => frame.GcPauseMs):0} ms) | {AllocPerFrameKb:0} | {LatencyP95:0.0} / {LatencyMax:0.0} | {JitterP50:0} / {JitterP95:0} | {MaxEndJump:0.##} | {MovedAfterPause:0.#} | {MaxLandingStep:0.#} | {Reversals} / {Spikes} |");
        }

        public string ToConsole()
            => string.Create(CultureInfo.InvariantCulture, $"{Pass} {Series}: {Count} frames, p50 {P50:0.0} p95 {P95:0.0} p99 {P99:0.0} max {Max:0.0} ms, >16.7 {Over16}, >33 {Over33}, UI p95 {UiP95:0.0} ms, rows {Rows}, GC {Gen0}/{Gen1}/{Gen2}, jitter p50 {JitterP50:0}% p95 {JitterP95:0}%, after end {MaxEndJump:0.##} px, after a pause {MovedAfterPause:0.#} px, landing +{MaxLandingStep:0.#} px, reversed {Reversals}, jumped {Spikes}");

        private static double Percentile(double[] sorted, double fraction)
            => sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * fraction) - 1, 0, sorted.Length - 1)];
    }

    /// <summary>
    /// Records every frame (CompositionTarget.Rendering, once per frame) and what the UI thread did in between: dispatcher
    /// operations by kind (the frame's own layout and render, everything else), the grid's counters, GC and allocations.
    /// Also shows the hover on the tile under the middle of the view, as a pointer resting over the grid would.
    /// </summary>
    private sealed class FrameRecorder : IDisposable
    {
        private readonly MainWindow window;
        private readonly SmoothScrollViewer scroller;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Dictionary<DispatcherOperation, double> running = new(ReferenceEqualityComparer.Instance);
        private readonly List<double> periods = [];
        private List<FrameRecord>? frames;
        private TimeSpan lastRenderingTime = TimeSpan.MinValue;
        private double lastFrameMs = -1;
        private double renderingAtMs;
        private double lastLayoutMs;
        private double uiWork, layout, render, other, topOtherMs;
        private string? topOther;
        private int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        private long allocated = GC.GetAllocatedBytesForCurrentThread();
        private long decodes = PerformanceCounters.ThumbnailDecodes;
        private TimeSpan pause = GC.GetTotalPauseDuration();
        private readonly GcReasonListener gcReasons = new() { UiThreadId = GetCurrentThreadId() };

        [DllImport("kernel32.dll")]
        private static extern int GetCurrentThreadId();

        /// <summary>Sampled allocations by type (UI thread or not), over the whole run.</summary>
        public IReadOnlyDictionary<(bool Ui, string Type), long> Allocations => gcReasons.Allocations;
        private int notches;
        private bool hooked;
        private bool firstAfterInput;
        private int stillFrames;
        private FrameworkElement? hovered;

        public FrameRecorder(MainWindow window, SmoothScrollViewer scroller)
        {
            this.window = window;
            this.scroller = scroller;
            window.LayoutUpdated += OnLayoutUpdated;
            window.Dispatcher.Hooks.OperationStarted += OnStarted;
            window.Dispatcher.Hooks.OperationCompleted += OnFinished;
            window.Dispatcher.Hooks.OperationAborted += OnFinished;
        }

        /// <summary>The display's frame period, from the frames seen so far (median).</summary>
        public double FramePeriodMs
        {
            get
            {
                if (periods.Count == 0)
                {
                    return 1000d / 60;
                }

                // The display's period is the shortest common step between frame times (WPF skips frames often).
                var sorted = periods.Order().ToArray();
                return sorted[sorted.Length / 10];
            }
        }

        public void Begin()
        {
            gcReasons.Recording = true;
            frames = [];
            FrameProfiler.Reset();
            uiWork = layout = render = other = topOtherMs = 0;
            topOther = null;
            notches = 0;
        }

        public List<FrameRecord> End()
        {
            gcReasons.Recording = false;
            var result = frames ?? [];
            frames = null;
            return result;
        }

        /// <summary>Each end of a motion in the series: how far the content moved on screen after its last frame (device px).</summary>
        public List<double> EndJumps { get; } = [];

        /// <summary>The largest of the series' end checks, and a new list for the next series.</summary>
        public double TakeEndJump()
        {
            var largest = EndJumps.DefaultIfEmpty(0).Max();
            EndJumps.Clear();
            return largest;
        }

        private FrameworkElement? tracked;
        private object? trackedTile;
        private bool wasAnimating;

        /// <summary>
        /// Where the tracked tile's top is on screen now, in device pixels (its layout position in the window, every transform
        /// included, times the display scale); NaN when it changed (another tile is tracked from here).
        /// </summary>
        public double TrackedTileY()
        {
            if (tracked is null || !tracked.IsVisible || !ReferenceEquals((tracked as ContentPresenter)?.Content, trackedTile))
            {
                tracked = TileAt(scroller.ActualHeight / 2);
                trackedTile = (tracked as ContentPresenter)?.Content;
                return double.NaN;
            }

            try
            {
                var scale = VisualTreeHelper.GetDpi(window).DpiScaleY;
                return tracked.TransformToAncestor(window).Transform(default).Y * scale;
            }
            catch (InvalidOperationException)
            {
                tracked = null;
                return double.NaN;
            }
        }

        private FrameworkElement? TileAt(double y)
        {
            for (var current = scroller.InputHitTest(new Point(scroller.ActualWidth / 2, y)) as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is ContentPresenter { Content: LibraryAssetTileViewModel } presenter)
                {
                    return presenter;
                }
            }

            return null;
        }

        /// <summary>Notes where the content is at the motion's last frame and compares it 400 ms later (nothing may move).</summary>
        private void WatchRest()
        {
            var element = tracked;
            var tile = trackedTile;
            var atEnd = TrackedTileY();
            if (double.IsNaN(atEnd))
            {
                return;
            }

            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (scroller.IsAnimating || !ReferenceEquals(element, tracked) || !ReferenceEquals(tile, trackedTile))
                {
                    return;
                }

                var later = TrackedTileY();
                if (!double.IsNaN(later))
                {
                    EndJumps.Add(Math.Abs(later - atEnd));
                }
            };
            timer.Start();
        }

        /// <summary>
        /// A notch: frames are recorded from here until the motion is over (the recorder does not keep WPF rendering
        /// while nothing moves, so the first frame after a notch comes as it would without it).
        /// </summary>
        public void Notch()
        {
            notches++;
            if (!hooked)
            {
                hooked = true;
                firstAfterInput = true;
                stillFrames = 0;
                lastFrameMs = clock.Elapsed.TotalMilliseconds;
                lastRenderingTime = TimeSpan.MinValue;
                CompositionTarget.Rendering += OnRendering;
            }
        }

        private void Unhook()
        {
            if (hooked)
            {
                hooked = false;
                CompositionTarget.Rendering -= OnRendering;
            }
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (e is RenderingEventArgs args)
            {
                if (args.RenderingTime == lastRenderingTime)
                {
                    return;
                }

                var renderingDelta = lastRenderingTime == TimeSpan.MinValue ? 0 : (args.RenderingTime - lastRenderingTime).TotalMilliseconds;
                lastRenderingTime = args.RenderingTime;
                var now = clock.Elapsed.TotalMilliseconds;
                var interval = lastFrameMs < 0 ? 0 : now - lastFrameMs;
                lastFrameMs = now;
                renderingAtMs = now;
                if (renderingDelta > 0 && periods.Count < 20000)
                {
                    periods.Add(renderingDelta);
                }

                var g0 = GC.CollectionCount(0);
                var g1 = GC.CollectionCount(1);
                var g2 = GC.CollectionCount(2);
                var bytes = GC.GetAllocatedBytesForCurrentThread();
                var decoded = PerformanceCounters.ThumbnailDecodes;
                var paused = GC.GetTotalPauseDuration();
                var reasons = gcReasons.Take();
                if (g0 != gen0 || g1 != gen1 || g2 != gen2)
                {
                    var info = GC.GetGCMemoryInfo(GCKind.Any);
                    var pauses = info.PauseDurations.ToArray().Sum(duration => duration.TotalMilliseconds);
                    reasons = string.Create(CultureInfo.InvariantCulture, $"{reasons}; last gen{info.Generation} {(info.Concurrent ? "background" : "blocking")}{(info.Compacted ? " compacting" : "")} pause {pauses:0.0} ms, heap {info.HeapSizeBytes / 1048576d:0} MB, promoted {info.PromotedBytes / 1048576d:0} MB");
                }
                if (frames is not null && interval > 0)
                {
                    frames.Add(new FrameRecord(
                        frames.Count,
                        now,
                        interval,
                        renderingDelta,
                        scroller.IsAnimating,
                        scroller.VerticalOffset,
                        uiWork,
                        layout,
                        render,
                        other,
                        topOther,
                        topOtherMs,
                        FrameProfiler.RowsRealized,
                        FrameProfiler.RowsRecycled,
                        FrameProfiler.Ms(FrameProfiler.PanelMeasureTicks),
                        FrameProfiler.ThumbnailsReady,
                        FrameProfiler.Ms(FrameProfiler.ThumbnailFlushTicks),
                        FrameProfiler.ImagesAssigned,
                        FrameProfiler.Ms(FrameProfiler.ScrollHandlerTicks),
                        g0 - gen0,
                        g1 - gen1,
                        g2 - gen2,
                        (bytes - allocated) / 1024d,
                        decoded - decodes,
                        notches,
                        (paused - pause).TotalMilliseconds,
                        reasons,
                        firstAfterInput,
                        TrackedTileY()));
                }

                // The motion just ended: where the content is now (its last frame on screen) and where it is a while later.
                if (wasAnimating && !scroller.IsAnimating)
                {
                    WatchRest();
                }

                wasAnimating = scroller.IsAnimating;

                firstAfterInput = false;
                stillFrames = scroller.IsAnimating ? 0 : stillFrames + 1;
                if (stillFrames >= 8)
                {
                    Unhook();
                }

                gen0 = g0;
                gen1 = g1;
                gen2 = g2;
                allocated = bytes;
                decodes = decoded;
                pause = paused;
                FrameProfiler.Reset();
                uiWork = layout = render = other = topOtherMs = 0;
                topOther = null;
                notches = 0;
            }
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            lastLayoutMs = clock.Elapsed.TotalMilliseconds;
            ShowHover();
        }

        private void ShowHover()
        {
            if (!scroller.IsVisible)
            {
                return;
            }

            var hit = scroller.InputHitTest(new Point(scroller.ActualWidth / 2, scroller.ActualHeight / 2)) as DependencyObject;
            FrameworkElement? tile = null;
            for (var current = hit; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is ContentPresenter presenter && presenter.Content is LibraryAssetTileViewModel)
                {
                    tile = presenter;
                    break;
                }
            }

            if (!ReferenceEquals(tile, hovered))
            {
                if (hovered is not null)
                {
                    PhotoTile.SetShowHoverState(hovered, false);
                }

                hovered = tile;
                if (tile is not null)
                {
                    PhotoTile.SetShowHoverState(tile, true);
                }
            }
        }

        private void OnStarted(object? sender, DispatcherHookEventArgs e)
        {
            running[e.Operation] = clock.Elapsed.TotalMilliseconds;
            if (IsRender(e.Operation))
            {
                lastLayoutMs = 0;
            }
        }

        private void OnFinished(object? sender, DispatcherHookEventArgs e)
        {
            if (!running.Remove(e.Operation, out var started))
            {
                return;
            }

            var now = clock.Elapsed.TotalMilliseconds;
            var elapsed = now - started;
            uiWork += elapsed;
            if (IsRender(e.Operation))
            {
                // The frame's own work: Rendering handlers and layout until the last LayoutUpdated, then render.
                var from = Math.Max(started, renderingAtMs);
                var layoutEnd = lastLayoutMs > from ? lastLayoutMs : from;
                layout += layoutEnd - from;
                render += now - layoutEnd;
                return;
            }

            other += elapsed;
            if (elapsed > topOtherMs)
            {
                topOtherMs = elapsed;
                topOther = NameOf(e.Operation);
            }
        }

        private static readonly System.Reflection.FieldInfo? MethodField =
            typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private static bool IsRender(DispatcherOperation operation)
            => (MethodField?.GetValue(operation) as Delegate)?.Method.DeclaringType?.Name == "MediaContext";

        private static string NameOf(DispatcherOperation operation)
        {
            var method = MethodField?.GetValue(operation) as Delegate;
            return method is null ? $"{operation.Priority}" : $"{method.Method.DeclaringType?.Name}.{method.Method.Name}";
        }

        public void Dispose()
        {
            gcReasons.Dispose();
            Unhook();
            window.LayoutUpdated -= OnLayoutUpdated;
            window.Dispatcher.Hooks.OperationStarted -= OnStarted;
            window.Dispatcher.Hooks.OperationCompleted -= OnFinished;
            window.Dispatcher.Hooks.OperationAborted -= OnFinished;
            if (hovered is not null)
            {
                PhotoTile.SetShowHoverState(hovered, false);
            }
        }
    }
}
