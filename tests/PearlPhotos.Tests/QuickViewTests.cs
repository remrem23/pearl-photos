using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.QuickView;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>T57a: Pearl opens a photo from Explorer in the quick viewer (D21), without touching the library.</summary>
[Trait("Category", "Slow")]
public sealed class QuickViewTests
{
    private static string FixturePath(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    [Theory]
    [InlineData(@"C:\Users\Pat\Pictures\Summer trip\IMG 0001.jpg")]
    [InlineData(@"C:\Фото\Отпуск 2024\Море.HEIC")]
    [InlineData(@"C:\Photos\🏖️ beach\🌅 sunset.jpg")]
    [InlineData(@"\\server\share\Photos\IMG_0002.jpg")]
    public void A_file_argument_opens_the_quick_viewer_with_its_full_path(string path)
    {
        var options = DesktopStartupOptions.Parse([path]);

        Assert.True(options.IsQuickView);
        Assert.Equal(path, options.OpenFilePath);
        Assert.Null(options.LibraryPath);
    }

    [Fact]
    public void A_path_longer_than_260_characters_is_kept_whole()
    {
        var folder = string.Join('\\', Enumerable.Range(0, 12).Select(index => $"Folder number {index:00} with a long name"));
        var path = $@"C:\{folder}\IMG_0001.jpg";
        Assert.True(path.Length > 260);

        var options = DesktopStartupOptions.Parse([path]);

        Assert.Equal(path, options.OpenFilePath);
        Assert.True(options.IsQuickView);
    }

    [Fact]
    public void Without_a_file_Pearl_starts_as_before_and_developer_runs_never_become_the_quick_viewer()
    {
        Assert.False(DesktopStartupOptions.Parse([]).IsQuickView);
        Assert.False(DesktopStartupOptions.Parse(["--library", @"C:\Pearl Library"]).IsQuickView);
        Assert.Equal(@"C:\Pearl Library", DesktopStartupOptions.Parse(["--library", @"C:\Pearl Library"]).LibraryPath);
        Assert.False(DesktopStartupOptions.Parse(["--smoke-exit", @"C:\a.jpg"]).IsQuickView);
        Assert.False(DesktopStartupOptions.Parse(["--wheel-benchmark-window", "800x600"]).IsQuickView);

        var reveal = DesktopStartupOptions.Parse(["--reveal", @"C:\Photos\IMG_0001.jpg"]);
        Assert.False(reveal.IsQuickView);
        Assert.Equal(@"C:\Photos\IMG_0001.jpg", reveal.RevealPath);
    }

    [Fact]
    public void Paths_are_normalized_and_anything_that_is_not_a_path_is_refused()
    {
        Assert.Equal(@"C:\Photos\a b.jpg", QuickViewPath.Normalize("\"C:\\Photos\\a b.jpg"));
        Assert.Equal(@"C:\Photos\a b.jpg", QuickViewPath.Normalize(@"C:\Photos\Other\..\a b.jpg"));
        Assert.Equal(@"C:\Photos\Море.jpg", QuickViewPath.Normalize("file:///C:/Photos/%D0%9C%D0%BE%D1%80%D0%B5.jpg"));
        Assert.Null(QuickViewPath.Normalize(""));
        Assert.Null(QuickViewPath.Normalize("--library"));
        Assert.Null(QuickViewPath.Normalize("C:\\Photos\\a.jpg\nC:\\b.jpg"));
        Assert.Null(QuickViewPath.Normalize(@"C:\Photos\"));

        Assert.True(QuickViewPath.IsAcceptableMessage(@"C:\Photos\IMG_0001.jpg"));
        Assert.True(QuickViewPath.IsAcceptableMessage(@"\\server\share\Фото\🌅.jpg"));
        Assert.False(QuickViewPath.IsAcceptableMessage("--reveal C:\\a.jpg"));
        Assert.False(QuickViewPath.IsAcceptableMessage("delete C:\\a.jpg"));
        Assert.False(QuickViewPath.IsAcceptableMessage(@"Photos\a.jpg"));
        Assert.False(QuickViewPath.IsAcceptableMessage("C:\\a.jpg\r\nC:\\b.jpg"));
        Assert.False(QuickViewPath.IsAcceptableMessage(@"C:\Photos\..\Windows\a.jpg"));
    }

    [Fact]
    public void A_missing_or_unsupported_file_gets_a_message_instead_of_a_crash()
    {
        var folder = CreateTempFolder();
        try
        {
            var notes = Path.Combine(folder, "notes.txt");
            File.WriteAllText(notes, "not a photo");
            var missing = QuickViewPath.Check(Path.Combine(folder, "gone.jpg"));
            var unsupported = QuickViewPath.Check(notes);

            Assert.Equal(QuickViewFileState.NotFound, missing.State);
            Assert.Equal("This file isn't there any more", missing.Title);
            Assert.Equal(QuickViewFileState.Unsupported, unsupported.State);
            Assert.Equal(QuickViewFileState.Unsupported, QuickViewPath.Check(folder).State);

            var viewModel = new QuickViewViewModel(_ => { });
            viewModel.Open(Path.Combine(folder, "gone.jpg"));
            Assert.True(viewModel.HasError);
            Assert.Equal("This file isn't there any more", viewModel.ErrorTitle);
            Assert.False(viewModel.OpenInPearlCommand.CanExecute(null));
            Assert.False(viewModel.NextCommand.CanExecute(null));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Neighbours_are_in_Explorer_order_by_name()
    {
        var names = new[] { "IMG_10.jpg", "IMG_2.jpg", "img_1.JPG", "IMG_2a.jpg", "Beach.png", "IMG_100.heic", "clip 3.mp4", "clip 20.mov" };
        var folder = @"C:\Photos";
        var list = QuickViewFolder.Arrange(names.Select(name => Path.Combine(folder, name)).ToArray(), Path.Combine(folder, "IMG_10.jpg"));

        Assert.Equal(
            ["Beach.png", "clip 3.mp4", "clip 20.mov", "img_1.JPG", "IMG_2.jpg", "IMG_2a.jpg", "IMG_10.jpg", "IMG_100.heic"],
            list.Items.Select(item => item.Name));
        Assert.Equal("IMG_10.jpg", list.Items[list.Index].Name);
        Assert.Equal(QuickViewKind.Video, list.Items[1].Kind);
        Assert.True(ExplorerNameComparer.Instance.Compare("IMG_2", "IMG_10") < 0);
    }

    [Fact]
    public void A_Live_Photo_is_one_item_and_its_movie_opened_by_itself_stays()
    {
        var folder = @"C:\Photos";
        var files = new[] { "IMG_0001.HEIC", "IMG_0001.MOV", "IMG_0002.JPG", "IMG_0003.mov" }.Select(name => Path.Combine(folder, name)).ToArray();

        var fromStill = QuickViewFolder.Arrange(files, files[0]);
        Assert.Equal(["IMG_0001.HEIC", "IMG_0002.JPG", "IMG_0003.mov"], fromStill.Items.Select(item => item.Name));
        Assert.Equal(files[1], fromStill.Items[0].MotionPath);

        var fromMovie = QuickViewFolder.Arrange(files, files[1]);
        Assert.Contains(fromMovie.Items, item => item.Name == "IMG_0001.MOV");
        Assert.Equal("IMG_0001.MOV", fromMovie.Items[fromMovie.Index].Name);
    }

    [Fact]
    public void The_folder_list_takes_only_supported_files_of_the_folder_itself()
    {
        var folder = CreateTempFolder();
        try
        {
            TestImageFactory.CreateJpeg(Path.Combine(folder, "IMG_2.jpg"), 32, 24);
            TestImageFactory.CreateJpeg(Path.Combine(folder, "IMG_10.jpg"), 32, 24);
            TestImageFactory.CreatePng(Path.Combine(folder, "Inside", "IMG_1.png"), 32, 24);
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "not media");
            var hidden = Path.Combine(folder, "IMG_3.jpg");
            TestImageFactory.CreateJpeg(hidden, 32, 24);
            File.SetAttributes(hidden, FileAttributes.Hidden);

            var list = QuickViewFolder.Build(Path.Combine(folder, "IMG_10.jpg"));

            Assert.Equal(["IMG_2.jpg", "IMG_10.jpg"], list.Items.Select(item => item.Name));
            Assert.Equal(1, list.Index);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void A_folder_of_10000_files_is_listed_quickly()
    {
        var folder = CreateTempFolder();
        try
        {
            for (var index = 0; index < 10_000; index++)
            {
                File.WriteAllBytes(Path.Combine(folder, $"IMG_{index}.jpg"), []);
            }

            var load = MachineLoad.Start();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var list = QuickViewFolder.Build(Path.Combine(folder, "IMG_5000.jpg"));
            stopwatch.Stop();

            Assert.Equal(10_000, list.Items.Count);
            Assert.Equal("IMG_5000.jpg", list.Items[list.Index].Name);
            Assert.Equal("IMG_4999.jpg", list.Items[list.Index - 1].Name);
            // Listed in the background while the first photo is already on screen; still well under a second.
            Assert.True(stopwatch.ElapsedMilliseconds < 2000, $"Listing took {stopwatch.ElapsedMilliseconds} ms. {load.Describe()}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task The_viewer_shows_the_first_photo_before_the_folder_is_listed_and_walks_it_with_arrows()
    {
        var folder = CreateTempFolder();
        try
        {
            TestImageFactory.CreatePng(Path.Combine(folder, "IMG_1.png"), 64, 48);
            TestImageFactory.CreatePng(Path.Combine(folder, "IMG_2.png"), 40, 30);
            var release = new ManualResetEventSlim();
            var viewModel = new QuickViewViewModel(_ => { }, listFolder: (path, token) =>
            {
                release.Wait(TimeSpan.FromSeconds(10), token);
                return QuickViewFolder.Build(path, token);
            });
            var shown = new TaskCompletionSource();
            viewModel.FirstImageShown += (_, _) => shown.TrySetResult();

            viewModel.Open(Path.Combine(folder, "IMG_1.png"));
            await shown.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(viewModel.ImageSource);
            Assert.Equal(64, viewModel.ImagePixelWidth);
            Assert.False(viewModel.IsFolderListed);
            Assert.False(viewModel.NextCommand.CanExecute(null));

            release.Set();
            await WaitUntilAsync(() => viewModel.IsFolderListed);
            Assert.Equal("1 of 2", viewModel.PositionText);
            Assert.True(viewModel.NextCommand.CanExecute(null));

            viewModel.RotateRightCommand.Execute(null);
            Assert.Equal(90, viewModel.RotationDegrees);
            viewModel.NextCommand.Execute(null);
            await WaitUntilAsync(() => viewModel.ImagePixelWidth == 40);
            Assert.Equal("IMG_2.png", viewModel.Title);
            Assert.Equal(0, viewModel.RotationDegrees);
            Assert.False(viewModel.NextCommand.CanExecute(null));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Heic_is_shown_upright_from_the_file_in_memory()
    {
        var image = QuickViewImageLoader.Load(FixturePath("Heic", "synthetic-irot-exif6.heic"), 3840);

        Assert.Equal(32, image.Image.PixelWidth);
        Assert.Equal(64, image.Image.PixelHeight);
        var pixels = new byte[4];
        image.Image.CopyPixels(new System.Windows.Int32Rect(16, 8, 1, 1), pixels, 4, 0);
        Assert.True(pixels[2] > 200 && pixels[0] < 60, "Red is on top once the photo is upright.");
    }

    [Fact]
    public async Task Viewing_a_folder_writes_nothing_to_the_folder_or_the_library()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_1.jpg"), 64, 48);
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_2.jpg"), 64, 48);
            File.Copy(FixturePath("Heic", "synthetic-irot-exif6.heic"), Path.Combine(root, "IMG_3.heic"));
            File.Copy(FixturePath("Video", "rotated-h264.mov"), Path.Combine(root, "IMG_4.mov"));
        });
        var outside = CreateTempFolder();
        try
        {
            TestImageFactory.CreateJpeg(Path.Combine(outside, "Elsewhere.jpg"), 64, 48);
            // Nobody has the catalog open: no -wal or -shm beside it, and reading must not create them.
            SqliteRelease();
            var libraryBefore = Snapshot(fixture.Paths.Root);
            var folderBefore = Snapshot(fixture.SourceRoot);
            var outsideBefore = Snapshot(outside);

            var viewModel = new QuickViewViewModel(_ => { }, (file, token) => LibraryFileLookup.FindAsync(fixture.Paths.Root, file, token));
            viewModel.Open(Path.Combine(fixture.SourceRoot, "IMG_1.jpg"));
            await WaitUntilAsync(() => viewModel.IsFolderListed && viewModel.ImageSource is not null);
            await WaitUntilAsync(() => viewModel.LibraryMatch.State == LibraryFileState.InLibrary);
            for (var step = 0; step < 3; step++)
            {
                viewModel.NextCommand.Execute(null);
            }

            await WaitUntilAsync(() => viewModel.IsVideo);
            viewModel.Open(Path.Combine(outside, "Elsewhere.jpg"));
            await WaitUntilAsync(() => viewModel.LibraryMatch.State == LibraryFileState.NotInLibrary);

            Assert.Equal(libraryBefore, Snapshot(fixture.Paths.Root));
            Assert.Equal(folderBefore, Snapshot(fixture.SourceRoot));
            Assert.Equal(outsideBefore, Snapshot(outside));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task The_library_lookup_finds_the_photo_its_folder_or_neither_and_never_fails()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "Trip", "IMG_1.jpg"), 64, 48);
        });
        var photo = Path.Combine(fixture.SourceRoot, "Trip", "IMG_1.jpg");
        var assetId = await fixture.AssetIdAsync("IMG_1.jpg");

        var found = await LibraryFileLookup.FindAsync(fixture.Paths.Root, photo.ToUpperInvariant());
        Assert.Equal(LibraryFileState.InLibrary, found.State);
        Assert.Equal(assetId, found.AssetId);

        TestImageFactory.CreateJpeg(Path.Combine(fixture.SourceRoot, "Trip", "IMG_new.jpg"), 32, 24);
        Assert.Equal(LibraryFileState.FolderInLibrary, (await LibraryFileLookup.FindAsync(fixture.Paths.Root, Path.Combine(fixture.SourceRoot, "Trip", "IMG_new.jpg"))).State);

        var elsewhere = await LibraryFileLookup.FindAsync(fixture.Paths.Root, @"D:\Elsewhere\Holiday\IMG_9.jpg");
        Assert.Equal(LibraryFileState.NotInLibrary, elsewhere.State);
        Assert.Equal(@"D:\Elsewhere\Holiday", elsewhere.Folder);

        Assert.Equal(LibraryFileState.Unknown, (await LibraryFileLookup.FindAsync(Path.Combine(fixture.SourceRoot, "No library"), photo)).State);
    }

    [Fact]
    public async Task A_busy_or_older_catalog_answers_dont_know()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_1.jpg"), 64, 48);
        });
        var photo = Path.Combine(fixture.SourceRoot, "IMG_1.jpg");

        // Another Pearl holds the catalog in an exclusive write (a migration, a restore).
        await using (var writer = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False"))
        {
            await writer.OpenAsync();
            await using (var exclusive = writer.CreateCommand())
            {
                exclusive.CommandText = "PRAGMA locking_mode = EXCLUSIVE; BEGIN EXCLUSIVE;";
                await exclusive.ExecuteNonQueryAsync();
            }

            var busy = await LibraryFileLookup.FindAsync(fixture.Paths.Root, photo).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(LibraryFileState.Unknown, busy.State);
            await using var rollback = writer.CreateCommand();
            rollback.CommandText = "ROLLBACK;";
            await rollback.ExecuteNonQueryAsync();
        }

        await using (var older = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False"))
        {
            await older.OpenAsync();
            await using var command = older.CreateCommand();
            command.CommandText = "DELETE FROM schema_migrations WHERE version = (SELECT MAX(version) FROM schema_migrations);";
            await command.ExecuteNonQueryAsync();
        }

        Assert.Equal(LibraryFileState.Unknown, (await LibraryFileLookup.FindAsync(fixture.Paths.Root, photo)).State);
    }

    [Fact]
    public void Immutable_catalog_names_escape_what_a_URI_would_misread()
    {
        Assert.Equal("file:///C:/Pearl%20Library/Database/library.sqlite?immutable=1",
            LibraryFileLookup.ImmutableUri(@"C:\Pearl Library\Database\library.sqlite"));
        Assert.Equal("file:///C:/Фото%23%25/library.sqlite?immutable=1", LibraryFileLookup.ImmutableUri(@"C:\Фото#%\library.sqlite"));
    }

    [Fact]
    public async Task Open_in_Pearl_selects_a_photo_in_the_library()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_1.jpg"), 64, 48);
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_2.jpg"), 64, 48);
        });
        var confirmations = new RecordingConfirmations(accept: true);
        var viewModel = new LibraryShellViewModel(confirmationService: confirmations);
        await viewModel.OpenLibraryAsync(fixture.Paths.Root);

        await viewModel.RevealFileAsync(Path.Combine(fixture.SourceRoot, "IMG_2.jpg"));

        Assert.Equal(await fixture.AssetIdAsync("IMG_2.jpg"), viewModel.SelectedAsset?.AssetId);
        Assert.Empty(confirmations.Asked);
        Assert.Equal("IMG_2.jpg is selected in All Photos.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Open_in_Pearl_offers_to_add_the_folder_of_a_photo_outside_the_library()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_1.jpg"), 64, 48);
        });
        var outside = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(outside);
        try
        {
            TestImageFactory.CreateJpeg(Path.Combine(outside, "Beach.jpg"), 64, 48);
            var declining = new RecordingConfirmations(accept: false);
            var viewModel = new LibraryShellViewModel(confirmationService: declining);
            await viewModel.OpenLibraryAsync(fixture.Paths.Root);

            await viewModel.RevealFileAsync(Path.Combine(outside, "Beach.jpg"));
            Assert.Contains(LibraryShellViewModel.ShortenPathMiddle(outside, 72), Assert.Single(declining.Asked));
            Assert.Equal(("Add folder", ConfirmationKind.Normal), Assert.Single(declining.Verbs));
            Assert.DoesNotContain(await new LibraryFolderService().ListAsync(fixture.Paths), folder => folder.RootPath == outside);

            var accepting = new RecordingConfirmations(accept: true);
            var adding = new LibraryShellViewModel(confirmationService: accepting);
            await adding.OpenLibraryAsync(fixture.Paths.Root);
            await adding.RevealFileAsync(Path.Combine(outside, "Beach.jpg"));

            Assert.Single(accepting.Asked);
            Assert.Contains(await new LibraryFolderService().ListAsync(fixture.Paths), folder => string.Equals(folder.RootPath, outside, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Beach.jpg", adding.SelectedAsset?.OriginalFilename);
            // Indexed where it is: nothing was copied into the library.
            Assert.Empty(Directory.EnumerateFiles(fixture.Paths.Originals, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(outside);
        }
    }

    [Fact]
    public async Task Open_in_Pearl_with_a_busy_catalog_says_so_without_an_error()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_1.jpg"), 64, 48);
        });
        var confirmations = new RecordingConfirmations(accept: true);
        var viewModel = new LibraryShellViewModel(confirmationService: confirmations);
        await viewModel.OpenLibraryAsync(fixture.Paths.Root);
        // The connection the open library keeps would let Pearl read past the exclusive lock below.
        LibrarySessionRegistry.Acquire(fixture.Paths).ReleaseCatalog();
        LibrarySessionRegistry.Release(fixture.Paths);
        await using var writer = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False");
        await writer.OpenAsync();
        await using (var exclusive = writer.CreateCommand())
        {
            exclusive.CommandText = "PRAGMA locking_mode = EXCLUSIVE; BEGIN EXCLUSIVE;";
            await exclusive.ExecuteNonQueryAsync();
        }

        await viewModel.RevealFileAsync(Path.Combine(fixture.SourceRoot, "IMG_1.jpg")).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Empty(confirmations.Asked);
        Assert.StartsWith("Pearl couldn't look IMG_1.jpg up in the catalog just now.", viewModel.StatusMessage);
        await using var rollback = writer.CreateCommand();
        rollback.CommandText = "ROLLBACK;";
        await rollback.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task A_second_start_hands_only_the_path_to_the_first()
    {
        var name = $"PearlPhotosTest.{Guid.NewGuid():N}";
        using var first = PathChannel.Acquire(name);
        Assert.True(first.IsOwner);
        var second = await Task.Factory.StartNew(() => PathChannel.Acquire(name), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.False(second.IsOwner);
        second.Dispose();

        var received = new List<string>();
        var arrived = new SemaphoreSlim(0);
        first.Serve(path =>
        {
            lock (received)
            {
                received.Add(path);
            }

            arrived.Release();
        });

        var path = @"C:\Фото\Отпуск 2024\🌅 sunset.jpg";
        Assert.True(PathChannel.TrySend(name, path, TimeSpan.FromSeconds(5)));
        Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(5)));

        // Not paths: refused by the sender, or dropped by the owner when sent raw.
        Assert.False(PathChannel.TrySend(name, "--library C:\\Other", TimeSpan.FromSeconds(1)));
        foreach (var payload in new[] { Frame("delete C:\\a.jpg"), Frame("C:\\a.jpg\nC:\\b.jpg"), Frame("C:\\a.jpg").Concat(Frame("C:\\b.jpg")).ToArray(), [0xFF, 0xFF, 0xFF, 0x7F], Encoding.UTF8.GetBytes("hello") })
        {
            PathChannel.SendRaw(name, payload, TimeSpan.FromSeconds(5));
        }

        Assert.True(PathChannel.TrySend(name, @"C:\Photos\IMG_2.jpg", TimeSpan.FromSeconds(5)));
        Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(await arrived.WaitAsync(TimeSpan.FromMilliseconds(300)));
        lock (received)
        {
            Assert.Equal([path, @"C:\Photos\IMG_2.jpg"], received);
        }
    }

    [Fact]
    public void Nobody_answers_when_no_quick_viewer_is_open()
    {
        Assert.False(PathChannel.TrySend($"PearlPhotosTest.{Guid.NewGuid():N}", @"C:\Photos\a.jpg", TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public void Register_and_Remove_on_a_temporary_key_leave_nothing_behind()
    {
        var rootName = $@"Software\PearlPhotosTest-{Guid.NewGuid():N}";
        using var root = Registry.CurrentUser.CreateSubKey(rootName, writable: true);
        try
        {
            // Another app's entry on the same extension stays.
            using (var other = root.CreateSubKey(@"Software\Classes\.jpg\OpenWithProgids", writable: true))
            {
                other.SetValue("Other.Viewer", "");
            }

            var registrar = new FileAssociationRegistrar(new RegistryKeyStore(root));
            var executable = @"C:\Portable Pearl\PearlPhotos.Desktop.exe";
            registrar.Register(executable);

            var status = registrar.GetStatus();
            Assert.True(status.IsRegistered);
            Assert.Equal(executable, status.RegisteredExecutable);
            using (var command = root.OpenSubKey(@"Software\Classes\PearlPhotos.Photo\shell\open\command"))
            {
                Assert.Equal($"\"{executable}\" \"%1\"", command?.GetValue(""));
            }

            using (var registered = root.OpenSubKey(@"Software\RegisteredApplications"))
            {
                Assert.Equal(FileAssociationRegistrar.CapabilitiesPath, registered?.GetValue("Pearl Photos"));
            }

            using (var associations = root.OpenSubKey(FileAssociationRegistrar.CapabilitiesPath + @"\FileAssociations"))
            {
                Assert.Equal("PearlPhotos.Photo", associations?.GetValue(".heic"));
                Assert.Equal("PearlPhotos.Photo", associations?.GetValue(".dng"));
                Assert.Equal("PearlPhotos.Video", associations?.GetValue(".mov"));
            }

            using (var jpeg = root.OpenSubKey(@"Software\Classes\.jpg\OpenWithProgids"))
            {
                Assert.Equal(["Other.Viewer", "PearlPhotos.Photo"], jpeg!.GetValueNames().Order());
            }

            // Nothing set Pearl as the default: no UserChoice and no default value on any extension key.
            using (var jpegKey = root.OpenSubKey(@"Software\Classes\.jpg"))
            {
                Assert.Null(jpegKey!.GetValue(""));
            }

            registrar.Remove();

            Assert.False(registrar.GetStatus().IsRegistered);
            using (var jpeg = root.OpenSubKey(@"Software\Classes\.jpg\OpenWithProgids"))
            {
                Assert.Equal(["Other.Viewer"], jpeg!.GetValueNames());
            }

            using (var cleanup = root.OpenSubKey(@"Software\Classes\.jpg\OpenWithProgids", writable: true))
            {
                cleanup!.DeleteValue("Other.Viewer");
            }

            // Without the other app's entry, nothing at all is left once Pearl's registration is removed.
            registrar.Register(executable);
            registrar.Remove();
            Assert.Empty(root.GetSubKeyNames());
            Assert.Empty(root.GetValueNames());
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(rootName, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void A_moved_portable_Pearl_takes_its_registration_along_only_when_the_user_registered()
    {
        var store = new InMemoryRegistryStore();
        var registrar = new FileAssociationRegistrar(store);

        Assert.False(registrar.FollowMovedExecutable(userRegistered: true, @"E:\Pearl\PearlPhotos.Desktop.exe"));
        Assert.Empty(store.Keys);

        registrar.Register(@"D:\Pearl\PearlPhotos.Desktop.exe");
        Assert.False(registrar.FollowMovedExecutable(userRegistered: false, @"E:\Pearl\PearlPhotos.Desktop.exe"));
        Assert.Equal(@"D:\Pearl\PearlPhotos.Desktop.exe", registrar.GetStatus().RegisteredExecutable);
        Assert.False(registrar.FollowMovedExecutable(userRegistered: true, @"D:\Pearl\PearlPhotos.Desktop.exe"));

        Assert.True(registrar.FollowMovedExecutable(userRegistered: true, @"E:\Pearl\PearlPhotos.Desktop.exe"));
        Assert.Equal(@"E:\Pearl\PearlPhotos.Desktop.exe", registrar.GetStatus().RegisteredExecutable);
    }

    [Fact]
    public async Task Settings_registers_opens_default_apps_and_removes_without_touching_Windows()
    {
        var settingsFile = Path.Combine(CreateTempFolder(), "settings.json");
        try
        {
            var store = new InMemoryRegistryStore();
            var opened = new List<string>();
            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsFile))
            {
                FileAssociations = new FileAssociationRegistrar(store),
                OpenWindowsSettings = opened.Add,
                OpenWithExecutable = @"C:\Pearl\PearlPhotos.Desktop.exe"
            };

            Assert.False(viewModel.IsOpenWithRegistered);
            Assert.True(viewModel.RegisterOpenWithCommand.CanExecute(null));
            Assert.False(viewModel.OpenDefaultAppsCommand.CanExecute(null));
            Assert.False(viewModel.RemoveOpenWithCommand.CanExecute(null));

            viewModel.RegisterOpenWithCommand.Execute(null);
            await viewModel.SettingsSave;
            Assert.True(viewModel.IsOpenWithRegistered);
            Assert.True((await new AppSettingsService(settingsFile).LoadAsync()).OpenWithRegistered);
            Assert.False(viewModel.RegisterOpenWithCommand.CanExecute(null));

            viewModel.OpenDefaultAppsCommand.Execute(null);
            Assert.Equal(["ms-settings:defaultapps?registeredAppUser=Pearl%20Photos"], opened);

            viewModel.RemoveOpenWithCommand.Execute(null);
            await viewModel.SettingsSave;
            Assert.False(viewModel.IsOpenWithRegistered);
            Assert.False((await new AppSettingsService(settingsFile).LoadAsync()).OpenWithRegistered);
            Assert.Empty(store.Keys);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(settingsFile)!, recursive: true);
        }
    }

    [Fact]
    public void The_registered_types_are_the_ones_the_viewer_shows()
    {
        Assert.Equal(
            [".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".dng"],
            FileAssociationRegistrar.PhotoExtensions);
        Assert.Equal([".mp4", ".mov", ".m4v"], FileAssociationRegistrar.VideoExtensions);
        var catalog = new PearlPhotos.Import.SupportedMediaTypePolicy();
        foreach (var extension in FileAssociationRegistrar.PhotoExtensions.Concat(FileAssociationRegistrar.VideoExtensions).Where(extension => extension is not (".gif" or ".bmp")))
        {
            Assert.True(catalog.IsSupported(extension), extension);
        }
    }

    private static byte[] Frame(string text)
    {
        var body = Encoding.UTF8.GetBytes(text);
        return BitConverter.GetBytes(body.Length).Concat(body).ToArray();
    }

    private static void SqliteRelease()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    private static string CreateTempFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "QuickView " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Every file and folder under <paramref name="root"/>: contents, size, times and attributes.</summary>
    private static string Snapshot(string root)
    {
        var lines = new List<string>();
        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            lines.Add($"D {Path.GetRelativePath(root, directory)} {Directory.GetLastWriteTimeUtc(directory).Ticks}");
        }

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var info = new FileInfo(file);
            lines.Add($"F {Path.GetRelativePath(root, file)} {info.Length} {info.LastWriteTimeUtc.Ticks} {info.Attributes} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))}");
        }

        return string.Join('\n', lines);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The condition was not met in time.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class RecordingConfirmations(bool accept) : IUserConfirmationService
    {
        public List<string> Asked { get; } = [];

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            Asked.Add(message);
            return accept;
        }
    }
}
