using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T105: the thumbnail service is not asked again, at every scroll, for tiles it already answered for (each ask read the
/// catalog and looked at the original, maybe on a hard disk). T104: the iPhone import folder hint, and choosing photos
/// for an album keeps them through a right click.
/// </summary>
public sealed class ThumbsOnScreenTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public void Scrolling_back_and_forth_over_ready_tiles_does_not_ask_the_service_again()
        => RunOnDispatcher(async () =>
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var source = TestLibraryFactory.CreateTempLibraryPath();
            var viewModel = new LibraryShellViewModel();
            try
            {
                Directory.CreateDirectory(source);
                for (var index = 0; index < 12; index++)
                {
                    TestImageFactory.CreatePng(Path.Combine(source, $"tile-{index:00}.png"), 320, 240);
                }

                await viewModel.OpenLibraryAsync(root);
                viewModel.ImportSourcePath = source;
                await viewModel.AddFolderInPlaceAsync();
                viewModel.UpdatePhotoGridWidth(1400);
                viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                await viewModel.RefreshCatalogAsync();
                var ids = viewModel.TimelineGroups.SelectMany(group => group.Items).Select(tile => tile.AssetId).ToList();
                Assert.Equal(12, ids.Count);

                // On screen for the first time: the service makes the thumbnails (or finds them made) and says so.
                viewModel.ReportViewport(ids.Take(8).ToList(), ids.Skip(8).ToList(), isNearTop: true);
                Assert.True(await WaitUntilAsync(() => viewModel.TimelineGroups.SelectMany(group => group.Items).All(tile => tile.HasThumbnail)));
                await Task.Delay(300);
                var settled = viewModel.GetThumbnailServiceStats()!;

                // Back and forth over the same tiles: nothing goes to the service any more.
                for (var pass = 0; pass < 6; pass++)
                {
                    viewModel.ReportViewport(pass % 2 == 0 ? ids.Skip(4).ToList() : ids.Take(8).ToList(), ids, isNearTop: pass % 2 == 1);
                    await Task.Delay(50);
                }

                await Task.Delay(300);
                var after = viewModel.GetThumbnailServiceStats()!;
                Assert.Equal(settled.CacheHits, after.CacheHits);
                Assert.Equal(settled.Generated, after.Generated);
                Assert.Equal(0, after.Queued);

                // A tile whose cache file went missing is asked for again.
                var tile = viewModel.TimelineGroups.SelectMany(group => group.Items).First();
                viewModel.UnsettleThumbnail(tile.AssetId);
                viewModel.ReportViewport([tile.AssetId], [], isNearTop: true);
                Assert.True(await WaitUntilAsync(() => viewModel.GetThumbnailServiceStats()!.CacheHits + viewModel.GetThumbnailServiceStats()!.Generated
                                                       > after.CacheHits + after.Generated));
            }
            finally
            {
                await viewModel.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(root);
                TestLibraryFactory.DeleteTempLibrary(source);
            }
        });

    [Fact]
    public async Task An_iPhone_folder_inside_a_photo_folder_takes_the_imports_calmly()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var photos = TestLibraryFactory.CreateTempLibraryPath();
        var picker = new Picker();
        var viewModel = new LibraryShellViewModel(folderPickerService: picker);
        try
        {
            Directory.CreateDirectory(photos);
            TestImageFactory.CreatePng(Path.Combine(photos, "a.png"), 64, 48);
            var iphone = Directory.CreateDirectory(Path.Combine(photos, "iPhone")).FullName;
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = photos;
            await viewModel.AddFolderInPlaceAsync();
            var before = viewModel.IPhoneDestinationFolderPath;
            var name = Path.GetFileName(photos);

            picker.Next = iphone;
            await viewModel.ChooseIPhoneDestinationFolderAsync();

            // T127 (the owner): no refusal: the photo folder takes the imports into its iPhone folder, said calmly.
            Assert.Equal($"Photos will go to {iphone} — it's already in the library.", viewModel.NoticeText);
            Assert.False(viewModel.IsNoticeError);
            Assert.Equal(iphone, viewModel.IPhoneDestinationFolderPath, ignoreCase: true);
            _ = before;
            _ = name;
            Assert.DoesNotContain(await new LibraryFolderService().ListAsync(LibraryPaths.FromRoot(root)), folder => folder.RootPath.EndsWith("iPhone", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("iPhone", (await new LibraryFolderService().ListAsync(LibraryPaths.FromRoot(root))).Single(folder => folder.IsDefaultImportDestination).ImportSubfolder);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(photos);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Choosing_photos_for_an_album_keeps_them_through_a_right_click_elsewhere()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        await new SyntheticLibraryBuilder().CreateAsync(root, 40);
        var viewModel = new LibraryShellViewModel(confirmationService: new Yes());
        try
        {
            var paths = LibraryPaths.FromRoot(root);
            await viewModel.OpenLibraryAsync(root);
            viewModel.UpdatePhotoGridWidth(1400);
            var album = await new DesktopLibraryCoordinator().CreateAlbumAsync(paths, "Trip");
            viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
            await viewModel.RefreshAlbumsAsync();
            viewModel.AddPhotosToAlbumCommand.Execute(viewModel.Albums.Single());
            await viewModel.RefreshCatalogAsync();
            Assert.True(viewModel.IsAddingPhotosToAlbum);
            var tiles = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
            await viewModel.HandleAssetClickAsync(tiles[0], controlPressed: true, shiftPressed: false);
            await viewModel.HandleAssetClickAsync(tiles[1], controlPressed: true, shiftPressed: false);

            // A right click on another photo: the two stay chosen, and its menu's Trash takes only that photo.
            viewModel.PrepareContextAsset(tiles[5]);
            Assert.Equal(2, viewModel.SelectedAssetCount);
            await viewModel.MoveSelectedToTrashAsync();
            Assert.Equal([tiles[5].AssetId], (await new TrashService().ListTrashAsync(paths)).Select(item => item.AssetId));
            Assert.Equal(2, viewModel.SelectedAssetCount);
            viewModel.EndContextMenu();

            await ((AsyncRelayCommand)viewModel.AddChosenPhotosToAlbumCommand).ExecuteAsync();
            var inAlbum = await new LibraryCatalogService().ListAssetIdsAsync(paths, new LibraryCatalogQuery(AlbumId: album.AlbumId));
            Assert.Equal(new[] { tiles[0].AssetId, tiles[1].AssetId }.Order(), inAlbum.Order());
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 300 && !condition(); attempt++)
        {
            await Task.Delay(50);
        }

        return condition();
    }

    private static void RunOnDispatcher(Func<Task> test)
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
                try
                {
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private sealed class Picker : IFolderPickerService
    {
        public string? Next { get; set; }

        public string? PickFolder(string? initialPath = null, string? title = null) => Next;
    }

    private sealed class Yes : IUserConfirmationService
    {
        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null) => true;
    }
}
