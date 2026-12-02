using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Regression tests for the virtualized grid: the rows show every loaded photo in order, loading a page adds rows
/// instead of resetting the grid, a thumbnail update does not touch the row list, the loaded window stays bounded
/// while it slides over the catalog without skipping or repeating photos, and the in-memory thumbnail cache keeps
/// to its budget.
/// </summary>
[Trait("Category", "Slow")]
public sealed class PhotoGridVirtualizationTests
{
    [Fact]
    public async Task Grid_rows_show_every_loaded_photo_in_order_and_follow_the_width()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 250);
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);

            foreach (var width in new[] { 900d, 1400d, 2600d })
            {
                viewModel.UpdatePhotoGridWidth(width);
                var expected = PhotoGridLayout.Calculate(width, viewModel.PhotoGridMinItemWidth, viewModel.PhotoGridMaxItemWidth, viewModel.PhotoGridItemSpacing, viewModel.PhotoGridAspectRatio);
                Assert.Equal(expected.Columns, viewModel.PhotoGridColumns);
                AssertRowsMatchGroups(viewModel);
                Assert.All(viewModel.PhotoGridRows.OfType<PhotoGridTileRow>(), row => Assert.InRange(row.Tiles.Count, 1, expected.Columns));
            }

            viewModel.SetLibraryDisplayModeCommand.Execute(LibraryDisplayModes.List);
            Assert.All(viewModel.PhotoGridRows, row => Assert.True(row is PhotoGridDateRow or PhotoGridListRow));
            AssertRowsMatchGroups(viewModel);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Loading_the_next_page_adds_rows_without_resetting_the_grid()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 450);
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);
            viewModel.UpdatePhotoGridWidth(1400);
            var before = viewModel.PhotoGridRows.ToList();
            var changes = new List<NotifyCollectionChangedAction>();
            viewModel.PhotoGridRows.CollectionChanged += (_, e) => changes.Add(e.Action);

            Assert.True(await viewModel.ExtendCatalogWindowAsync(forward: true));

            Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, changes);
            // Every row before the last (possibly completed) one is the same object: realized rows are untouched.
            for (var index = 0; index < before.Count - 2; index++)
            {
                Assert.Same(before[index], viewModel.PhotoGridRows[index]);
            }

            AssertRowsMatchGroups(viewModel);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task A_thumbnail_update_changes_one_tile_and_never_the_row_list()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 60);
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);
            var rowChanges = 0;
            viewModel.PhotoGridRows.CollectionChanged += (_, _) => rowChanges++;
            var tile = viewModel.TimelineGroups[0].Items[0];
            var notifications = new List<string?>();
            tile.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

            tile.ApplyThumbnail(ThumbnailStatus.Completed, Path.Combine(root, "Cache", "Thumbnails", "small", "x.jpg"));

            Assert.Equal(0, rowChanges);
            Assert.Single(notifications);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Sliding_window_stays_bounded_and_never_skips_or_repeats_photos()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var total = LibraryShellViewModel.MaxCatalogWindowSize + 700;
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: total);
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);
            var catalog = (await new LibraryCatalogService().ListAssetsAsync(LibraryPaths.FromRoot(root), new LibraryCatalogQuery(Limit: total + 10)))
                .Select(asset => asset.AssetId)
                .ToList();
            Assert.Equal(total, catalog.Count);
            viewModel.UpdatePhotoGridWidth(1400);
            // Sliding the window (a page added at one end, one dropped at the other) never resets the whole grid.
            var resets = 0;
            viewModel.PhotoGridRows.CollectionChanged += (_, e) => resets += e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset ? 1 : 0;

            while (await viewModel.ExtendCatalogWindowAsync(forward: true))
            {
                Assert.InRange(viewModel.CatalogLoadedCount, 1, LibraryShellViewModel.MaxCatalogWindowSize);
                AssertWindowMatchesCatalog(viewModel, catalog);
                AssertRowsMatchGroups(viewModel);
            }

            Assert.False(viewModel.CanLoadMoreAssets);
            Assert.True(viewModel.CatalogPageOffset > 0);
            Assert.Equal(total, viewModel.CatalogPageOffset + viewModel.CatalogLoadedCount);

            while (await viewModel.ExtendCatalogWindowAsync(forward: false))
            {
                Assert.InRange(viewModel.CatalogLoadedCount, 1, LibraryShellViewModel.MaxCatalogWindowSize);
                AssertWindowMatchesCatalog(viewModel, catalog);
                AssertRowsMatchGroups(viewModel);
            }

            Assert.Equal(0, resets);

            Assert.Equal(0, viewModel.CatalogPageOffset);
            Assert.True(viewModel.CanLoadMoreAssets);
            AssertRowsMatchGroups(viewModel);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void Grid_layout_matches_the_wrap_panel_it_replaces()
    {
        RunOnSta(() =>
        {
            foreach (var (min, max, spacing) in new[] { (220d, 360d, 14d), (145d, 225d, 10d), (720d, 2200d, 8d) })
            {
                foreach (var width in new[] { 180d, 480d, 731d, 1024d, 1366d, 1919d, 2560d, 3840d })
                {
                    var panel = new ResponsivePhotoWrapPanel { MinItemWidth = min, MaxItemWidth = max, ItemSpacing = spacing, AspectRatio = 0.67 };
                    for (var index = 0; index < 40; index++)
                    {
                        panel.Children.Add(new Border());
                    }

                    panel.Measure(new Size(width, double.PositiveInfinity));
                    panel.Arrange(new Rect(0, 0, width, panel.DesiredSize.Height));
                    var first = panel.Children[0];
                    var columns = panel.Children.Cast<UIElement>().Count(child => child.TranslatePoint(new Point(), panel).Y == 0);
                    var layout = PhotoGridLayout.Calculate(width, min, max, spacing, 0.67);

                    Assert.Equal(columns, layout.Columns);
                    Assert.Equal(first.RenderSize.Width, layout.TileWidth);
                    Assert.Equal(first.RenderSize.Height, layout.TileHeight);
                }
            }
        });
    }

    [Fact]
    public void Thumbnail_memory_cache_stays_within_its_budget()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var files = Enumerable.Range(0, 24).Select(index => Path.Combine(folder, $"t{index}.jpg")).ToList();
            foreach (var file in files)
            {
                TestImageFactory.CreateJpeg(file);
            }

            // Decoded size of one test image (the fixture JPEG is tiny; its real size is read, not assumed).
            var probe = new System.Windows.Media.Imaging.BitmapImage();
            probe.BeginInit();
            probe.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            probe.UriSource = new Uri(files[0]);
            probe.EndInit();
            var imageBytes = (long)probe.PixelWidth * probe.PixelHeight * 4;
            var cache = new ThumbnailImageCache(budgetBytes: imageBytes * 5);
            var consumer = new Consumer();
            foreach (var file in files)
            {
                Assert.Null(cache.Get(file, consumer));
            }

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((cache.PendingCount > 0 || cache.Count == 0) && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }

            Thread.Sleep(300);
            Assert.InRange(cache.SizeBytes, imageBytes, cache.BudgetBytes);
            Assert.InRange(cache.Count, 1, 5);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void A_thumbnail_that_failed_is_reported_to_every_tile_that_asks_for_it()
    {
        // Home and the grid show the same photo with tiles of their own: the one that asks after a failed decode must be
        // told too, or it waits for a picture that never comes.
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var broken = Path.Combine(folder, "broken.jpg");
            File.WriteAllText(broken, "not a picture");
            RunOnSta(() =>
            {
                var cache = new ThumbnailImageCache();
                var first = new Consumer();
                var second = new Consumer();
                Assert.Null(cache.Get(broken, first));
                PumpUntil(() => first.Failed);
                Assert.True(first.Failed);

                Assert.Null(cache.Get(broken, second));
                PumpUntil(() => second.Failed);
                Assert.True(second.Failed);
                Assert.False(second.Ready);
            });
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void An_exception_while_decoding_one_thumbnail_fails_that_tile_and_the_next_tiles_still_load()
    {
        // T85 (Interface, 13): an exception in the grid's decode thread (out of memory, a damaged cache file) ended the
        // whole process. Now that one tile fails, the thread keeps working and the next thumbnails still arrive.
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var good = Path.Combine(folder, "good.jpg");
            TestImageFactory.CreateJpeg(good);
            RunOnSta(() =>
            {
                var calls = 0;
                var cache = new ThumbnailImageCache(ThumbnailImageCache.DefaultBudgetBytes, path =>
                {
                    if (Interlocked.Increment(ref calls) <= 2)
                    {
                        throw calls == 1 ? new OverflowException("damaged cache file") : new OutOfMemoryException();
                    }

                    var image = new System.Windows.Media.Imaging.BitmapImage();
                    image.BeginInit();
                    image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    image.UriSource = new Uri(path);
                    image.EndInit();
                    image.Freeze();
                    return image;
                });
                var first = new Consumer();
                var second = new Consumer();
                var third = new Consumer();
                Assert.Null(cache.Get(Path.Combine(folder, "a.jpg"), first));
                PumpUntil(() => first.Failed);
                Assert.Null(cache.Get(Path.Combine(folder, "b.jpg"), second));
                PumpUntil(() => second.Failed);
                Assert.Null(cache.Get(good, third));
                PumpUntil(() => third.Ready);

                Assert.True(first.Failed);
                Assert.True(second.Failed);
                Assert.True(third.Ready);
                Assert.NotNull(cache.Get(good, third));
            });
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Thread.Sleep(20);
        }
    }

    private static void AssertRowsMatchGroups(LibraryShellViewModel viewModel)
    {
        viewModel.FlushPhotoGridRows();
        var expected = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
        var shown = viewModel.PhotoGridRows.SelectMany(row => row switch
        {
            PhotoGridTileRow tileRow => tileRow.Tiles,
            PhotoGridListRow listRow => [listRow.Tile],
            _ => (IReadOnlyList<LibraryAssetTileViewModel>)[]
        }).ToList();
        Assert.Equal(expected.Select(tile => tile.AssetId), shown.Select(tile => tile.AssetId));
        Assert.Equal(viewModel.TimelineGroups.Count, viewModel.PhotoGridRows.OfType<PhotoGridDateRow>().Count());
        // Rows carry catalog positions (the window start plus the position in the window).
        var index = viewModel.CatalogPageOffset;
        foreach (var row in viewModel.PhotoGridRows)
        {
            Assert.Equal(index, row.StartIndex);
            index += row switch
            {
                PhotoGridTileRow tileRow => tileRow.Tiles.Count,
                PhotoGridListRow => 1,
                _ => 0
            };
        }
    }

    private static void AssertWindowMatchesCatalog(LibraryShellViewModel viewModel, IReadOnlyList<string> catalog)
    {
        var loaded = viewModel.TimelineGroups.SelectMany(group => group.Items).Select(tile => tile.AssetId).ToList();
        Assert.Equal(viewModel.CatalogLoadedCount, loaded.Count);
        Assert.Equal(catalog.Skip(viewModel.CatalogPageOffset).Take(loaded.Count), loaded);
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private sealed class Consumer : IThumbnailImageConsumer
    {
        public bool Ready { get; private set; }

        public bool Failed { get; private set; }

        public void OnThumbnailImageReady() => Ready = true;

        public void OnThumbnailImageFailed() => Failed = true;
    }
}
