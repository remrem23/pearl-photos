using System.Diagnostics;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>The duplicate groups the Duplicates screen shows. Reading groups never changes the user's folder.</summary>
[Trait("Category", "Slow")]
public sealed class DuplicateGroupTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Groups_hold_visible_copies_with_the_same_current_hash_and_leave_out_trash_missing_deleted_and_empty_files()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "Sub/b.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "Sub/c.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "trashed.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "deleted.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "missing.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "other.jpg", DuplicateTestFiles.Content(1000, 5));
            DuplicateTestFiles.Write(root, "empty-1.jpg", []);
            DuplicateTestFiles.Write(root, "empty-2.jpg", []);
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        await new TrashService().MoveToTrashAsync(fixture.Paths, await fixture.AssetIdAsync("trashed.jpg"));
        var deleted = await fixture.AssetIdAsync("deleted.jpg");
        await new TrashService().MoveToTrashAsync(fixture.Paths, deleted);
        await new TrashService().PermanentlyDeleteAsync(fixture.Paths, deleted, confirmPermanentDelete: true);
        File.Delete(Path.Combine(fixture.SourceRoot, "missing.jpg"));
        await fixture.ReconcileAsync();
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var page = await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync();

        var group = Assert.Single(page.Groups);
        Assert.Equal(1, page.TotalGroups);
        Assert.Equal(["Sub/b.jpg", "Sub/c.jpg", "a.jpg"], group.Copies.Select(copy => copy.RelativePath).Order(StringComparer.Ordinal).ToArray());
        Assert.All(group.Copies, copy => Assert.True(copy.CanBeKept));
        Assert.All(group.Copies, copy => Assert.True(copy.CanUseWindowsRecycleBin, copy.WindowsRecycleBinUnavailableReason));
        Assert.Equal(DuplicateGroupMotion.NoMotion, group.Motion);
        Assert.False(group.HasOfflineCopy);
        Assert.Equal(2000, group.ExtraBytesInLibraryFolders);
        Assert.Equal(group.Copies[0].AssetId, group.SuggestedKeeperId);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Offline_and_cloud_only_copies_are_shown_but_cannot_be_kept()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "online-only.jpg", DuplicateTestFiles.Shared);
        });
        var second = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            DuplicateTestFiles.Write(second, "on-usb-drive.jpg", DuplicateTestFiles.Shared);
            var folder = await new LibraryFolderService().AddOrReactivateAsync(fixture.Paths, second);
            await new LibraryRootReconciler().ReconcileAsync(fixture.Paths, folder.Id);
            await new HashBackfillRunner(fixture.Paths).RunAsync();

            // The second folder's drive goes away; one file of the first folder becomes cloud-only.
            Directory.Move(second, second + "-offline");
            await new LibraryRootReconciler().ReconcileAsync(fixture.Paths, folder.Id);
            var cloud = Path.Combine(fixture.SourceRoot, "online-only.jpg");
            File.SetAttributes(cloud, File.GetAttributes(cloud) | FileAttributes.Offline);
            var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
            try
            {
                var group = Assert.Single((await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync()).Groups);

                Assert.Equal(3, group.CopyCount);
                Assert.True(group.HasOfflineCopy);
                var offline = group.Copies.Single(copy => copy.RelativePath == "on-usb-drive.jpg");
                Assert.False(offline.IsRootAvailable);
                Assert.False(offline.CanBeKept);
                Assert.False(offline.CanUseWindowsRecycleBin);
                var cloudCopy = group.Copies.Single(copy => copy.RelativePath == "online-only.jpg");
                Assert.True(cloudCopy.IsCloudOnly);
                Assert.False(cloudCopy.CanBeKept);
                Assert.Equal("a.jpg", group.Copies.Single(copy => copy.AssetId == group.SuggestedKeeperId).RelativePath);
                Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
            }
            finally
            {
                File.SetAttributes(cloud, FileAttributes.Normal);
                Directory.Move(second + "-offline", second);
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(second);
            TestLibraryFactory.DeleteTempLibrary(second + "-offline");
        }
    }

    [Fact]
    public async Task Live_photos_group_by_photo_and_report_whether_their_movies_match()
    {
        await using var fixture = await DuplicateTestFiles.CreateLivePhotoCopiesAsync(identicalMovies: false, plainPhotoCopy: true);
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var group = Assert.Single((await new DuplicateGroupService(fixture.Paths, new FakeRecycleBin()).ListAsync()).Groups);

        Assert.Equal(3, group.CopyCount);
        var keeper = group.Copies.Single(copy => copy.AssetId == group.SuggestedKeeperId);
        Assert.True(keeper.IsLivePhoto);
        Assert.Equal(DuplicateMotionStatus.SameAsKeeper, keeper.MotionStatus);
        Assert.Contains(group.Copies, copy => copy.IsLivePhoto && copy.MotionStatus == DuplicateMotionStatus.Different);
        Assert.Contains(group.Copies, copy => !copy.IsLivePhoto && copy.MotionStatus == DuplicateMotionStatus.Different);
        Assert.Equal(DuplicateGroupMotion.Differs, group.Motion);
        Assert.False(group.CanKeepOneRemoveOthers);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
    }

    [Fact]
    public async Task Groups_sort_by_space_copies_or_date_and_filter_by_where_the_copies_are()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "big-1.jpg", DuplicateTestFiles.Content(5000, 1));
            DuplicateTestFiles.Write(root, "big-2.jpg", DuplicateTestFiles.Content(5000, 1));
            for (var index = 0; index < 4; index++)
            {
                DuplicateTestFiles.Write(root, $"many-{index}.jpg", DuplicateTestFiles.Content(500, 2));
            }
        });
        var importSource = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            DuplicateTestFiles.Write(importSource, "imported.jpg", DuplicateTestFiles.Content(800, 3));
            DuplicateTestFiles.Write(fixture.SourceRoot, "imported-twin.jpg", DuplicateTestFiles.Content(800, 3));
            await new FolderImportExecutor().PlanAndExecuteAsync(fixture.Paths, importSource);
            await fixture.ReconcileAsync();
            await new HashBackfillRunner(fixture.Paths).RunAsync();
            var service = new DuplicateGroupService(fixture.Paths, new FakeRecycleBin());

            var bySpace = await service.ListAsync(new DuplicateGroupQuery(DuplicateGroupSort.MostSpace));
            var byCopies = await service.ListAsync(new DuplicateGroupQuery(DuplicateGroupSort.MostCopies));
            var withOriginals = await service.ListAsync(new DuplicateGroupQuery(Filter: DuplicateGroupFilter.HasPearlOriginalsCopy));
            var foldersOnly = await service.ListAsync(new DuplicateGroupQuery(Filter: DuplicateGroupFilter.OnlyLibraryFolders));
            var paged = await service.ListAsync(new DuplicateGroupQuery(DuplicateGroupSort.MostSpace, Offset: 1, Limit: 1));

            Assert.Equal(3, bySpace.TotalGroups);
            Assert.Equal([5000L, 500L, 800L], bySpace.Groups.Select(group => group.FileSize).ToArray());
            Assert.Equal(4, byCopies.Groups[0].CopyCount);
            Assert.Equal(800, Assert.Single(withOriginals.Groups).FileSize);
            Assert.Equal(2, foldersOnly.TotalGroups);
            Assert.Equal(3, paged.TotalGroups);
            Assert.Equal(500, Assert.Single(paged.Groups).FileSize);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(importSource);
        }
    }

    [Fact]
    public async Task A_kept_group_is_hidden_until_a_new_copy_joins_it()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "b.jpg", DuplicateTestFiles.Shared);
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var service = new DuplicateGroupService(fixture.Paths, new FakeRecycleBin());
        var sha = Assert.Single((await service.ListAsync()).Groups).Sha256;
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

        var kept = await new DuplicateActionService(fixture.Paths, recycleBin: new FakeRecycleBin()).KeepAllAsync(sha);

        Assert.True(kept.Succeeded);
        Assert.Empty((await service.ListAsync()).Groups);
        Assert.True(Assert.Single((await service.ListAsync(new DuplicateGroupQuery(IncludeDismissed: true))).Groups).IsDismissed);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));

        DuplicateTestFiles.Write(fixture.SourceRoot, "c.jpg", DuplicateTestFiles.Shared);
        await fixture.ReconcileAsync();
        await new HashBackfillRunner(fixture.Paths).RunAsync();

        var back = Assert.Single((await service.ListAsync()).Groups);
        Assert.Equal(3, back.CopyCount);
        Assert.False(back.IsDismissed);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task A_page_of_groups_from_50k_assets_with_2k_groups_takes_under_100_ms()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(paths.Root, 50_000);
            await DuplicateTestFiles.ExecuteAsync(paths,
                """
                INSERT INTO asset_hashes (asset_id, hash_type, hash_value, created_at_utc)
                SELECT id, 'SHA256', printf('%064d', (rn + 1) / 2), '2026-01-01T00:00:00.0000000Z'
                FROM (SELECT id, ROW_NUMBER() OVER (ORDER BY id) AS rn FROM assets) WHERE rn <= 4000;
                """);
            var store = new DuplicateGroupStore(paths);
            await store.ListAsync(new DuplicateGroupQuery());

            var times = new List<double>();
            var load = MachineLoad.Start();
            foreach (var sort in new[] { DuplicateGroupSort.MostSpace, DuplicateGroupSort.MostCopies, DuplicateGroupSort.Newest, DuplicateGroupSort.MostSpace, DuplicateGroupSort.MostSpace })
            {
                var watch = Stopwatch.StartNew();
                var (total, groups) = await store.ListAsync(new DuplicateGroupQuery(sort, Offset: 1000));
                watch.Stop();
                times.Add(watch.Elapsed.TotalMilliseconds);
                Assert.Equal(2000, total);
                Assert.Equal(100, groups.Count);
                Assert.All(groups, group => Assert.Equal(2, group.CopyCount));
            }

            var median = times.Order().ElementAt(times.Count / 2);
            output.WriteLine($"Duplicate group page (100 of 2,000 groups, 50,000 assets): median {median:0.0} ms, max {times.Max():0.0} ms");
            Assert.True(median < 100, $"median {median:0.0} ms (max {times.Max():0.0} ms). {load.Describe()}");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
}

