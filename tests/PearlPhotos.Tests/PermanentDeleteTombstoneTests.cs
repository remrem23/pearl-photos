using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// "Delete permanently" of a file in a library folder removes it from the catalog only; the file stays on disk.
/// Reconciliation and the folder watcher must not bring it back while the file is unchanged.
/// </summary>
public sealed class PermanentDeleteTombstoneTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    private static readonly LibraryFolderMonitorOptions FastOptions = new()
    {
        Debounce = TimeSpan.FromMilliseconds(300),
        MaxDelay = TimeSpan.FromSeconds(3),
        AvailabilityPoll = TimeSpan.FromMilliseconds(500),
        PeriodicReconcile = TimeSpan.FromHours(1)
    };

    [Fact]
    public async Task Permanently_deleted_file_does_not_come_back_on_full_reconciliation()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreatePng(Path.Combine(root, "keep.png"), 40, 30);
            TestImageFactory.CreatePng(Path.Combine(root, "Trip", "deleted.png"), 50, 30);
        });
        var deletedId = await fixture.AssetIdAsync("deleted.png");
        await DeletePermanentlyAsync(fixture, deletedId);
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var result = await fixture.ReconcileAsync();

        Assert.Equal(0, result.Added);
        Assert.Equal(0, result.Renamed);
        Assert.Equal(0, result.Restored);
        Assert.Equal("keep.png", Assert.Single(await fixture.ListCatalogAsync()).OriginalFilename);
        Assert.DoesNotContain(await LiveRowsAsync(fixture), row => row.RelativePath == "Trip/deleted.png");
        await AssertStillPermanentlyDeletedAsync(fixture, deletedId);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
        Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "Trip", "deleted.png")));

        // Stable: another pass changes nothing either.
        Assert.False((await fixture.ReconcileAsync()).HasCatalogChanges);
    }

    [Fact]
    public async Task New_content_at_the_path_of_a_permanently_deleted_file_is_indexed_as_a_new_asset()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreatePng(Path.Combine(root, "photo.png"), 40, 30));
        var deletedId = await fixture.AssetIdAsync("photo.png");
        await DeletePermanentlyAsync(fixture, deletedId);

        // The user saves a different picture under the same name.
        var path = Path.Combine(fixture.SourceRoot, "photo.png");
        File.Delete(path);
        TestImageFactory.CreatePng(path, 64, 48);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var result = await fixture.ReconcileAsync();

        Assert.Equal(1, result.Added);
        var added = Assert.Single(await fixture.ListCatalogAsync());
        Assert.NotEqual(deletedId, added.AssetId);
        Assert.Equal("photo.png", added.RelativePathWithinFolder);
        await AssertStillPermanentlyDeletedAsync(fixture, deletedId);
        Assert.False((await fixture.ReconcileAsync()).HasCatalogChanges);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Renamed_or_moved_permanently_deleted_file_does_not_come_back()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreatePng(Path.Combine(root, "keep.png"), 40, 30);
            TestImageFactory.CreatePng(Path.Combine(root, "IMG_2000.png"), 50, 30);
        });
        var deletedId = await fixture.AssetIdAsync("IMG_2000.png");
        await DeletePermanentlyAsync(fixture, deletedId);

        Directory.CreateDirectory(Path.Combine(fixture.SourceRoot, "Sorted"));
        File.Move(Path.Combine(fixture.SourceRoot, "IMG_2000.png"), Path.Combine(fixture.SourceRoot, "Sorted", "Beach.png"));
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var moved = await fixture.ReconcileAsync();

        Assert.Equal(0, moved.Added);
        Assert.Equal(0, moved.Renamed);
        Assert.Equal("keep.png", Assert.Single(await fixture.ListCatalogAsync()).OriginalFilename);
        Assert.Equal(["keep.png"], (await LiveRowsAsync(fixture)).Select(row => row.RelativePath).ToArray());
        await AssertStillPermanentlyDeletedAsync(fixture, deletedId);
        Assert.False((await fixture.ReconcileAsync()).HasCatalogChanges);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));

        // A different picture saved under the old name later is a new file.
        TestImageFactory.CreatePng(Path.Combine(fixture.SourceRoot, "IMG_2000.png"), 70, 40);
        var reused = await fixture.ReconcileAsync();

        Assert.Equal(1, reused.Added);
        Assert.Equal(["IMG_2000.png", "keep.png"], (await fixture.ListCatalogAsync()).Select(asset => asset.OriginalFilename).Order().ToArray());
    }

    [Fact]
    public async Task Permanently_deleted_live_photo_does_not_come_back_as_still_or_motion()
    {
        var identifier = LivePhotoFixtures.NewIdentifier();
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_9930.JPG"), identifier);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_9930.MOV"), identifier);
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        var still = Assert.Single(await fixture.ListCatalogAsync());
        var motionId = (await new LivePhotoRepository(fixture.Paths).GetCompleteByStillAssetIdAsync(still.AssetId))!.MotionAssetId!;
        await DeletePermanentlyAsync(fixture, still.AssetId);
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var result = await fixture.ReconcileAsync();
        await new LivePhotoLinker().LinkAsync(fixture.Paths);

        Assert.Equal(0, result.Added);
        Assert.Empty(await fixture.ListCatalogAsync());
        Assert.Empty(await new LibraryCatalogService().ListAssetsAsync(
            fixture.Paths, new LibraryCatalogQuery(IncludeLivePhotoComponents: true, Limit: 100)));
        Assert.Empty(await LiveRowsAsync(fixture));
        await AssertStillPermanentlyDeletedAsync(fixture, still.AssetId);
        await AssertStillPermanentlyDeletedAsync(fixture, motionId);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Watcher_does_not_bring_back_a_permanently_deleted_file_that_is_touched_or_renamed()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreatePng(Path.Combine(root, "keep.png"), 40, 30);
            TestImageFactory.CreatePng(Path.Combine(root, "Album", "deleted.png"), 50, 30);
        });
        var deletedId = await fixture.AssetIdAsync("deleted.png");
        await DeletePermanentlyAsync(fixture, deletedId);
        var passes = 0;
        await using var monitor = new LibraryFolderMonitor(fixture.Paths, new DesktopLibraryCoordinator(), FastOptions);
        monitor.Reconciled += (_, _) => Interlocked.Increment(ref passes);
        await monitor.StartAsync();
        await WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref passes) > 0));

        // Explorer touches the deleted file (attributes only), then renames it, then a new file arrives next to it.
        var deletedPath = Path.Combine(fixture.SourceRoot, "Album", "deleted.png");
        File.SetAttributes(deletedPath, FileAttributes.ReadOnly);
        File.SetAttributes(deletedPath, FileAttributes.Normal);
        File.Move(deletedPath, Path.Combine(fixture.SourceRoot, "Album", "renamed.png"));
        TestImageFactory.CreatePng(Path.Combine(fixture.SourceRoot, "Album", "marker.png"), 32, 24);
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        await WaitUntilAsync(async () => (await fixture.ListCatalogAsync()).Any(asset => asset.OriginalFilename == "marker.png"));
        var settled = Volatile.Read(ref passes);
        monitor.RequestReconcile();
        await WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref passes) > settled));

        Assert.Equal(["keep.png", "marker.png"], (await fixture.ListCatalogAsync()).Select(asset => asset.OriginalFilename).Order().ToArray());
        await AssertStillPermanentlyDeletedAsync(fixture, deletedId);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Trashed_file_is_kept_by_reconciliation_and_restores_with_its_identity()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreatePng(Path.Combine(root, "photo.png"), 40, 30));
        var id = await fixture.AssetIdAsync("photo.png");
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
        await new TrashService().MoveToTrashAsync(fixture.Paths, id);

        var whileTrashed = await fixture.ReconcileAsync();

        Assert.False(whileTrashed.HasCatalogChanges);
        Assert.Empty(await fixture.ListCatalogAsync());
        await new TrashService().RestoreAsync(fixture.Paths, id);
        Assert.Equal(id, Assert.Single(await fixture.ListCatalogAsync()).AssetId);
        Assert.False((await fixture.ReconcileAsync()).HasCatalogChanges);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    private static async Task DeletePermanentlyAsync(IndexedRootFixture fixture, string assetId)
    {
        var trash = new TrashService();
        await trash.MoveToTrashAsync(fixture.Paths, assetId);
        await trash.PermanentlyDeleteAsync(fixture.Paths, assetId, confirmPermanentDelete: true);
    }

    private static Task<IReadOnlyList<IndexedAssetRow>> LiveRowsAsync(IndexedRootFixture fixture)
        => new LibraryRootIndexStore(fixture.Paths).LoadFolderAssetsAsync(fixture.Folder.Id);

    private static async Task AssertStillPermanentlyDeletedAsync(IndexedRootFixture fixture, string assetId)
    {
        var asset = await new AssetRepository(fixture.Paths).GetByIdAsync(assetId);
        Assert.NotNull(asset);
        Assert.True(asset!.IsDeleted);
        Assert.NotNull(asset.DeletedPermanentlyAtUtc);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition was not met in time");
            await Task.Delay(50);
        }
    }
}
