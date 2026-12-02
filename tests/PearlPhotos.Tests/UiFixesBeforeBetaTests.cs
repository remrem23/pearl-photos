using System.Text;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.QuickView;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T91: the interface findings of the T85 review and the T07 large-library run, one test per fix.
/// </summary>
[Trait("Category", "Slow")]
public sealed class UiFixesBeforeBetaTests
{
    // Selection: Ctrl+A, the right-click menu, photos whose page is not loaded -------------------------------------------

    [Fact]
    public async Task Ctrl_A_selects_every_photo_of_the_grid_and_actions_take_them_all()
    {
        await using var library = await GridLibrary.CreateAsync(1500);
        var viewModel = library.ViewModel;
        Assert.True(viewModel.CatalogLoadedCount < 1500, "most photos are not loaded");

        Assert.True(viewModel.SelectAllInGrid());
        Assert.True(await WaitUntilAsync(() => viewModel.SelectedAssetCount == 1500), $"{viewModel.SelectedAssetCount} selected");

        // Pages loaded later show their photos as selected.
        Assert.True(await viewModel.ExtendCatalogWindowAsync(forward: true));
        Assert.All(library.LoadedTiles(), tile => Assert.True(tile.IsMultiSelected, tile.AssetId));

        await viewModel.ToggleSelectedFavoriteAsync();
        Assert.Equal(1500, (await new LibraryCatalogService().ListAssetIdsAsync(library.Paths, new LibraryCatalogQuery(IsFavorite: true))).Count);

        viewModel.SelectAllVisibleAssetsCommand.Execute(null);
        Assert.True(await WaitUntilAsync(() => viewModel.SelectedAssetCount == 1500));
        await viewModel.MoveSelectedToTrashAsync();
        Assert.Equal(1, library.Confirmations.CallCount);
        Assert.Equal(1500, (await new TrashService().ListTrashAsync(library.Paths, limit: 5000)).Count);
    }

    [Fact]
    public async Task A_select_all_that_comes_back_after_the_selection_changed_is_not_applied()
    {
        await using var library = await GridLibrary.CreateAsync(1500);
        var viewModel = library.ViewModel;

        var selecting = viewModel.SelectAllAsync();
        viewModel.ClearAssetSelection();
        await selecting;

        Assert.Equal(0, viewModel.SelectedAssetCount);
    }

    [Fact]
    public async Task A_right_click_outside_the_selection_works_on_the_photo_under_the_mouse()
    {
        await using var library = await GridLibrary.CreateAsync(60);
        var viewModel = library.ViewModel;
        var tiles = library.LoadedTiles();
        await viewModel.HandleAssetClickAsync(tiles[0], controlPressed: true, shiftPressed: false);
        await viewModel.HandleAssetClickAsync(tiles[1], controlPressed: true, shiftPressed: false);

        // Inside the selection: the menu works on the selection.
        viewModel.PrepareContextAsset(tiles[1]);
        Assert.Equal(2, viewModel.SelectedAssetCount);

        // Outside it: on the photo under the mouse, which the question names.
        viewModel.PrepareContextAsset(tiles[5]);
        Assert.Equal(0, viewModel.SelectedAssetCount);
        await viewModel.MoveSelectedToTrashAsync();

        Assert.Equal($"Move “{tiles[5].OriginalFilename}” to Trash?", library.Confirmations.LastTitle);
        Assert.Equal([tiles[5].AssetId], (await new TrashService().ListTrashAsync(library.Paths)).Select(item => item.AssetId));
    }

    [Fact]
    public async Task Move_to_trash_takes_selected_photos_whose_page_is_no_longer_loaded()
    {
        await using var library = await GridLibrary.CreateAsync(1500);
        var viewModel = library.ViewModel;
        var tiles = library.LoadedTiles();
        await viewModel.HandleAssetClickAsync(tiles[0], controlPressed: true, shiftPressed: false);
        await viewModel.HandleAssetClickAsync(tiles[1], controlPressed: true, shiftPressed: false);

        await viewModel.NavigatePhotoTimelineAsync(1400);
        Assert.DoesNotContain(tiles[0].AssetId, library.LoadedIds());

        await viewModel.MoveSelectedToTrashAsync();
        Assert.Equal(
            new[] { tiles[0].AssetId, tiles[1].AssetId }.Order(),
            (await new TrashService().ListTrashAsync(library.Paths)).Select(item => item.AssetId).Order());
    }

