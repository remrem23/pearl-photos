using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T95: while a folder is added the catalog grows under the grid and capture dates move photos. The loaded window is
/// merged in place around the photo at the top of the screen: that photo stays on the very same pixel whatever is added
/// above or below it or wherever its own date takes it, no row is lost or shown twice, the grid is never emptied and
/// loaded again from the top, and the year scrubber asks for thumbnails once, where it stops.
/// </summary>
[Collection("WPF design captures")]
[Trait("Category", "Slow")]
public sealed class GridLiveImportTests
{
    [Fact]
    public void Rows_added_above_and_below_and_a_new_date_never_move_the_first_photo_on_screen()
        => LiveGridWindow.Run(async (window, viewModel, paths) =>
        {
            await ScrollIntoTheGridAsync(window, screens: 4);
            var reloads = viewModel.FullCatalogReloads;

            foreach (var (name, change) in new (string, Func<string, Task>)[]
                     {
                         ("rows added above the screen", _ => AddAssetsAsync(paths, 300, new DateTimeOffset(2099, 1, 1, 12, 0, 0, TimeSpan.Zero))),
                         ("rows added below the screen", _ => AddAssetsAsync(paths, 300, new DateTimeOffset(1980, 1, 1, 12, 0, 0, TimeSpan.Zero))),
                         ("its own capture date arrived", anchor => SetTakenAsync(paths, anchor, new DateTimeOffset(1975, 6, 1, 12, 0, 0, TimeSpan.Zero))),
                         ("a photo next to it moved away", anchor => SetTakenAsync(paths, NextTo(viewModel, anchor), new DateTimeOffset(1970, 1, 1, 12, 0, 0, TimeSpan.Zero)))
                     })
            {
                var before = window.PerformanceFirstVisible ?? throw new Xunit.Sdk.XunitException("the grid is not on screen");
                var next = NextTo(viewModel, before.AssetId);
                var nextTop = window.PerformanceTopOf(next)!.Value;
                await change(before.AssetId);
                await viewModel.RefreshCatalogInPlaceAsync(CancellationToken.None);
                await LiveGridWindow.SettleAsync();

                if (name.StartsWith("its own", StringComparison.Ordinal))
                {
                    // The first photo itself moved to its day: the next photo on screen is the one that stays on its pixel.
                    Assert.True(viewModel.IndexOfLoadedAsset(before.AssetId) < 0 || window.PerformanceTopOf(before.AssetId) != before.Top, $"{name}: the photo did not move to its day");
                    var nextAfter = window.PerformanceTopOf(next) ?? throw new Xunit.Sdk.XunitException($"{name}: the next photo left the window");
                    Assert.True(Math.Abs(nextTop - nextAfter) < 1, $"{name}: the next photo moved from {nextTop:0.#} to {nextAfter:0.#} px");
                    await AssertWindowIsTheCatalogAsync(viewModel, paths, name);
                    continue;
                }

                var after = window.PerformanceFirstVisible ?? throw new Xunit.Sdk.XunitException($"{name}: the grid left the screen");
                Assert.True(before.AssetId == after.AssetId, $"{name}: another photo is first on screen");
                Assert.True(Math.Abs(before.Top - after.Top) < 1, $"{name}: the first photo moved from {before.Top:0.#} to {after.Top:0.#} px");
                await AssertWindowIsTheCatalogAsync(viewModel, paths, name);
            }

            Assert.Equal(reloads, viewModel.FullCatalogReloads);
            Assert.True(viewModel.CatalogWindowMerges >= 4);
        });

