using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T94: the files of a folder reach the catalog while it is walked, and the walk opens none of them. A rescan never
/// adds a known file twice, loses a rename or calls a present file missing.
/// </summary>
[Trait("Category", "Slow")]
public sealed class ImportStreamingTests
{
    [Fact]
    public async Task A_first_add_writes_new_files_while_the_walk_is_still_running()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            for (var index = 0; index < 6; index++)
            {
                TestImageFactory.CreatePng(Path.Combine(source, $"IMG_{index:0000}.png"), 20 + index, 16);
            }

            var folder = await new LibraryFolderService().AddOrReactivateAsync(paths, source);
            var reports = new List<LibraryRootReconcileProgress>();
            // Each file takes a little while to look at, as on a cold hard disk; rows are written every 250 ms meanwhile.
            var result = await new LibraryRootReconciler(new SlowPolicy(TimeSpan.FromMilliseconds(150)))
                .ReconcileAsync(paths, folder.Id, progress: new ListProgress(reports));

            Assert.Contains(reports, report => !report.IsCompleted && report.Added > 0 && report.FilesSeen < 6);
            Assert.Equal(6, result.Added);
            Assert.Equal(6, (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 50))).Count);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task The_walk_takes_size_and_time_from_the_listing_and_types_by_extension()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_0927.JPG"));
            File.Copy(Path.Combine(root, "IMG_0927.JPG"), Path.Combine(root, "IMG_0927.MOV"));
        });

        foreach (var name in new[] { "IMG_0927.JPG", "IMG_0927.MOV" })
        {
            var info = new FileInfo(Path.Combine(fixture.SourceRoot, name));
            var asset = (await new AssetRepository(fixture.Paths).GetByIdAsync(await fixture.AssetIdAsync(name)))!;
            Assert.Equal(info.Length, asset.FileSize);
            Assert.Equal(info.LastWriteTimeUtc, asset.ModifiedAtUtc!.Value.UtcDateTime);
        }

        // An image saved as ".MOV" is a video until the details pass reads it (ContentSniffedMediaTypeTests).
        Assert.Equal(MediaType.Video, (await new AssetRepository(fixture.Paths).GetByIdAsync(await fixture.AssetIdAsync("IMG_0927.MOV")))!.MediaType);
    }

    [Fact]
    public async Task A_rescan_keeps_a_rename_and_adds_new_files_once_whatever_their_size()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreatePng(Path.Combine(root, "IMG_1000.png"), 40, 30);
            TestImageFactory.CreatePng(Path.Combine(root, "Kept.png"), 50, 30);
        });
        var movedId = await fixture.AssetIdAsync("IMG_1000.png");
        var keptId = await fixture.AssetIdAsync("Kept.png");

        Directory.CreateDirectory(Path.Combine(fixture.SourceRoot, "Sorted"));
        File.Move(Path.Combine(fixture.SourceRoot, "IMG_1000.png"), Path.Combine(fixture.SourceRoot, "Sorted", "Beach.png"));
        // A new file of a size no row has (written while the walk goes on), and a copy of the kept file: the same size,
        // time and extension as a row, so it waits for the end of the walk and is added there.
        TestImageFactory.CreatePng(Path.Combine(fixture.SourceRoot, "New.png"), 70, 50);
        File.Copy(Path.Combine(fixture.SourceRoot, "Kept.png"), Path.Combine(fixture.SourceRoot, "Kept copy.png"));

        var result = await fixture.ReconcileAsync();

        Assert.Equal(1, result.Renamed);
        Assert.Equal(2, result.Added);
        Assert.Equal(0, result.Missing);
        var catalog = (await fixture.ListCatalogAsync()).ToDictionary(asset => asset.OriginalFilename);
        Assert.Equal(4, catalog.Count);
        Assert.Equal(movedId, catalog["Beach.png"].AssetId);
        Assert.Equal(keptId, catalog["Kept.png"].AssetId);
        var rows = await new LibraryRootIndexStore(fixture.Paths).LoadFolderAssetsAsync(fixture.Folder.Id);
        Assert.All(rows, row => Assert.Equal(AssetSourceState.Present, row.SourceState));

        var again = await fixture.ReconcileAsync();
        Assert.False(again.HasCatalogChanges);
        Assert.Equal(4, (await fixture.ListCatalogAsync()).Count);
    }

    [Fact]
    public async Task A_rename_found_after_many_new_files_still_keeps_its_identity()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreatePng(Path.Combine(root, "zz_last.png"), 40, 30));
        var id = await fixture.AssetIdAsync("zz_last.png");

        // The renamed file is listed first, many new files after it, and the old path last.
        File.Move(Path.Combine(fixture.SourceRoot, "zz_last.png"), Path.Combine(fixture.SourceRoot, "aa_first.png"));
        for (var index = 0; index < 30; index++)
        {
            TestImageFactory.CreatePng(Path.Combine(fixture.SourceRoot, $"m_{index:00}.png"), 41 + index, 30);
        }

        var result = await new LibraryRootReconciler(new SlowPolicy(TimeSpan.FromMilliseconds(15))).ReconcileAsync(fixture.Paths, fixture.Folder.Id);

        Assert.Equal(1, result.Renamed);
        Assert.Equal(30, result.Added);
        Assert.Equal(0, result.Missing);
        Assert.Equal(id, await fixture.AssetIdAsync("aa_first.png"));
        Assert.Equal(31, (await fixture.ListCatalogAsync()).Count);
    }

    [Fact]
    public async Task A_video_whose_length_the_details_pass_read_is_not_opened_again_by_the_live_photo_pass()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_0927.JPG"));
            File.Copy(Path.Combine(root, "IMG_0927.JPG"), Path.Combine(root, "IMG_0927.MOV"));
            LivePhotoFixtures.CreatePlainVideo(Path.Combine(root, "Holiday.MOV"));
        });
        var store = new MediaTypeCorrectionStore(fixture.Paths);
        Assert.Equal(2, (await store.LoadUnconfirmedVideosAsync()).Count);

        // The details pass read the movie's length: it is a movie, and the pass already looked at its first bytes.
        await using (var connection = new SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE assets SET duration_ms = 4000 WHERE original_filename = 'Holiday.MOV';";
            await command.ExecuteNonQueryAsync();
        }

        var left = Assert.Single(await store.LoadUnconfirmedVideosAsync());
        Assert.Equal(await fixture.AssetIdAsync("IMG_0927.MOV"), left.AssetId);
    }

    [Fact]
    public async Task A_folder_just_added_is_watched_but_not_walked_a_second_time()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            TestImageFactory.CreatePng(Path.Combine(source, "first.png"), 32, 24);
            await using var monitor = new LibraryFolderMonitor(paths, new DesktopLibraryCoordinator(), FastOptions());
            var passes = 0;
            monitor.Reconciled += (_, _) => Interlocked.Increment(ref passes);
            await monitor.StartAsync();

            var folder = await new LibraryFolderService().AddOrReactivateAsync(paths, source);
            await new LibraryRootReconciler().ReconcileAsync(paths, folder.Id);
            await monitor.RefreshFoldersAsync(justReconciledFolderId: folder.Id);
            await Task.Delay(TimeSpan.FromSeconds(2.5));
            Assert.Equal(0, Volatile.Read(ref passes));

            // Watched from now on: a new file is picked up.
            TestImageFactory.CreatePng(Path.Combine(source, "second.png"), 33, 24);
            await WaitUntilAsync(async () => (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 50))).Count == 2);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    // T97: a file copied into a folder while its first walk runs waited for the periodic pass (every 15 min, and that
    // pass waits until every photo has its details): the folder was only watched from the end of the walk.
    [Fact]
    public async Task Files_copied_during_the_first_walk_come_in_right_after_it()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var watchedEarly = TestLibraryFactory.CreateTempLibraryPath();
        var watchedLate = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            TestImageFactory.CreatePng(Path.Combine(watchedEarly, "2024", "first.png"), 32, 24);
            TestImageFactory.CreatePng(Path.Combine(watchedLate, "2024", "first.png"), 34, 24);
            // The periodic pass never comes (photos wait for their details the whole time).
            await using var monitor = new LibraryFolderMonitor(paths, new DesktopLibraryCoordinator(), FastOptions() with { PostponePeriodic = () => true });
            await monitor.StartAsync();

            // As before: watched only after the walk. A file copied during the walk is not seen.
            var late = await AddAndWalkAsync(paths, watchedLate, monitor, early: false);
            // Not seen by the walk itself. (Whether something else picks it up later under load is not this test's
            // question: seeing it sooner is never wrong, and the old 3 s wait made the test flaky on a busy machine.)
            Assert.Equal(1, await CountInFolderAsync(paths, late));

            // Watched from before the walk: the copied file comes in right after it.
            var early = await AddAndWalkAsync(paths, watchedEarly, monitor, early: true);
            await WaitUntilAsync(async () => await CountInFolderAsync(paths, early) == 2);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(watchedEarly);
            TestLibraryFactory.DeleteTempLibrary(watchedLate);
        }

        static async Task<string> AddAndWalkAsync(LibraryPaths paths, string source, LibraryFolderMonitor monitor, bool early)
        {
            using var watch = early ? monitor.WatchBeforeAdding(source) : null;
            var folder = await new LibraryFolderService().AddOrReactivateAsync(paths, source);
            await new LibraryRootReconciler().ReconcileAsync(paths, folder.Id);
            // Copied in while the walk ran, into a subfolder the walk had already read.
            TestImageFactory.CreatePng(Path.Combine(source, "2024", "during.png"), 35, 24);
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            await monitor.RefreshFoldersAsync(justReconciledFolderId: folder.Id);
            return folder.Id;
        }

        static async Task<int> CountInFolderAsync(LibraryPaths paths, string folderId)
        {
            await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM assets WHERE storage_folder_id = $id AND is_deleted = 0;";
            command.Parameters.AddWithValue("$id", folderId);
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }
    }

    [Fact]
    public async Task The_periodic_pass_waits_while_a_folder_is_added_or_photos_wait_for_details()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreatePng(Path.Combine(root, "a.png"), 32, 24));
        var busy = 1;
        await using var monitor = new LibraryFolderMonitor(
            fixture.Paths,
            new DesktopLibraryCoordinator(),
            FastOptions() with { PeriodicReconcile = TimeSpan.FromMilliseconds(500), PostponePeriodic = () => Volatile.Read(ref busy) == 1 });
        var passes = 0;
        monitor.Reconciled += (_, _) => Interlocked.Increment(ref passes);
        await monitor.StartAsync();
        // The startup pass is not periodic and runs anyway.
        await WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref passes) == 1));

        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Equal(1, Volatile.Read(ref passes));

        Interlocked.Exchange(ref busy, 0);
        await WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref passes) >= 2));
    }

    private static LibraryFolderMonitorOptions FastOptions() => new()
    {
        Debounce = TimeSpan.FromMilliseconds(300),
        MaxDelay = TimeSpan.FromSeconds(3),
        AvailabilityPoll = TimeSpan.FromMilliseconds(500),
        PeriodicReconcile = TimeSpan.FromHours(1)
    };

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition was not met in time");
            await Task.Delay(100);
        }
    }

    /// <summary>Supported files as usual, each taking <paramref name="delay"/> to look at; no file is ever opened.</summary>
    private sealed class SlowPolicy(TimeSpan delay) : ISupportedMediaTypePolicy
    {
        private readonly SupportedMediaTypePolicy inner = new();

        public bool IsSupported(string filenameOrExtension)
        {
            Thread.Sleep(delay);
            return inner.IsSupported(filenameOrExtension);
        }

        public string NormalizeExtension(string filenameOrExtension) => inner.NormalizeExtension(filenameOrExtension);

        public MediaType GetMediaTypeGuess(string filenameOrExtension) => inner.GetMediaTypeGuess(filenameOrExtension);

        public MediaType GetMediaType(string filePath, string fileName)
            => throw new InvalidOperationException("The walk must not open files.");
    }

    /// <summary>Records reports as they come (Progress&lt;T&gt; would post them later).</summary>
    private sealed class ListProgress(List<LibraryRootReconcileProgress> reports) : IProgress<LibraryRootReconcileProgress>
    {
        public void Report(LibraryRootReconcileProgress value)
        {
            lock (reports)
            {
                reports.Add(value);
            }
        }
    }
}