    // Busy, switching and restoring while something writes to the library ---------------------------------------------

    [Fact]
    public async Task A_short_refresh_that_ends_during_longer_work_leaves_Pearl_busy()
    {
        await using var library = await GridLibrary.CreateAsync(20);
        var viewModel = library.ViewModel;
        var longWork = new TaskCompletionSource();

        var running = viewModel.RunGuardedAsync(() => longWork.Task, "Long work failed");
        Assert.True(viewModel.IsBusy);
        await viewModel.RefreshAlbumsAsync();
        Assert.True(viewModel.IsBusy, "the album refresh ended, the long work did not");
        Assert.False(viewModel.OpenAnotherLibraryCommand.CanExecute(null));

        longWork.SetResult();
        await running;
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Opening_a_page_does_not_make_Pearl_busy()
    {
        await using var library = await GridLibrary.CreateAsync(20);
        var viewModel = library.ViewModel;

        // Its own load runs in the background: New album and the other commands stay open meanwhile.
        viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.NewAlbumCommand.CanExecute(null));
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Switching_and_restoring_wait_for_a_folder_being_added()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        var other = TestLibraryFactory.CreateTempLibraryPath();
        var confirmations = new CountingConfirmations();
        var viewModel = new LibraryShellViewModel(confirmationService: confirmations);
        try
        {
            Directory.CreateDirectory(source);
            for (var index = 0; index < 60; index++)
            {
                TestImageFactory.CreatePng(Path.Combine(source, $"add-{index:000}.png"), 64, 48);
            }

            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            var adding = viewModel.AddFolderInPlaceAsync();
            Assert.True(viewModel.IsLibraryIndexing);

            Assert.False(viewModel.RestoreLatestBackupCommand.CanExecute(null));
            Assert.False(viewModel.CreateNewLibraryCommand.CanExecute(null));
            await viewModel.SwitchToLibraryAsync(other, create: true);
            Assert.Equal(0, confirmations.CallCount);
            Assert.Equal(Path.GetFullPath(root), Path.GetFullPath(viewModel.CurrentLibraryPath!));
            Assert.StartsWith("A folder is being added to the library.", viewModel.SettingsNotice, StringComparison.Ordinal);

            await adding;
            Assert.False(viewModel.IsLibraryIndexing);
            Assert.True(viewModel.CreateNewLibraryCommand.CanExecute(null));
            Assert.Equal(60, viewModel.AssetCount);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
            TestLibraryFactory.DeleteTempLibrary(other);
        }
    }

    [Fact]
    public async Task A_restore_after_which_the_library_cannot_open_says_so_and_shows_no_library()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var settingsFolder = TestLibraryFactory.CreateTempLibraryPath();
        var settings = new FailingSettings(new AppSettingsService(Path.Combine(settingsFolder, "settings.json")));
        var viewModel = new LibraryShellViewModel(appSettingsService: settings, restoreBackupDialogService: new AlwaysRestore());
        try
        {
            await viewModel.OpenLibraryAsync(root);
            await viewModel.BackupDatabaseAsync();
            viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
            await viewModel.SettingsPageLoad;
            var row = Assert.Single(viewModel.DatabaseBackups);

            settings.FailNextSave = true;
            viewModel.RestoreBackupCommand.Execute(row);
            await viewModel.RestoreWork;

            Assert.False(viewModel.HasLibrary);
            Assert.Contains("Pearl could not open the library again", viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.False(LibrarySessionService.IsOpenElsewhere(LibraryPaths.FromRoot(root)), "the half-open session was closed");
            Assert.False(viewModel.IsBusy);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(settingsFolder);
        }
    }

    // Duplicates: only the copies the person saw ------------------------------------------------------------------------