    [Fact]
    public void Merge_after_merge_of_rows_at_random_dates_never_moves_the_first_photo_on_screen()
    {
        // Near the top (the window starts at the catalog's start, so merges move its start and pages load above) and far down.
        foreach (var screens in new[] { 3, 12 })
        {
            LiveGridWindow.Run(async (window, viewModel, paths) =>
            {
                for (var screen = 0; screen <= screens; screen++)
                {
                    await ScrollIntoTheGridAsync(window, screens: screen);
                    await QuietAsync(window, viewModel);
                }

                var random = new Random(95);
                var start = DateTimeOffset.UtcNow.AddYears(-11);
                var kept = window.PerformanceFirstVisible ?? throw new Xunit.Sdk.XunitException("the grid is not on screen");
                for (var round = 0; round < 15; round++)
                {
                    // As a walk writes a folder: many rows at once, file dates anywhere in the timeline, newer ones too.
                    await AddAssetsAtAsync(paths, Enumerable.Range(0, 400).Select(_ => start.AddMinutes(random.Next(0, 12 * 365 * 24 * 60))).ToList());
                    await viewModel.RefreshCatalogInPlaceAsync(CancellationToken.None);
                    // Pages the window then loads above or below it (by itself) are part of the same moment.
                    await QuietAsync(window, viewModel);

                    var now = window.PerformanceFirstVisible ?? throw new Xunit.Sdk.XunitException($"round {round}: the grid left the screen");
                    Assert.True(kept.AssetId == now.AssetId && Math.Abs(kept.Top - now.Top) < 1,
                        $"{screens} screens, round {round}: {kept.AssetId} at {kept.Top:0.#} px became {now.AssetId} at {now.Top:0.#} px (offset {viewModel.CatalogPageOffset}, loaded {viewModel.CatalogLoadedCount})");
                    await AssertWindowIsTheCatalogAsync(viewModel, paths, $"round {round}");
                }
            }, photos: 6000, motion: true);
        }
    }

    /// <summary>Until the grid stops loading pages by itself.</summary>
    private static async Task QuietAsync(MainWindow window, LibraryShellViewModel viewModel)
    {
        var version = -1;
        for (var pass = 0; pass < 40 && version != viewModel.CatalogLoadVersion; pass++)
        {
            version = viewModel.CatalogLoadVersion;
            await Task.Delay(250);
            await LiveGridWindow.SettleAsync();
        }
    }

    [Fact]
    public void Content_above_the_grid_growing_or_shrinking_never_moves_the_photos_on_screen()
        => LiveGridWindow.Run(async (window, viewModel, _) =>
        {
            await ScrollIntoTheGridAsync(window, screens: 3);
            var hero = (FrameworkElement)window.FindName("LibraryHero");
            foreach (var change in new[] { 129d, -129d, 40d })
            {
                var before = window.PerformanceFirstVisible!.Value;
                hero.Margin = new Thickness(0, 0, 0, hero.Margin.Bottom + change);
                await LiveGridWindow.SettleAsync();

                var after = window.PerformanceFirstVisible!.Value;
                Assert.True(before.AssetId == after.AssetId && Math.Abs(before.Top - after.Top) < 1,
                    $"{change:+0;-0} px above the grid: {before.Top:0.#} px became {after.Top:0.#} px");
            }
        });

    [Fact]
    public void A_slightly_narrower_or_wider_grid_keeps_the_photo_at_the_top_of_the_screen()
        => LiveGridWindow.Run(async (window, viewModel, _) =>
        {
            await ScrollIntoTheGridAsync(window, screens: 5);
            foreach (var change in new[] { -3d, 3d, -40d })
            {
                var before = window.PerformanceFirstVisible!.Value;
                window.Width += change;
                await LiveGridWindow.SettleAsync();

                var after = window.PerformanceFirstVisible!.Value;
                Assert.True(before.AssetId == after.AssetId && Math.Abs(before.Top - after.Top) < 1,
                    $"window {change:+0;-0} px: {before.AssetId} at {before.Top:0.#} px became {after.AssetId} at {after.Top:0.#} px");
            }
        });

    [Fact]
    public void Rows_added_while_scrolled_down_reach_the_grid_by_themselves_and_the_count_grows()
        => LiveGridWindow.Run(async (window, viewModel, paths) =>
        {
            await ScrollIntoTheGridAsync(window, screens: 6);
            var total = viewModel.PhotoTimelineTotalCount;
            var merges = viewModel.CatalogWindowMerges;
            var before = window.PerformanceFirstVisible!.Value;

            // As a folder being added does: rows are written, the grid is told the catalog changed.
            await AddAssetsAsync(paths, 120, DateTimeOffset.UtcNow.AddYears(-3));
            viewModel.ScheduleCatalogRefresh();
            await LiveGridWindow.WaitUntilAsync(() => viewModel.CatalogWindowMerges > merges, TimeSpan.FromSeconds(10));
            await LiveGridWindow.SettleAsync();

            Assert.Equal(total + 120, viewModel.PhotoTimelineTotalCount);
            Assert.Equal(before.AssetId, window.PerformanceFirstVisible!.Value.AssetId);
            Assert.True(Math.Abs(before.Top - window.PerformanceFirstVisible!.Value.Top) < 1);
            await AssertWindowIsTheCatalogAsync(viewModel, paths, "after the scheduled refresh");
        });

