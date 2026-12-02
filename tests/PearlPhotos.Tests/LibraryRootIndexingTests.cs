using System.Security.Cryptography;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>Regression tests for indexed-in-place library folders (tests 1-10 of the library folder checklist).</summary>
public sealed class LibraryRootIndexingTests
{
    [Fact]
    public async Task Adding_library_folder_indexes_files_in_place_without_copying()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_0001.jpg"));
            TestImageFactory.CreatePng(Path.Combine(root, "Screens", "shot.png"), 64, 48);
            File.WriteAllText(Path.Combine(root, "notes.txt"), "not media");
        });

        Assert.Equal(2, fixture.LastResult.Added);
        Assert.Equal(1, fixture.LastResult.UnsupportedFiles);
        Assert.Empty(Directory.EnumerateFiles(fixture.Paths.Originals, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(fixture.Paths.Staging, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(fixture.Paths.Sidecars, "*", SearchOption.AllDirectories));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(fixture.Paths.Root, "*", SearchOption.AllDirectories),
            file => file.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".png", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, (await fixture.ListCatalogAsync()).Count);
    }

    [Fact]
    public async Task Indexed_asset_uses_the_original_path_as_source_of_truth()
    {
        string? original = null;
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            original = Path.Combine(root, "Trip", "IMG_0002.jpg");
            TestImageFactory.CreateJpeg(original);
        });

        var asset = Assert.Single(await fixture.ListCatalogAsync());
        Assert.Equal(fixture.Folder.Id, asset.StorageFolderId);
        Assert.Equal("Trip/IMG_0002.jpg", asset.RelativePathWithinFolder);
        Assert.False(asset.IsLibraryManagedOriginal);
        Assert.Equal(Path.GetFullPath(original!), Path.GetFullPath(asset.AbsoluteLibraryPath!));

        var stored = await new AssetRepository(fixture.Paths).GetByIdAsync(asset.AssetId);
        Assert.Equal(Path.GetFullPath(original!), AssetOriginalPathResolver.ResolveAbsolutePath(fixture.Paths, stored!));
    }

    [Fact]
    public async Task Indexing_and_thumbnails_leave_original_bytes_and_timestamps_unchanged()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "a.jpg"));
            TestImageFactory.CreatePng(Path.Combine(root, "b.png"), 300, 200);
        });
        var before = SnapshotFiles(fixture.SourceRoot);

        await fixture.ReconcileAsync();
        await using (var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
        {
            await service.StartAsync();
            foreach (var asset in await fixture.ListCatalogAsync())
            {
                await service.RequestAsync(asset.AssetId, ThumbnailVariant.Small, ThumbnailPriority.Visible);
                await service.RequestAsync(asset.AssetId, ThumbnailVariant.Medium, ThumbnailPriority.Visible);
            }
        }

        Assert.Equal(before, SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Nested_folders_are_indexed_recursively()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "top.jpg"));
            TestImageFactory.CreateJpeg(Path.Combine(root, "2024", "top-2024.jpg"));
            TestImageFactory.CreateJpeg(Path.Combine(root, "2024", "07", "Beach", "deep.jpg"));
        });

        var relativePaths = (await fixture.ListCatalogAsync()).Select(asset => asset.RelativePathWithinFolder).OrderBy(path => path).ToList();
        Assert.Equal(["2024/07/Beach/deep.jpg", "2024/top-2024.jpg", "top.jpg"], relativePaths);
    }

    [Fact]
    public async Task Repeated_reconciliation_and_re_adding_the_same_folder_do_not_duplicate_assets()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "one.jpg"));
            TestImageFactory.CreateJpeg(Path.Combine(root, "sub", "two.jpg"));
        });

        for (var pass = 0; pass < 3; pass++)
        {
            var result = await fixture.ReconcileAsync();
            Assert.Equal(0, result.Added);
            Assert.False(result.HasCatalogChanges);
        }

        var sameFolderAgain = await new LibraryFolderService().AddOrReactivateAsync(
            fixture.Paths,
            fixture.SourceRoot + Path.DirectorySeparatorChar);
        Assert.Equal(fixture.Folder.Id, sameFolderAgain.Id);
        if (OperatingSystem.IsWindows())
        {
            var differentCase = await new LibraryFolderService().AddOrReactivateAsync(fixture.Paths, fixture.SourceRoot.ToUpperInvariant());
            Assert.Equal(fixture.Folder.Id, differentCase.Id);
        }

        await fixture.ReconcileAsync();
        Assert.Equal(2, (await fixture.ListCatalogAsync()).Count);
        Assert.Equal(2, await new AssetRepository(fixture.Paths).CountAsync());
    }

    [Fact]
    public async Task New_file_in_the_folder_appears_after_reconciliation()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreateJpeg(Path.Combine(root, "first.jpg")));

        TestImageFactory.CreateJpeg(Path.Combine(fixture.SourceRoot, "New Folder", "second.jpg"));
        var result = await fixture.ReconcileAsync();

        Assert.Equal(1, result.Added);
        Assert.Contains(await fixture.ListCatalogAsync(), asset => asset.OriginalFilename == "second.jpg");
        var state = await new ThumbnailStateStore(fixture.Paths).CountSmallAsync();
        Assert.Equal(2, state.Pending);
    }

    [Fact]
    public async Task Removed_file_becomes_missing_and_comes_back_when_restored()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "keep.jpg"));
            TestImageFactory.CreateJpeg(Path.Combine(root, "gone.jpg"));
        });
        var gone = Path.Combine(fixture.SourceRoot, "gone.jpg");
        var bytes = await File.ReadAllBytesAsync(gone);
        var goneId = (await fixture.ListCatalogAsync()).Single(asset => asset.OriginalFilename == "gone.jpg").AssetId;

        File.Delete(gone);
        var removed = await fixture.ReconcileAsync();

        Assert.Equal(1, removed.Missing);
        Assert.DoesNotContain(await fixture.ListCatalogAsync(), asset => asset.AssetId == goneId);
        var row = Assert.Single(await new LibraryRootIndexStore(fixture.Paths).LoadFolderAssetsAsync(fixture.Folder.Id), item => item.Id == goneId);
        Assert.Equal(AssetSourceState.Missing, row.SourceState);

        await File.WriteAllBytesAsync(gone, bytes);
        var restored = await fixture.ReconcileAsync();

        Assert.Equal(1, restored.Restored);
        Assert.Contains(await fixture.ListCatalogAsync(), asset => asset.AssetId == goneId);
    }

    [Fact]
    public async Task Renamed_or_moved_file_keeps_its_asset_identity()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreatePng(Path.Combine(root, "IMG_1000.png"), 40, 30));
        var original = Assert.Single(await fixture.ListCatalogAsync());
        await new AssetRepository(fixture.Paths).SetFavoriteAsync(original.AssetId, isFavorite: true);

        Directory.CreateDirectory(Path.Combine(fixture.SourceRoot, "Sorted"));
        File.Move(Path.Combine(fixture.SourceRoot, "IMG_1000.png"), Path.Combine(fixture.SourceRoot, "Sorted", "Beach.png"));
        var result = await fixture.ReconcileAsync();

        Assert.Equal(1, result.Renamed);
        Assert.Equal(0, result.Added);
        var renamed = Assert.Single(await fixture.ListCatalogAsync());
        Assert.Equal(original.AssetId, renamed.AssetId);
        Assert.Equal("Sorted/Beach.png", renamed.RelativePathWithinFolder);
        Assert.Equal("Beach.png", renamed.OriginalFilename);
        Assert.True(renamed.IsFavorite);
    }

    [Fact]
    public async Task Unavailable_root_keeps_its_records_and_recovers_when_it_returns()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "one.jpg"));
            TestImageFactory.CreateJpeg(Path.Combine(root, "two.jpg"));
        });
        var parked = fixture.SourceRoot + "-offline";

        Directory.Move(fixture.SourceRoot, parked);
        try
        {
            var offline = await fixture.ReconcileAsync();

            Assert.False(offline.IsAvailable);
            var folder = await new LibraryFolderRepository(fixture.Paths).GetByIdAsync(fixture.Folder.Id);
            Assert.Equal(LibraryFolderAvailability.Unavailable, folder!.Availability);
            Assert.Equal("Library folder unavailable", folder.LastError);
            Assert.True(folder.IsActive);
            var rows = await new LibraryRootIndexStore(fixture.Paths).LoadFolderAssetsAsync(fixture.Folder.Id);
            Assert.Equal(2, rows.Count);
            Assert.All(rows, row => Assert.Equal(AssetSourceState.Present, row.SourceState));
            Assert.Equal(2, (await fixture.ListCatalogAsync()).Count);
        }
        finally
        {
            Directory.Move(parked, fixture.SourceRoot);
        }

        var back = await fixture.ReconcileAsync();
        Assert.True(back.IsAvailable);
        Assert.False(back.HasCatalogChanges);
        var available = await new LibraryFolderRepository(fixture.Paths).GetByIdAsync(fixture.Folder.Id);
        Assert.Equal(LibraryFolderAvailability.Available, available!.Availability);
        Assert.Equal(2, available.FileCount);
    }

    [Fact]
    public async Task Removing_library_folder_keeps_originals_and_deletes_only_pearl_cache()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreatePng(Path.Combine(root, "a.png"), 300, 200);
            TestImageFactory.CreatePng(Path.Combine(root, "nested", "b.png"), 200, 300);
        });
        var before = SnapshotFiles(fixture.SourceRoot);
        var cacheFiles = new List<string>();
        await using (var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
        {
            await service.StartAsync();
            foreach (var asset in await fixture.ListCatalogAsync())
            {
                var update = await service.RequestAsync(asset.AssetId, ThumbnailVariant.Small, ThumbnailPriority.Visible);
                cacheFiles.Add(update.AbsolutePath!);
            }
        }

        Assert.All(cacheFiles, file => Assert.True(File.Exists(file)));
        await new LibraryFolderService().RemoveAsync(fixture.Paths, fixture.Folder.Id);

        Assert.Equal(before, SnapshotFiles(fixture.SourceRoot));
        Assert.Empty(await fixture.ListCatalogAsync());
        Assert.All(cacheFiles, file => Assert.False(File.Exists(file)));
    }

    internal static SortedDictionary<string, string> SnapshotFiles(string root)
    {
        var snapshot = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            snapshot[Path.GetRelativePath(root, file)] = $"{hash}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{info.Attributes}";
        }

        return snapshot;
    }
}

