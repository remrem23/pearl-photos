using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T173 (the owner, Beta 8): dragging the year scrubber's capsule on a large library froze the grid for over a second,
/// then the grid "teleported" where the capsule was. T37's rule: the grid follows the drag smoothly (about 100 ms), no
/// freeze, no jump at the end. This drives the capsule in a real window over a synthetic library of 50,000 photos the way
/// the mouse does (a move every 16 ms), from the very start of All Photos, down, a pause with the button held, and up,
/// and measures: the longest step of the UI thread, how long the grid stood still while the capsule moved, how late the
/// grid first moved, and how far it jumped after the release.
/// <para>Slow (a library of 50,000 is made, about a minute): in a temporary folder, or once in PEARL_T173_LIBRARY (kept;
/// made when empty) to measure again and again. PEARL_T173_REPORT names a file the numbers are added to.</para>
/// </summary>
public sealed class ScrubberDragT173Tests
{
    private const int Photos = 50_000;

    private sealed record Sample(double At, double Target, double Grid, bool Pending);

    [Fact]
    [Trait("Category", "Slow")]
    [Trait("Category", "Timing")]
    public void Dragging_the_capsule_over_50k_photos_the_grid_follows_without_a_freeze_or_a_jump()
    {
        var kept = Environment.GetEnvironmentVariable("PEARL_T173_LIBRARY") is { Length: > 0 } given ? given : null;
        var library = kept ?? TestLibraryFactory.CreateTempLibraryPath();
        var reportFile = Environment.GetEnvironmentVariable("PEARL_T173_REPORT");
        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(library);
            if (!Directory.EnumerateFileSystemEntries(library).Any())
            {
                await new SyntheticLibraryBuilder().CreateAsync(library, Photos, options: SyntheticLibraryOptions.Realistic);
            }

            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
            await viewModel.OpenLibraryAsync(library);
            var window = BackupsPicturesT114Tests.Show(viewModel, 1600, 1000);
            var lines = new List<string>();
            try
            {
                await viewModel.StartAsync(null);
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                var scrubber = window.YearScrubber;
                await Until(() => viewModel.PhotoTimelineTotalCount >= Photos - 100 && scrubber.IsScrollable && !viewModel.IsCatalogWindowLoading, TimeSpan.FromSeconds(60),
                    () => $"total {viewModel.PhotoTimelineTotalCount}, scrollable {scrubber.IsScrollable}, loading {viewModel.IsCatalogWindowLoading}, page {viewModel.CurrentPage}, loaded {viewModel.CatalogLoadedCount}, library {viewModel.CurrentLibraryPath}");
                await Task.Delay(1500);
                await WalkthroughUiTests.SettleAsync();

                // The real frames: the gaps between two renders while dragging.
                var load = MachineLoad.Start();
                var clock = Stopwatch.StartNew();
                var renders = new List<double>();
                var marks = new List<(int Rows, int Loads, long Measure, long Ui)>();
                void Rendered(object? sender, EventArgs e)
                {
                    renders.Add(clock.Elapsed.TotalMilliseconds);
                    marks.Add((FrameProfiler.RowsRealized, FrameProfiler.WindowLoads, FrameProfiler.PanelMeasureTicks, FrameProfiler.WindowUiTicks));
                }
                double target = 0;
                void Asked(object? sender, YearScrubberNavigation navigation) => target = navigation.Position;
                scrubber.NavigationRequested += Asked;
                CompositionTarget.Rendering += Rendered;
                var samples = new List<Sample>();
                var steps = new List<double>();
                var height = scrubber.ActualHeight;
                var startGrid = window.PerformanceCatalogPosition;

                async Task DragAsync(double fromY, double toY, TimeSpan over)
                {
                    var count = (int)Math.Max(1, over.TotalMilliseconds / 16);
                    for (var step = 1; step <= count; step++)
                    {
                        var before = clock.Elapsed.TotalMilliseconds;
                        scrubber.DragTo(fromY + ((toY - fromY) * step / count));
                        await Task.Delay(16);
                        steps.Add(clock.Elapsed.TotalMilliseconds - before);
                        samples.Add(new Sample(clock.Elapsed.TotalMilliseconds, target, window.PerformanceCatalogPosition, window.IsTimelineNavigationPending));
                    }
                }

                async Task HoldAsync(TimeSpan time)
                {
                    var until = clock.Elapsed + time;
                    while (clock.Elapsed < until)
                    {
                        var before = clock.Elapsed.TotalMilliseconds;
                        await Task.Delay(16);
                        steps.Add(clock.Elapsed.TotalMilliseconds - before);
                        samples.Add(new Sample(clock.Elapsed.TotalMilliseconds, target, window.PerformanceCatalogPosition, window.IsTimelineNavigationPending));
                    }
                }

                // From the very top of All Photos: the capsule's place, down to 60 % in 3 s, held 0.4 s, up to 25 % in 2 s.
                var top = scrubber.DrawnThumbCenter;
                FrameProfiler.Reset();
                FrameProfiler.Enabled = true;
                PhotoRowsPanel.Passes = PhotoRowsPanel.DragPasses = PhotoRowsPanel.BudgetStops = 0;
                var dragStart = clock.Elapsed.TotalMilliseconds;
                await DragAsync(top, height * 0.6, TimeSpan.FromSeconds(3));
                await HoldAsync(TimeSpan.FromMilliseconds(400));
                await DragAsync(height * 0.6, height * 0.25, TimeSpan.FromSeconds(2));
                var released = clock.Elapsed.TotalMilliseconds;
                var gridAtRelease = window.PerformanceCatalogPosition;
                var lastTarget = target;
                scrubber.EndDrag();
                await HoldAsync(TimeSpan.FromSeconds(2));
                CompositionTarget.Rendering -= Rendered;
                FrameProfiler.Enabled = false;
                scrubber.NavigationRequested -= Asked;
                var gridAfter = window.PerformanceCatalogPosition;

                // The longest frame: between two renders while dragging (and settling).
                var frames = renders.Where(at => at >= dragStart).Zip(renders.Where(at => at >= dragStart).Skip(1), (a, b) => b - a).DefaultIfEmpty(0).ToList();
                var longestFrame = frames.Max();
                var longFrames = frames.Count(gap => gap > 50);
                var longestStep = steps.Max();
                var worst = Enumerable.Range(1, renders.Count - 1).Where(index => renders[index - 1] >= dragStart)
                    .OrderByDescending(index => renders[index] - renders[index - 1]).Take(6)
                    .Select(index => string.Create(CultureInfo.InvariantCulture,
                        $"{renders[index] - renders[index - 1]:0} ms at {renders[index] - dragStart:0} ms: rows {marks[index].Rows - marks[index - 1].Rows}, windows {marks[index].Loads - marks[index - 1].Loads}, measure {FrameProfiler.Ms(marks[index].Measure - marks[index - 1].Measure):0} ms, window UI {FrameProfiler.Ms(marks[index].Ui - marks[index - 1].Ui):0} ms"))
                    .ToList();

                // The grid first moved (from the drag's start).
                var firstMove = samples.FirstOrDefault(sample => Math.Abs(sample.Grid - startGrid) >= 1)?.At - dragStart;

                // The longest time the grid stood still while the capsule was asked to move on (during the drag).
                double longestStill = 0, stillSince = -1;
                for (var index = 1; index < samples.Count && samples[index].At <= released; index++)
                {
                    var asked = Math.Abs(samples[index].Target - samples[index].Grid) >= 50;
                    var moved = Math.Abs(samples[index].Grid - samples[index - 1].Grid) >= 0.5;
                    if (asked && !moved)
                    {
                        stillSince = stillSince < 0 ? samples[index - 1].At : stillSince;
                        longestStill = Math.Max(longestStill, samples[index].At - stillSince);
                    }
                    else
                    {
                        stillSince = -1;
                    }
                }

                // How far behind the capsule's place the grid was (photos), at most, during the drag.
                var farthestBehind = samples.Where(sample => sample.At <= released).Max(sample => Math.Abs(sample.Target - sample.Grid));
                var jump = Math.Abs(gridAfter - gridAtRelease);
                // What the capsule covered in its last 250 ms: a grid that keeps up is at most that far behind at the release.
                var lastQuarter = samples.Where(sample => sample.At <= released && sample.At >= released - 250).ToList();
                var covered = lastQuarter.Count < 2 ? 0 : Math.Abs(lastQuarter[^1].Target - lastQuarter[0].Target);

                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"photos {viewModel.PhotoTimelineTotalCount:N0}; loaded window {viewModel.CatalogLoadedCount:N0}; scrubber {height:0} px"));
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"longest frame (between renders) {longestFrame:0} ms; frames over 50 ms {longFrames} of {frames.Count}; longest UI step (16 ms asked) {longestStep:0} ms"));
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"grid first moved {(firstMove is { } first ? $"{first:0} ms" : "never")} after the drag began; stood still while the capsule moved on for at most {longestStill:0} ms; at most {farthestBehind:N0} photos behind the capsule"));
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"at the release the grid was at {gridAtRelease:N0} (the capsule asked {lastTarget:N0}); 2 s later at {gridAfter:N0}: a jump of {jump:N0} photos after letting go (the capsule covered {covered:N0} photos in its last 250 ms)"));
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"inside: {FrameProfiler.WindowLoads} windows loaded (waiting for the catalog {FrameProfiler.Ms(FrameProfiler.WindowWaitTicks):0} ms in all; the UI's part {FrameProfiler.Ms(FrameProfiler.WindowUiTicks):0} ms, at most {FrameProfiler.Ms(FrameProfiler.WindowUiLongestTicks):0} ms); grid panel measure {FrameProfiler.Ms(FrameProfiler.PanelMeasureTicks):0} ms for {FrameProfiler.RowsRealized} rows; scroll handler {FrameProfiler.Ms(FrameProfiler.ScrollHandlerTicks):0} ms; thumbnails told {FrameProfiler.ThumbnailsReady} in {FrameProfiler.Ms(FrameProfiler.ThumbnailFlushTicks):0} ms"));
                lines.Add("longest frames: " + string.Join("; ", worst));
                lines.Add($"row panel: {PhotoRowsPanel.Passes} layout passes, {PhotoRowsPanel.DragPasses} with the drag's budget, {PhotoRowsPanel.BudgetStops} frames left rows for the next; row elements given again {window.TimelineGroupsControl.Reused}, made new {window.TimelineGroupsControl.Made}");
                lines.Add(load.Describe());
                if (reportFile is { Length: > 0 })
                {
                    File.AppendAllLines(reportFile, lines.Prepend($"## {Environment.GetEnvironmentVariable("PEARL_T173_TAG") ?? "run"} ({DateTime.Now:HH:mm})").Append(""));
                }

                Assert.True(longestFrame < 100 && longestStep < 100, string.Join(Environment.NewLine, lines));
                Assert.True(firstMove is { } moved1 && moved1 < 200, string.Join(Environment.NewLine, lines));
                Assert.True(longestStill < 200, string.Join(Environment.NewLine, lines));
                Assert.True(jump <= covered + 100, string.Join(Environment.NewLine, lines));
            }
            finally
            {
                window.Close();
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (kept is null)
                {
                    try
                    {
                        Directory.Delete(library, recursive: true);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }, TimeSpan.FromMinutes(15));
    }

    private static async Task Until(Func<bool> done, TimeSpan limit, Func<string> state)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < limit)
        {
            await Task.Delay(50);
        }

        Assert.True(done(), "the library opened and the scrubber is there: " + state());
    }
}