    [Fact]
    public async Task A_merge_keeps_the_tiles_that_did_not_change_and_neither_loses_nor_repeats_a_photo()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 600);
            var paths = LibraryPaths.FromRoot(root);
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);
            viewModel.UpdatePhotoGridWidth(1400);
            var anchor = viewModel.TimelineGroups[1].Items[0];
            viewModel.GridAnchorCandidates = () => [anchor.AssetId];
            var reloads = viewModel.FullCatalogReloads;
            var tilesBefore = viewModel.TimelineGroups.SelectMany(group => group.Items).ToDictionary(tile => tile.AssetId);
            var moved = viewModel.TimelineGroups[0].Items[0].AssetId;

            await AddAssetsAsync(paths, 50, new DateTimeOffset(2099, 1, 1, 12, 0, 0, TimeSpan.Zero));
            await SetTakenAsync(paths, moved, new DateTimeOffset(2098, 1, 1, 12, 0, 0, TimeSpan.Zero));
            await viewModel.RefreshCatalogInPlaceAsync(CancellationToken.None);

            var tiles = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
            Assert.Equal(tiles.Count, tiles.Select(tile => tile.AssetId).Distinct().Count());
            Assert.Contains(tiles, tile => tile.AssetId == anchor.AssetId);
            // As many photos before it as before the merge: the rows above the screen are the same height.
            Assert.Equal(tilesBefore.Keys.ToList().IndexOf(anchor.AssetId), tiles.FindIndex(tile => tile.AssetId == anchor.AssetId));
            Assert.All(tiles.Where(tile => tile.AssetId != moved && tilesBefore.ContainsKey(tile.AssetId)), tile => Assert.Same(tilesBefore[tile.AssetId], tile));
            Assert.Equal(reloads, viewModel.FullCatalogReloads);
            await AssertWindowIsTheCatalogAsync(viewModel, paths, "merged");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void A_drag_of_the_year_scrubber_asks_for_thumbnails_once_where_it_stops()
        => LiveGridWindow.Run(async (window, viewModel, _) =>
        {
            await ScrollIntoTheGridAsync(window, screens: 1);
            await Task.Delay(400);
            await LiveGridWindow.SettleAsync();
            var reports = viewModel.ViewportReports;
            var total = viewModel.PhotoTimelineTotalCount;

            // A drag across the whole timeline: inside the loaded window and far outside it, a position every 16 ms.
            for (var step = 0; step <= 40; step++)
            {
                // As mouse moves arrive: at input priority, ahead of anything the window does in the background.
                await Dispatcher.CurrentDispatcher.InvokeAsync(() => window.RequestTimelineNavigation(viewModel, total * step / 41d, continuous: true), DispatcherPriority.Input);
                await Task.Delay(16);
            }

            var trace = new List<string> { $"after drag r={viewModel.ViewportReports - reports}" };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var last = "";
            while (clock.ElapsedMilliseconds < 1500)
            {
                await Task.Delay(20);
                var line = $"r={viewModel.ViewportReports - reports} pend={window.IsTimelineNavigationPending} off={viewModel.CatalogPageOffset} n={viewModel.CatalogLoadedCount} v={viewModel.CatalogLoadVersion}";
                if (line != last)
                {
                    trace.Add($"{clock.ElapsedMilliseconds}ms {line}");
                    last = line;
                }
            }

            Assert.True(reports + 1 == viewModel.ViewportReports, string.Join(" | ", trace));
        });

    private static async Task ScrollIntoTheGridAsync(MainWindow window, int screens)
    {
        var scroller = window.PerformanceScroller;
        var gridTop = window.PhotoRowsPanel?.GridTopInScroller ?? 0;
        scroller.ScrollToVerticalOffset(gridTop + scroller.ViewportHeight * screens + 37);
        await LiveGridWindow.SettleAsync();
    }

    private static string NextTo(LibraryShellViewModel viewModel, string assetId)
    {
        var tiles = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
        return tiles[tiles.FindIndex(tile => tile.AssetId == assetId) + 1].AssetId;
    }

    /// <summary>The loaded window is exactly the catalog's rows from its offset on: none lost, none twice.</summary>
    private static async Task AssertWindowIsTheCatalogAsync(LibraryShellViewModel viewModel, LibraryPaths paths, string step)
    {
        var loaded = viewModel.TimelineGroups.SelectMany(group => group.Items).Select(tile => tile.AssetId).ToList();
        var catalog = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: loaded.Count, Offset: viewModel.CatalogPageOffset)))
            .Select(asset => asset.AssetId)
            .ToList();
        Assert.True(catalog.SequenceEqual(loaded), $"{step}: the loaded window is not the catalog's rows from {viewModel.CatalogPageOffset}");
        Assert.Equal(viewModel.PhotoGridRows.OfType<PhotoGridTileRow>().Sum(row => row.Tiles.Count), loaded.Count);
    }

    /// <summary>New photos in the catalog, as a folder walk writes them (no capture date yet: the file's date).</summary>
    private static async Task AddAssetsAsync(LibraryPaths paths, int count, DateTimeOffset date)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        for (var index = 0; index < count; index++)
        {
            var id = AssetId.New().Value;
            await using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size,
                                    taken_at_utc, imported_at_utc, modified_at_utc, is_favorite, is_hidden, is_deleted)
                VALUES ($id, 'Photo', $path, $name, $name, '.jpg', 1000, $date, $date, $date, 0, 0, 0);
                """;
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$path", $"Originals/t95/{id}.jpg");
            insert.Parameters.AddWithValue("$name", $"IMG_{index:0000}.jpg");
            insert.Parameters.AddWithValue("$date", date.AddMinutes(-index).UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            await insert.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    private static async Task AddAssetsAtAsync(LibraryPaths paths, IReadOnlyList<DateTimeOffset> dates)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var date in dates)
        {
            var id = AssetId.New().Value;
            await using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO assets (id, media_type, library_path, original_filename, library_filename, extension, file_size,
                                    taken_at_utc, imported_at_utc, modified_at_utc, is_favorite, is_hidden, is_deleted)
                VALUES ($id, 'Photo', $path, 'IMG.jpg', 'IMG.jpg', '.jpg', 1000, $date, $date, $date, 0, 0, 0);
                """;
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$path", $"Originals/t95/{id}.jpg");
            insert.Parameters.AddWithValue("$date", date.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            await insert.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    private static async Task SetTakenAsync(LibraryPaths paths, string assetId, DateTimeOffset taken)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var update = connection.CreateCommand();
        update.CommandText = "UPDATE assets SET taken_at_utc = $taken WHERE id = $id;";
        update.Parameters.AddWithValue("$taken", taken.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        update.Parameters.AddWithValue("$id", assetId);
        Assert.Equal(1, await update.ExecuteNonQueryAsync());
    }

    /// <summary>The main window on All Photos with 1 500 photos, off screen, on its own STA thread (motion off: scrolls land at once).</summary>
    /// <summary>
    /// T108: with a short search result on screen (everything fits), the window used to schedule a year-scrubber refresh
    /// on every frame and restart a timer thousands of times a second, one core at 100 %. Idle means idle.
    /// </summary>
    [Theory]
    [InlineData("IMG_00001", 1500, 900)]
    [InlineData("IMG_00001", 1600, 1000)]
    [InlineData("IMG_000001", 1600, 1000)]
    [InlineData("IMG_00002", 1280, 800)]
    public void A_short_search_result_leaves_the_window_idle(string search, double width, double height)
        => LiveGridWindow.Run(async (window, viewModel, _) =>
        {
            viewModel.SearchText = search;
            await viewModel.ApplyFiltersAsync();
            await viewModel.WaitForFiltersAppliedAsync();
            Assert.InRange(viewModel.PhotoTimelineTotalCount, 1, 20);
            // The scrubber falls asleep a moment after the jump to the results (a one-off fade); then nothing should move.
            await Task.Delay(4000);

            var posted = new Dictionary<string, int>(StringComparer.Ordinal);
            var from = new Dictionary<string, string>(StringComparer.Ordinal);
            DispatcherHookEventHandler hook = (_, args) =>
            {
                var key = $"{args.Operation.Priority} {args.Operation.GetType().GetProperty("Name", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(args.Operation)}";
                posted[key] = posted.GetValueOrDefault(key) + 1;
                if (key.Contains("Restart", StringComparison.Ordinal) && !from.ContainsKey("timer"))
                {
                    var args1 = args.Operation.GetType().GetField("_args", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(args.Operation);
                    if (args1 is DispatcherTimer timer)
                    {
                        var tick = typeof(DispatcherTimer).GetField("Tick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(timer) as Delegate;
                        from["timer"] = $"interval {timer.Interval.TotalMilliseconds} ms, tick {string.Join(",", tick?.GetInvocationList().Select(d => d.Method.DeclaringType?.Name + "." + d.Method.Name) ?? [])}, tag {timer.Tag}";
                    }
                    else
                    {
                        from["timer"] = $"args {args1?.GetType().Name}";
                    }
                }
                if (!from.ContainsKey(key))
                {
                    from[key] = string.Join(" <- ", new System.Diagnostics.StackTrace(2, false).GetFrames()
                        .Select(frame => frame.GetMethod())
                        .Where(method => method?.DeclaringType is { } type && type.Namespace?.StartsWith("System.Windows.Threading", StringComparison.Ordinal) != true)
                        .Take(8)
                        .Select(method => $"{method!.DeclaringType!.Name}.{method.Name}"));
                }
            };
            var scrolls = 0;
            var moved = 0d;
            var extentChanges = 0;
            System.Windows.Controls.ScrollChangedEventHandler onScroll = (_, e) =>
            {
                scrolls++;
                moved += Math.Abs(e.VerticalChange);
                extentChanges += e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0 ? 1 : 0;
            };
            window.PerformanceScroller.ScrollChanged += onScroll;
            var refreshesBefore = window.YearTimelineRefreshes;
            Dispatcher.CurrentDispatcher.Hooks.OperationPosted += hook;
            await Task.Delay(2000);
            Dispatcher.CurrentDispatcher.Hooks.OperationPosted -= hook;

            var animated = new List<string>();
            var stack = new Stack<DependencyObject>();
            stack.Push(window);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (node is PearlProgress { IsShimmering: true } progress)
                {
                    animated.Add($"progress {progress.Name} visible {progress.IsVisible} value {progress.Value:0.##} indeterminate {progress.IsIndeterminate} parent {(System.Windows.Media.VisualTreeHelper.GetParent(progress) as FrameworkElement)?.Name}");
                }

                if (node is UIElement { HasAnimatedProperties: true } element)
                {
                    animated.Add($"{element.GetType().Name}:{(element as FrameworkElement)?.Name}:{element.IsVisible}");
                }

                for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); index++)
                {
                    stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(node, index));
                }
            }

            var refreshes = window.YearTimelineRefreshes - refreshesBefore;
            Assert.True(refreshes < 3, $"{search} {width}x{height}: the year scrubber was refreshed {refreshes} times in 2 s with nothing changing");
            // Continuations of awaits that finish while the test watches (its own and background work) are not the window
            // moving; under a loaded machine they come late and in numbers. A loop posts render and layout work instead.
            var total = posted.Where(pair => !pair.Key.Contains("AwaitTaskContinuation", StringComparison.Ordinal)).Sum(pair => pair.Value);
            Assert.True(total < 120, $"{search} {width}x{height}: {total} operations posted in 2 s while idle; animated: {string.Join(", ", animated.Take(12))}; scroll events {scrolls}, moved {moved:0.#} px, extent changes {extentChanges}, offset {window.PerformanceScroller.VerticalOffset:0.#} of {window.PerformanceScroller.ScrollableHeight:0.#}, timer {from.GetValueOrDefault("timer")}, awake {window.YearScrubber.IsAwake}, scrollable {window.YearScrubber.IsScrollable}; " + string.Join(" | ", posted.OrderByDescending(pair => pair.Value).Take(10).Select(pair => $"{pair.Key} x{pair.Value} from {string.Join(" <- ", from.GetValueOrDefault(pair.Key, "?").Split(" <- ").Take(3))}")));
        }, width: width, height: height);

    /// <summary>
    /// T108: the room under a short grid at a scaled display. 289 lays out as 288.8, the room needed is then 288, and
    /// the filler went 288, 289, 288… on every frame. It grows at once and shrinks only by more than a pixel and a half.
    /// </summary>
    [Fact]
    public void The_room_under_a_short_grid_does_not_go_back_and_forth_by_a_pixel()
    {
        Assert.Equal(288d, MainWindow.NextBottomFillerHeight(double.NaN, 288));
        Assert.Equal(289d, MainWindow.NextBottomFillerHeight(288, 289));
        Assert.Null(MainWindow.NextBottomFillerHeight(289, 288));
        Assert.Null(MainWindow.NextBottomFillerHeight(289, 289.4));
        Assert.Equal(200d, MainWindow.NextBottomFillerHeight(289, 200));
        Assert.Equal(0d, MainWindow.NextBottomFillerHeight(289, 0));

        // The sequence the window went round in: it settles on the first step.
        var height = 288d;
        var changes = 0;
        foreach (var needed in new[] { 289d, 288, 289, 288, 289, 288 })
        {
            if (MainWindow.NextBottomFillerHeight(height, needed) is { } next)
            {
                height = next;
                changes++;
            }
        }

        Assert.Equal(1, changes);
    }

    private static class LiveGridWindow
    {
        public static void Run(Func<MainWindow, LibraryShellViewModel, LibraryPaths, Task> test, int photos = 1500, bool motion = false, double width = 1500, double height = 900)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var frame = new DispatcherFrame();
                _ = RunAsync().ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
                Dispatcher.PushFrame(frame);
                dispatcher.InvokeShutdown();

                async Task RunAsync()
                {
                    var allowed = SmoothScrollViewer.MotionAllowed;
                    SmoothScrollViewer.MotionAllowed = () => motion;
                    MainWindow? window = null;
                    var root = TestLibraryFactory.CreateTempLibraryPath();
                    try
                    {
                        EnsureApplicationResources();
                        await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: photos);
                        var viewModel = new LibraryShellViewModel();
                        window = new MainWindow
                        {
                            DataContext = viewModel,
                            Width = width,
                            Height = height,
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = -20_000,
                            Top = -20_000,
                            ShowActivated = false,
                            ShowInTaskbar = false
                        };
                        window.Show();
                        await viewModel.OpenLibraryAsync(root);
                        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                        await WaitUntilAsync(() => !viewModel.IsBusy && viewModel.TimelineGroups.Count > 0, TimeSpan.FromSeconds(20));
                        await SettleAsync();
                        await test(window, viewModel, LibraryPaths.FromRoot(root));
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                    finally
                    {
                        window?.Close();
                        await Task.Delay(50);
                        TestLibraryFactory.DeleteTempLibrary(root);
                        SmoothScrollViewer.MotionAllowed = allowed;
                    }
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "the window test did not finish");
            if (failure is not null)
            {
                throw new Xunit.Sdk.XunitException(failure.ToString());
            }
        }

        /// <summary>Layout, the window's queued work and the catalog's background loads are done.</summary>
        public static async Task SettleAsync()
        {
            for (var pass = 0; pass < 4; pass++)
            {
                await Task.Delay(40);
                await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
        }

        public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var end = DateTime.UtcNow + timeout;
            while (!condition())
            {
                Assert.True(DateTime.UtcNow < end, "timed out");
                await Task.Delay(25);
            }
        }

        private static void EnsureApplicationResources()
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (var (key, source) in new[]
                     {
                         ("HighTextBrush", "Themes/PearlGlassBrushes.xaml"),
                         ("PearlFontFamily", "Themes/PearlTypography.xaml"),
                         ("PearlLightCardStyle", "Themes/PearlComponents.xaml")
                     })
            {
                if (app.TryFindResource(key) is null)
                {
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/PearlPhotos.Desktop;component/{source}", UriKind.Relative) });
                }
            }

            app.Resources["BoolToVisibility"] = app.TryFindResource("BoolToVisibility") ?? new BooleanToVisibilityConverter();
            app.Resources["PageEqualsConverter"] = app.TryFindResource("PageEqualsConverter") ?? new PageEqualsConverter();
            app.Resources["PhotoTileWidthConverter"] = app.TryFindResource("PhotoTileWidthConverter") ?? new PhotoTileWidthConverter();
            app.Resources["FillWhenTrue"] = app.TryFindResource("FillWhenTrue") ?? new IconVariantConverter();
        }
    }
}
