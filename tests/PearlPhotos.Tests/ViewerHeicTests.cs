using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// HEIC in the library viewer (T70): it took the medium thumbnail for the final picture, so every HEIC stayed a small,
/// soft picture smaller than Fit, whatever waited. The thumbnail is only the first picture, in the photo's own shape and
/// at the photo's Fit size; the photo itself follows by itself.
/// </summary>
[Collection("WPF design captures")]
public sealed class ViewerHeicTests
{
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Orientation", "iphone-style-irot-exif6.heic");

    [Fact]
    public void The_final_picture_of_a_HEIC_is_the_photo_not_its_thumbnail()
        => Run(async (viewer, assetId, _) =>
        {
            // The thumbnail is made a wrong shape here, so whichever picture the viewer ends on can be told apart.
            await viewer.LoadAsync(assetId);
            var thumbnailPath = viewer.Asset!.MediumThumbnailPath!;
            Assert.NotNull(thumbnailPath);
            TestImageFactory.CreatePng(thumbnailPath, 200, 200);
            await viewer.LoadAsync(assetId);

            var shown = Assert.IsAssignableFrom<BitmapSource>(viewer.DisplayImageSource);
            Assert.True(viewer.IsFinalImageShown);
            Assert.Equal(viewer.Asset.AbsoluteLibraryPath, viewer.DisplayImagePath);
            Assert.NotEqual(shown.PixelWidth, shown.PixelHeight);
        });

    [Fact]
    public void A_photo_this_PC_cannot_decode_stays_on_its_thumbnail_with_no_failure()
        => Run(async (viewer, assetId, _) =>
        {
            await viewer.LoadAsync(assetId);
            viewer.DecodeForTests = (path, limit) => path.EndsWith(".heic", StringComparison.OrdinalIgnoreCase)
                ? throw new NotSupportedException("no decoder here")
                : OrientedImageLoader.LoadForDisplay(path, limit);
            await viewer.LoadAsync(assetId);

            Assert.NotNull(viewer.DisplayImageSource);
            Assert.True(viewer.IsFinalImageShown);
        });

    private static void Run(Func<ViewerViewModel, string, LibraryPaths, Task> test)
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
                var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
                var source = TestLibraryFactory.CreateTempLibraryPath();
                try
                {
                    Directory.CreateDirectory(source);
                    File.Copy(Fixture, Path.Combine(source, "IMG_0001.HEIC"));
                    await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
                    var assetId = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery())).Single().AssetId;
                    await using (var thumbnails = new ThumbnailService(paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
                    {
                        await thumbnails.StartAsync();
                        await thumbnails.RequestAsync(assetId, ThumbnailVariant.Medium, ThumbnailPriority.Visible).WaitAsync(TimeSpan.FromSeconds(60));
                    }

                    await test(new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery()), assetId, paths);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    TestLibraryFactory.DeleteTempLibrary(paths.Root);
                    TestLibraryFactory.DeleteTempLibrary(source);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "the viewer test did not finish");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}
