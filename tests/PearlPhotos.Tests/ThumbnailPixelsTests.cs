using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T98: scrolling the grid made 40 to 60 full garbage collections in 10 s. Every thumbnail the service found already
/// made threw away the tile's decoded picture (it was read again, several times a second for every tile on screen), and
/// every decoded picture was a new WPF bitmap, which adds memory pressure. Now a tile keeps its picture, and a grid tile
/// copies pixels into a bitmap of its own instead of getting a new one.
/// </summary>
public sealed class ThumbnailPixelsTests
{
    [Fact]
    public void A_thumbnail_the_service_found_already_made_keeps_the_tiles_decoded_picture()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, "small.png");
            TestImageFactory.CreatePng(file, 256, 192);
            RunOnSta(() =>
            {
                var tile = new LibraryAssetTileViewModel(View("t98-tile"), LibraryPaths.FromRoot(folder));
                tile.ApplyThumbnail(ThumbnailStatus.Completed, file);
                Assert.Null(tile.ThumbnailPixels);
                PumpUntil(() => tile.ThumbnailPixels is not null);
                var pixels = tile.ThumbnailPixels!;
                Assert.Equal((256, 192), (pixels.PixelWidth, pixels.PixelHeight));

                // The tile on screen asked again; the service found the same file: the picture stays decoded.
                tile.ApplyThumbnail(ThumbnailStatus.Completed, file, fileWritten: false);
                Assert.Same(pixels, ThumbnailImageCache.Shared.PeekPixels(file));
                Assert.False(pixels.IsReleased);

                // A thumbnail written again at the same path: the decoded copy is stale and goes.
                tile.ApplyThumbnail(ThumbnailStatus.Completed, file);
                Assert.Null(ThumbnailImageCache.Shared.PeekPixels(file));
                Assert.True(pixels.IsReleased);
            });
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public async Task The_service_says_when_a_thumbnail_was_already_there()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreateJpeg(Path.Combine(root, "a.jpg"), 640, 480));
        await using var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false });
        await service.StartAsync();
        var assetId = await fixture.AssetIdAsync("a.jpg");

        var made = await service.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(TimeSpan.FromSeconds(60));
        var again = await service.RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(ThumbnailStatus.Completed, made.Status);
        Assert.False(made.FromCache);
        Assert.Equal(ThumbnailStatus.Completed, again.Status);
        Assert.True(again.FromCache);
        Assert.Equal(made.AbsolutePath, again.AbsolutePath);
    }

    [Fact]
    public void A_tile_brush_keeps_one_bitmap_and_shows_each_photo_in_it()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var landscape = Path.Combine(folder, "landscape.png");
            var portrait = Path.Combine(folder, "portrait.png");
            TestImageFactory.CreatePng(landscape, 256, 192);
            TestImageFactory.CreatePng(portrait, 144, 256);
            RunOnSta(() =>
            {
                var cache = new ThumbnailImageCache();
                var consumer = new Consumer();
                cache.GetPixels(landscape, consumer);
                cache.GetPixels(portrait, consumer);
                PumpUntil(() => cache.PeekPixels(landscape) is not null && cache.PeekPixels(portrait) is not null);
                var first = cache.PeekPixels(landscape)!;
                var second = cache.PeekPixels(portrait)!;

                var brush = new ImageBrush { Stretch = Stretch.UniformToFill };
                ThumbnailBrush.SetPixels(brush, first);
                var bitmap = Assert.IsType<WriteableBitmap>(brush.ImageSource);
                Assert.Equal(new Rect(0, 0, 256, 192), brush.Viewbox);
                Assert.Equal(BrushMappingMode.Absolute, brush.ViewboxUnits);
                Assert.Equal(TopLeftPixel(cache.ToBitmap(first)!), TopLeftPixel(bitmap));

                // The next photo of a recycled tile goes into the same bitmap.
                ThumbnailBrush.SetPixels(brush, second);
                Assert.Same(bitmap, brush.ImageSource);
                Assert.Equal(new Rect(0, 0, 144, 256), brush.Viewbox);
                Assert.Equal(TopLeftPixel(cache.ToBitmap(second)!), TopLeftPixel(bitmap));

                ThumbnailBrush.SetPixels(brush, null);
                Assert.Null(brush.ImageSource);
            });
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void Pixels_that_left_the_cache_are_never_shown_and_their_buffer_is_used_again()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var files = Enumerable.Range(0, 6).Select(index =>
            {
                var file = Path.Combine(folder, $"p{index}.png");
                TestImageFactory.CreatePng(file, 256, 192);
                return file;
            }).ToList();
            RunOnSta(() =>
            {
                // Room for two decoded thumbnails: the others push the first ones out.
                var cache = new ThumbnailImageCache(budgetBytes: 2L * 256 * 192 * 4);
                var consumer = new Consumer();
                cache.GetPixels(files[0], consumer);
                PumpUntil(() => cache.PeekPixels(files[0]) is not null);
                var first = cache.PeekPixels(files[0])!;
                var reused = false;
                foreach (var file in files.Skip(1))
                {
                    cache.GetPixels(file, consumer);
                    PumpUntil(() => cache.PeekPixels(file) is not null);
                    reused |= ReferenceEquals(cache.PeekPixels(file)?.Buffer, first.Buffer);
                }

                Assert.True(first.IsReleased);
                Assert.Null(cache.PeekPixels(files[0]));
                Assert.True(reused, "a later thumbnail was decoded into the first one's buffer");

                var brush = new ImageBrush();
                ThumbnailBrush.SetPixels(brush, first);
                Assert.Null(brush.ImageSource);
            });
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void The_window_shows_UI_Automation_only_the_pages_on_screen()
        => RunOnSta(() =>
        {
            var shown = new Button { Content = "Shown page button" };
            var hiddenButton = new Button { Content = "Hidden page button" };
            var hidden = new Border { Child = new StackPanel { Children = { hiddenButton } } };
            var pages = new VisiblePagesGrid { Children = { shown, hidden } };
            var window = new Window
            {
                Content = pages,
                Width = 300,
                Height = 200,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20_000,
                Top = -20_000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            window.Show();
            try
            {
                hidden.Visibility = Visibility.Collapsed;
                window.UpdateLayout();
                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(pages);
                var children = peer.GetChildren();
                Assert.Single(children);
                Assert.Same(shown, ((System.Windows.Automation.Peers.UIElementAutomationPeer)children[0]).Owner);

                hidden.Visibility = Visibility.Visible;
                window.UpdateLayout();
                peer.ResetChildrenCache();
                Assert.Equal(2, peer.GetChildren().Count);
            }
            finally
            {
                window.Close();
            }
        });

    private static uint TopLeftPixel(BitmapSource bitmap)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
        return BitConverter.ToUInt32(pixel);
    }

    private static LibraryAssetView View(string id)
    {
        var date = new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero);
        return new LibraryAssetView(
            id, MediaType.Photo, $"{id}.jpg", $"{id}.jpg", $"Originals/{id}.jpg", null, 1024, date, date, 100, 100, null,
            null, null, null, null, null, null, null, null, null, false, false, false, null,
            ThumbnailStatus.Pending, null, ThumbnailStatus.Pending, null, date);
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(20);
        }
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
        public void OnThumbnailImageReady()
        {
        }

        public void OnThumbnailImageFailed()
        {
        }
    }
}