/// <summary>A library with one indexed-in-place root in its own temp folder.</summary>
internal sealed class IndexedRootFixture : IAsyncDisposable
{
    private IndexedRootFixture(LibraryPaths paths, string sourceRoot, LibraryFolder folder, LibraryRootReconcileResult lastResult)
    {
        Paths = paths;
        SourceRoot = sourceRoot;
        Folder = folder;
        LastResult = lastResult;
    }

    public LibraryPaths Paths { get; }

    public string SourceRoot { get; }

    public LibraryFolder Folder { get; }

    public LibraryRootReconcileResult LastResult { get; private set; }

    public static async Task<IndexedRootFixture> CreateAsync(Action<string> populate)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(source);
        populate(source);
        var folder = await new LibraryFolderService().AddOrReactivateAsync(paths, source);
        var result = await new LibraryRootReconciler().ReconcileAsync(paths, folder.Id);
        return new IndexedRootFixture(paths, source, folder, result);
    }

    public async Task<LibraryRootReconcileResult> ReconcileAsync()
    {
        LastResult = await new LibraryRootReconciler().ReconcileAsync(Paths, Folder.Id);
        return LastResult;
    }

    public Task<IReadOnlyList<LibraryAssetView>> ListCatalogAsync()
        => new LibraryCatalogService().ListAssetsAsync(Paths, new LibraryCatalogQuery(Limit: 500));

    /// <summary>The asset id of a file, shown or not (T106: the movie of a Live Photo is hidden from the moment it is indexed).</summary>
    public async Task<string> AssetIdAsync(string fileName)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM assets WHERE original_filename = $name AND deleted_permanently_at_utc IS NULL;";
        command.Parameters.AddWithValue("$name", fileName);
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetString(0));
        }

        return Assert.Single(ids);
    }

    public ValueTask DisposeAsync()
    {
        TestLibraryFactory.DeleteTempLibrary(Paths.Root);
        TestLibraryFactory.DeleteTempLibrary(SourceRoot);
        TestLibraryFactory.DeleteTempLibrary(SourceRoot + "-offline");
        return ValueTask.CompletedTask;
    }
}