/// <summary>Synthetic files and libraries for the duplicate tests.</summary>
internal static class DuplicateTestFiles
{
    public static readonly byte[] Shared = Content(1000, 1);

    public static byte[] Content(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    public static void Write(string root, string relative, byte[] content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    /// <summary>
    /// A Live Photo, a copy of it in "Backup" (its movie identical, or with a few extra bytes) and, optionally, a plain copy
    /// of the photo without a movie; linked and hashed.
    /// </summary>
    public static async Task<IndexedRootFixture> CreateLivePhotoCopiesAsync(bool identicalMovies, bool plainPhotoCopy = false)
    {
        var identifier = LivePhotoFixtures.NewIdentifier();
        var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_9930.JPG"), identifier);
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_9930.MOV"), identifier);
            Directory.CreateDirectory(Path.Combine(root, "Backup"));
            File.Copy(Path.Combine(root, "IMG_9930.JPG"), Path.Combine(root, "Backup", "IMG_9930.JPG"));
            File.Copy(Path.Combine(root, "IMG_9930.MOV"), Path.Combine(root, "Backup", "IMG_9930.MOV"));
            if (!identicalMovies)
            {
                using var stream = new FileStream(Path.Combine(root, "Backup", "IMG_9930.MOV"), FileMode.Append);
                stream.Write(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            }

            if (plainPhotoCopy)
            {
                Directory.CreateDirectory(Path.Combine(root, "Exported"));
                File.Copy(Path.Combine(root, "IMG_9930.JPG"), Path.Combine(root, "Exported", "IMG_9930 copy.JPG"));
            }
        });
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        if (!identicalMovies)
        {
            // Movies of different sizes are never candidates for hashing; hash them as the screen would see them anyway.
            await new HashBackfillRunner(fixture.Paths).RunAsync();
        }

        return fixture;
    }

    public static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
