using System.Diagnostics;
using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T181 (the owner, Beta 9): All Photos from any page made the strip run up by itself. On a library of 50,000 photos (the
/// loaded window is a few hundred of them), in a real window with the glide on: All Photos from Duplicates, Settings and
/// Home, with the loaded window in the middle of the library (after a jump) and fresh. The view lands on the grid's anchor
/// and stays there. The library: PEARL_T173_LIBRARY (kept) or a temporary one. Slow.
/// </summary>
public sealed class AllPhotosLandingT181Tests
{
    [Fact]
    [Trait("Category", "Slow")]
    public void All_photos_from_any_page_lands_on_the_anchor_and_stands_over_50k()
    {
        var kept = Environment.GetEnvironmentVariable("PEARL_T173_LIBRARY") is { Length: > 0 } given ? given : null;
        var library = kept ?? TestLibraryFactory.CreateTempLibraryPath();
        var log = Environment.GetEnvironmentVariable("PEARL_T181_LOG");
        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(library);
            if (!Directory.EnumerateFileSystemEntries(library).Any())
            {
                await new SyntheticLibraryBuilder().CreateAsync(library, 50_000, options: SyntheticLibraryOptions.Realistic);
            }

            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
            await viewModel.OpenLibraryAsync(library);
            var window = BackupsPicturesT114Tests.Show(viewModel, 1600, 1000);
            var failures = new List<string>();
            try
            {
                await viewModel.StartAsync(null);
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await Until(() => viewModel.PhotoTimelineTotalCount > 40_000 && !viewModel.IsCatalogWindowLoading, TimeSpan.FromSeconds(60));
                await Task.Delay(1000);

                foreach (var (from, middle) in new[]
                         {
                             (LibraryShellViewModel.DuplicatesPage, true), (LibraryShellViewModel.SettingsPage, true), (LibraryShellViewModel.HomeNavigation, true),
                             (LibraryShellViewModel.DuplicatesPage, false), (LibraryShellViewModel.HomeNavigation, false)
                         })
                {
                    if (middle)
                    {
                        window.PerformanceJumpToIndex(viewModel.PhotoTimelineTotalCount / 2);
                        await Until(() => !window.IsTimelineNavigationPending && !viewModel.IsCatalogWindowLoading, TimeSpan.FromSeconds(10));
                        await Task.Delay(800);
                    }

                    viewModel.NavigateToPage(from);
                    await Task.Delay(600);
                    viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                    var samples = new List<(double Offset, string? First, double? Anchor, long Page)>();
                    for (var tick = 0; tick < 30; tick++)
                    {
                        await Task.Delay(100);
                        samples.Add((window.LibraryScrollViewer.VerticalOffset, window.PerformanceFirstVisible?.AssetId, window.GetGalleryAnchorOffset(), viewModel.CatalogPageOffset));
                    }

                    var story = string.Join(" | ", samples.Select(sample => $"{sample.Offset:0}/{sample.Anchor:0} p{sample.Page} {sample.First?[..6]}"));
                    var line = $"{from}, window in the middle {middle}: {story}";
                    if (log is { Length: > 0 })
                    {
                        File.AppendAllText(log, line + Environment.NewLine);
                    }

                    var last = samples[^1];
                    var onAnchor = last.Anchor is { } anchor && Math.Abs(last.Offset - anchor) <= 1;
                    var stands = samples.Skip(15).All(sample => sample.First == last.First && Math.Abs(sample.Offset - last.Offset) <= 1);
                    if (!onAnchor || !stands)
                    {
                        failures.Add(line);
                    }
                }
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

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }, TimeSpan.FromMinutes(10));
    }

    /// <summary>
    /// T181b: fast wheel scrolling up from the middle of the library (notch after notch, with the glide) never lands at
    /// the library's start before it is reached: the photos go in order, the place never jumps by more than the wheel
    /// went. (T181 loads the library's start when the top of the page is on screen with the window in the middle: a fast
    /// scroll must not reach the window's top first and trigger it.)
    /// </summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void Fast_wheel_up_from_the_middle_goes_in_order_and_never_lands_at_the_start()
    {
        var kept = Environment.GetEnvironmentVariable("PEARL_T173_LIBRARY") is { Length: > 0 } given ? given : null;
        var library = kept ?? TestLibraryFactory.CreateTempLibraryPath();
        var log = Environment.GetEnvironmentVariable("PEARL_T181_LOG");
        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(library);
            if (!Directory.EnumerateFileSystemEntries(library).Any())
            {
                await new SyntheticLibraryBuilder().CreateAsync(library, 50_000, options: SyntheticLibraryOptions.Realistic);
            }

            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile));
            await viewModel.OpenLibraryAsync(library);
            var window = BackupsPicturesT114Tests.Show(viewModel, 1600, 1000);
            var failures = new List<string>();
            try
            {
                await viewModel.StartAsync(null);
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await Until(() => viewModel.PhotoTimelineTotalCount > 40_000 && !viewModel.IsCatalogWindowLoading, TimeSpan.FromSeconds(60));
                await Task.Delay(1000);

                // Rounds from the middle, 4 s each, then the glide's end: wheel notches (they glide) every 40 and 15 ms, and
                // flicks (a touchpad or a free-spinning wheel: about 10 notches at once, every frame), the fastest.
                foreach (var (delta, pause) in new[] { (120, 40), (120, 15), (1190, 16), (2390, 16) })
                {
                    var middle = viewModel.PhotoTimelineTotalCount / 2;
                    window.PerformanceJumpToIndex(middle);
                    await Until(() => Math.Abs(window.PerformanceCatalogPosition - middle) < 2000 && !window.IsTimelineNavigationPending && !viewModel.IsCatalogWindowLoading, TimeSpan.FromSeconds(15));
                    await Task.Delay(800);
                    var start = window.PerformanceCatalogPosition;
                    Assert.True(start > middle - 2000, $"the round starts in the middle ({start:N0})");

                    // What the person sees: the place at every frame, read once that frame's layout is done (the view kept
                    // in place when a page above came in).
                    var samples = new List<(double Position, long Page, double Offset)>();
                    void Drawn(object? sender, EventArgs e)
                        => window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                            samples.Add((window.PerformanceCatalogPosition, viewModel.CatalogPageOffset, window.LibraryScrollViewer.VerticalOffset))));
                    System.Windows.Media.CompositionTarget.Rendering += Drawn;
                    var clock = Stopwatch.StartNew();
                    while (clock.Elapsed < TimeSpan.FromSeconds(4))
                    {
                        window.LibraryScrollViewer.ScrollByWheel(delta);
                        await Task.Delay(pause);
                    }

                    await Task.Delay(1500);
                    System.Windows.Media.CompositionTarget.Rendering -= Drawn;
                    var pauseText = $"{delta / 120.0:0.#} notch(es) every {pause} ms";

                    // In order: up only (a few photos of rounding), never a step larger than a fast wheel goes in one
                    // sample, never at the start unless the scroll got near it.
                    var steps = samples.Zip(samples.Skip(1), (a, b) => a.Position - b.Position).ToList();
                    var biggest = steps.Max();
                    var backwards = steps.Min();
                    var end = samples[^1].Position;
                    var line = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"{pauseText}: from {start:N0} to {end:N0} ({start - end:N0} photos up in {samples.Count} frames), biggest step {biggest:N0}, backwards at most {-backwards:N0}, window start at the end {samples[^1].Page:N0}");
                    if (log is { Length: > 0 })
                    {
                        File.AppendAllText(log, line + Environment.NewLine);
                    }

                    if (biggest > 600 || backwards < -50 || (end < 50 && start - end > biggest * samples.Count / 2))
                    {
                        failures.Add(line);
                    }
                }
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

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }, TimeSpan.FromMinutes(10));
    }

    private static async Task Until(Func<bool> done, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < limit)
        {
            await Task.Delay(50);
        }
    }
}