    [Fact]
    public async Task Keep_one_and_keep_all_refuse_a_group_that_has_a_copy_the_person_did_not_see()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "b.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "Later/c.jpg", DuplicateTestFiles.Shared);
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var group = await DuplicateActionTests.GroupAsync(fixture);
        var keep = await fixture.AssetIdAsync("a.jpg");
        var seen = new[] { keep, await fixture.AssetIdAsync("b.jpg") };
        var actions = new DuplicateActionService(fixture.Paths, recycleBin: new FakeRecycleBin());

        var refused = await actions.KeepOneRemoveOthersAsync(group.Sha256, keep, DuplicateRemovalMode.PearlTrashOnly, confirmedCopyIds: seen);
        Assert.False(refused.Succeeded);
        Assert.Equal(DuplicateRefusal.GroupChanged, refused.Refusal);
        Assert.Empty(await new TrashService().ListTrashAsync(fixture.Paths));
        Assert.StartsWith("Pearl found another copy", LibraryShellViewModel.DescribeDuplicateRefusal(refused), StringComparison.Ordinal);

        Assert.Equal(DuplicateRefusal.GroupChanged, (await actions.KeepAllAsync(group.Sha256, confirmedCopyIds: seen)).Refusal);
        Assert.False((await DuplicateActionTests.GroupAsync(fixture)).IsDismissed);

