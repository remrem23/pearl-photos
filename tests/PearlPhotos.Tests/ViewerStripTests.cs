using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T107: the strip under the viewer stands on the opened photo at once (it showed photos of another day until the first
/// arrow), and a portrait photo shows the middle of its frame, as a grid tile does (it showed only its top).
/// </summary>
public sealed class ViewerStripTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public void The_strip_stands_on_the_opened_photo_at_once()
        => Run(photoCount: 60, portrait: false, async (paths, ids) =>
        {
            // As the app opens it: the photo is loaded first, the window shows it after.
            var opened = ids[35];
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
            await viewer.LoadAsync(opened);
            var window = Show(viewer);
            try
            {
                await ViewerLiveTests.SettleAsync();
                await ViewerLiveTests.SettleAsync();
                AssertCurrentInView(window, viewer, opened);

                // Another photo far away (the strip is built again around it): there too.
                var far = ids[2];
                await viewer.LoadAsync(far);
                await ViewerLiveTests.SettleAsync();
                AssertCurrentInView(window, viewer, far);
            }
            finally
            {
                window.Close();
            }
        });

    [Trait("Category", "Slow")]
    [Fact]
    public void A_portrait_photo_shows_the_middle_of_its_frame_in_the_strip()
        => Run(photoCount: 1, portrait: true, async (paths, ids) =>
        {
            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
            await viewer.LoadAsync(ids[0]);
            var window = Show(viewer);
            try
            {
                await ViewerLiveTests.SettleAsync();
                var item = (FrameworkElement)window.FilmstripList.ItemContainerGenerator.ContainerFromIndex(0);
                Assert.NotNull(item);
                var bitmap = new RenderTargetBitmap((int)item.ActualWidth, (int)item.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(item);
                var pixel = new byte[4];
                bitmap.CopyPixels(new Int32Rect((int)item.ActualWidth / 2, (int)item.ActualHeight / 2, 1, 1), pixel, 4, 0);

                // The frame is red at the top, green in the middle and blue at the bottom: the middle is what shows.
                var (blue, green, red) = (pixel[0], pixel[1], pixel[2]);
                Assert.True(green > 150 && red < 100 && blue < 100, $"middle of the strip item is R{red} G{green} B{blue}, not the green middle of the photo");
            }
            finally
            {
                window.Close();
            }
        });

    private static void AssertCurrentInView(ViewerWindow window, ViewerViewModel viewer, string assetId)
    {
        var index = viewer.FilmstripItems.ToList().FindIndex(item => item.AssetId == assetId);
        Assert.True(index >= 0, "the opened photo is in the strip");
        Assert.True(viewer.FilmstripItems[index].IsCurrent);
        var scroller = FindDescendant<ScrollViewer>(window.FilmstripList)!;
        var container = window.FilmstripList.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        Assert.True(container is not null, $"item {index} of {viewer.FilmstripItems.Count} not realized; strip offset {scroller.HorizontalOffset:0.#} of {scroller.ScrollableWidth:0.#}, viewport {scroller.ViewportWidth:0.#}, scrolls by items: {scroller.CanContentScroll}");
        var left = container!.TransformToVisual(scroller).Transform(new Point(0, 0)).X;
        Assert.True(left >= 0 && left + container.ActualWidth <= scroller.ActualWidth + 1,
            $"the opened photo (item {index} of {viewer.FilmstripItems.Count}) is at x = {left:0} in a strip {scroller.ActualWidth:0} wide");
    }

    private static ViewerWindow Show(ViewerViewModel viewer)
    {
        var window = new ViewerWindow
        {
            DataContext = viewer,
            Width = 1400,
            Height = 860,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    private static void Run(int photoCount, bool portrait, Func<LibraryPaths, IReadOnlyList<string>, Task> test)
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
                LibraryPaths? paths = null;
                var source = TestLibraryFactory.CreateTempLibraryPath();
                try
                {
                    ViewerLiveTests.EnsureApplicationResources();
                    paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
                    Directory.CreateDirectory(source);
                    for (var index = 0; index < photoCount; index++)
                    {
                        var file = Path.Combine(source, $"IMG_{index:0000}.png");
                        if (portrait)
                        {
                            WriteBands(file, 300, 600);
                        }
                        else
                        {
                            TestImageFactory.CreatePng(file, 64 + index, 48);
                        }

                        File.SetLastWriteTimeUtc(file, new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(index));
                    }

                    await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
                    var ids = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 500)))
                        .Select(asset => asset.AssetId)
                        .ToList();
                    Assert.Equal(photoCount, ids.Count);
                    await test(paths, ids);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    if (paths is not null)
                    {
                        TestLibraryFactory.DeleteTempLibrary(paths.Root);
                    }

                    TestLibraryFactory.DeleteTempLibrary(source);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "the viewer test did not finish");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    /// <summary>A portrait PNG: red top third, green middle, blue bottom.</summary>
    private static void WriteBands(string path, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var (r, g, b) = y < height / 3 ? (255, 0, 0) : y < height * 2 / 3 ? (0, 255, 0) : (0, 0, 255);
            for (var x = 0; x < width; x++)
            {
                var offset = ((y * width) + x) * 4;
                pixels[offset] = (byte)b;
                pixels[offset + 1] = (byte)g;
                pixels[offset + 2] = (byte)r;
                pixels[offset + 3] = 255;
            }
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }
}