        var all = group.Copies.Select(copy => copy.AssetId).ToList();
        Assert.True((await actions.KeepOneRemoveOthersAsync(group.Sha256, keep, DuplicateRemovalMode.PearlTrashOnly, confirmedCopyIds: all)).Succeeded);
        Assert.Equal(2, (await new TrashService().ListTrashAsync(fixture.Paths)).Count);
    }

    // "Open in Pearl" channel -------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_open_with_channel_keeps_listening_after_bytes_that_are_not_text_and_a_failing_receiver()
    {
        var name = $"PearlPhotosTest.{Guid.NewGuid():N}";
        using var channel = PathChannel.Acquire(name);
        var received = new List<string>();
        var arrived = new SemaphoreSlim(0);
        var calls = 0;
        channel.Serve(path =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new InvalidOperationException("the window was busy");
            }

            lock (received)
            {
                received.Add(path);
            }

            arrived.Release();
        });

        // Not UTF-8 (used to end the channel for the session).
        PathChannel.SendRaw(name, Frame([0xC3, 0x28, 0xFF]), TimeSpan.FromSeconds(5));
        Assert.True(PathChannel.TrySend(name, @"C:\Photos\first.jpg", TimeSpan.FromSeconds(5)));
        Assert.True(PathChannel.TrySend(name, @"C:\Photos\second.jpg", TimeSpan.FromSeconds(5)));

        Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10)));
        lock (received)
        {
            Assert.Equal([@"C:\Photos\second.jpg"], received);
        }
    }

    // Empty Trash -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Empty_trash_asks_with_the_number_it_deletes_and_leaves_what_arrives_after_the_question()
    {
        await using var library = await GridLibrary.CreateAsync(30);
        var viewModel = library.ViewModel;
        var ids = library.LoadedIds();
        foreach (var id in ids.Take(3))
        {
            await new TrashService().MoveToTrashAsync(library.Paths, id);
        }

        var lateId = ids[10];
        library.Confirmations.OnConfirm = title =>
        {
            if (title.StartsWith("Delete all", StringComparison.Ordinal))
            {
                new TrashService().MoveToTrashAsync(library.Paths, lateId).GetAwaiter().GetResult();
            }
        };

        // TrashCount was never refreshed (0): the question still counts what is in Trash now.
        await viewModel.EmptyTrashAsync();

        Assert.Equal("Delete all 3 items in Trash permanently?", library.Confirmations.LastTitle);
        Assert.Equal([lateId], (await new TrashService().ListTrashAsync(library.Paths)).Select(item => item.AssetId));
    }

    // Small things ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Show_the_kept_catalog_files_opens_their_folder()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var folders = new RecordingFolderActions();
        var files = new RecordingFileActions();
        var viewModel = new LibraryShellViewModel(folderActionService: folders, assetFileActionService: files);
        try
        {
            await viewModel.OpenLibraryAsync(root);
            viewModel.OpenRecoveryFolderCommand.Execute(null);

            var opened = Assert.Single(folders.Opened);
            Assert.True(Directory.Exists(opened), opened);
            Assert.Empty(files.Revealed);
            Assert.DoesNotContain("Could not open", viewModel.StatusMessage, StringComparison.Ordinal);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task A_menu_action_Windows_refuses_is_said_on_the_bar_without_the_crash_dialog()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        var files = new RecordingFileActions { Failure = new System.Runtime.InteropServices.COMException("The clipboard is busy.") };
        var viewModel = new LibraryShellViewModel(assetFileActionService: files);
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "menu.png"), 64, 48);
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.AddFolderInPlaceAsync();
            viewModel.UpdatePhotoGridWidth(1400);
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await viewModel.RefreshCatalogAsync();
            viewModel.PrepareContextAsset(viewModel.TimelineGroups.SelectMany(group => group.Items).Single());

            viewModel.CopyContextAssetFileCommand.Execute(null);

            Assert.Equal(1, files.Calls);
            Assert.Contains("The clipboard is busy.", viewModel.StatusMessage, StringComparison.Ordinal);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public void Open_starts_photos_and_videos_only_and_Explorer_by_its_full_path()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var program = Path.Combine(folder, "setup.exe");
            var shortcut = Path.Combine(folder, "photo.jpg.lnk");
            var photo = Path.Combine(folder, "photo.jpg");
            File.WriteAllText(program, "MZ");
            File.WriteAllText(shortcut, "L");
            TestImageFactory.CreateJpeg(photo, 32, 32);
            var started = new List<System.Diagnostics.ProcessStartInfo>();
            var service = new WindowsAssetFileActionService(started.Add);

            Assert.Throws<InvalidOperationException>(() => service.OpenFile(program));
            Assert.Throws<InvalidOperationException>(() => service.OpenFile(shortcut));
            Assert.Empty(started);

            service.OpenFile(photo);
            service.RevealInExplorer(photo);
            Assert.Equal(photo, started[0].FileName);
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), started[1].FileName);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void A_Pearl_started_beside_a_registered_one_that_is_still_there_leaves_open_with_alone()
    {
        var store = new InMemoryRegistryStore();
        new FileAssociationRegistrar(store).Register(@"D:\Pearl\PearlPhotos.Desktop.exe");

        var stillThere = new FileAssociationRegistrar(store, fileExists: _ => true);
        Assert.False(stillThere.FollowMovedExecutable(userRegistered: true, @"E:\Test copy\PearlPhotos.Desktop.exe"));
        Assert.Equal(@"D:\Pearl\PearlPhotos.Desktop.exe", stillThere.GetStatus().RegisteredExecutable);

        var moved = new FileAssociationRegistrar(store, fileExists: _ => false);
        Assert.True(moved.FollowMovedExecutable(userRegistered: true, @"E:\Pearl\PearlPhotos.Desktop.exe"));
        Assert.Equal(@"E:\Pearl\PearlPhotos.Desktop.exe", moved.GetStatus().RegisteredExecutable);
    }

    [Fact]
    public void A_photo_that_runs_out_of_memory_shows_its_failure_and_is_decoded_again_next_time()
    {
        Assert.True(QuickViewViewModel.IsDecodeFailure(new OutOfMemoryException()));
        Assert.True(QuickViewViewModel.IsDecodeFailure(new OverflowException()));

        RunOnDispatcher(async () =>
        {
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            var source = TestLibraryFactory.CreateTempLibraryPath();
            try
            {
                Directory.CreateDirectory(source);
                TestImageFactory.CreatePng(Path.Combine(source, "big.png"), 640, 480);
                await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
                var assetId = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery())).Single().AssetId;
                var attempts = 0;
                var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery())
                {
                    DecodeForTests = (path, limit) => Interlocked.Increment(ref attempts) == 1
                        ? throw new OutOfMemoryException("too big for now")
                        : OrientedImageLoader.LoadForDisplay(path, limit)
                };

                await viewer.LoadAsync(assetId);
                Assert.False(viewer.IsFinalImageShown);

                await viewer.LoadAsync(assetId);
                Assert.True(viewer.IsFinalImageShown);
                Assert.Equal(2, attempts);
            }
            finally
            {
                TestLibraryFactory.DeleteTempLibrary(paths.Root);
                TestLibraryFactory.DeleteTempLibrary(source);
            }
        });
    }

    // Helpers -----------------------------------------------------------------------------------------------------------

    private static byte[] Frame(byte[] body)
    {
        var bytes = new byte[4 + body.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes, body.Length);
        body.CopyTo(bytes, 4);
        return bytes;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++)
        {
            await Task.Delay(25);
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

    private sealed class GridLibrary : IAsyncDisposable
    {
        private GridLibrary(LibraryPaths paths, LibraryShellViewModel viewModel, CountingConfirmations confirmations)
        {
            Paths = paths;
            ViewModel = viewModel;
            Confirmations = confirmations;
        }

        public LibraryPaths Paths { get; }

        public LibraryShellViewModel ViewModel { get; }

        public CountingConfirmations Confirmations { get; }

        public static async Task<GridLibrary> CreateAsync(int count)
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            await new SyntheticLibraryBuilder().CreateAsync(root, count);
            var confirmations = new CountingConfirmations();
            var viewModel = new LibraryShellViewModel(confirmationService: confirmations);
            await viewModel.OpenLibraryAsync(root);
            viewModel.UpdatePhotoGridWidth(1400);
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            await viewModel.RefreshCatalogAsync();
            return new GridLibrary(LibraryPaths.FromRoot(root), viewModel, confirmations);
        }

        public List<LibraryAssetTileViewModel> LoadedTiles()
            => ViewModel.TimelineGroups.SelectMany(group => group.Items).ToList();

        public List<string> LoadedIds() => LoadedTiles().Select(tile => tile.AssetId).ToList();

        public async ValueTask DisposeAsync()
        {
            await ViewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
        }
    }

    private sealed class CountingConfirmations : IUserConfirmationService
    {
        public int CallCount { get; private set; }

        public string LastTitle { get; private set; } = "";

        public Action<string>? OnConfirm { get; set; }

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            CallCount++;
            LastTitle = title;
            OnConfirm?.Invoke(title);
            return true;
        }
    }

    private sealed class AlwaysRestore : IRestoreBackupDialogService
    {
        public bool Confirm(RestoreBackupDialogViewModel dialog) => true;
    }

    /// <summary>Settings whose next save of the last library fails (as when the quick viewer holds the file).</summary>
    private sealed class FailingSettings(IAppSettingsService inner) : IAppSettingsService
    {
        public bool FailNextSave { get; set; }

        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => inner.LoadAsync(cancellationToken);

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => inner.SaveAsync(settings, cancellationToken);

        public Task ResetOnboardingAsync(CancellationToken cancellationToken = default) => inner.ResetOnboardingAsync(cancellationToken);

        public Task SetLastLibraryPathAsync(string libraryPath, CancellationToken cancellationToken = default)
        {
            if (FailNextSave)
            {
                FailNextSave = false;
                throw new IOException("The settings file is in use.");
            }

            return inner.SetLastLibraryPathAsync(libraryPath, cancellationToken);
        }
    }

    private sealed class RecordingFolderActions : IFolderActionService
    {
        public List<string> Opened { get; } = [];

        public void OpenFolder(string absoluteFolderPath) => Opened.Add(absoluteFolderPath);

        public void OpenDocument(string absoluteFilePath)
        {
        }

        public void CopyText(string text)
        {
        }
    }

    private sealed class RecordingFileActions : IAssetFileActionService
    {
        public Exception? Failure { get; init; }

        public int Calls { get; private set; }

        public List<string> Revealed { get; } = [];

        public void OpenFile(string absoluteFilePath) => Act();

        public void RevealInExplorer(string absoluteFilePath)
        {
            Act();
            Revealed.Add(absoluteFilePath);
        }

        public void CopyFileToClipboard(string absoluteFilePath) => Act();

        public void CopyPathToClipboard(string absoluteFilePath) => Act();

        public string ExportCopy(string absoluteFilePath, string destinationFolder, string preferredFilename)
        {
            Act();
            return absoluteFilePath;
        }

        private void Act()
        {
            Calls++;
            if (Failure is not null)
            {
                throw Failure;
            }
        }
    }
}
