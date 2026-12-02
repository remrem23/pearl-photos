using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T198 (the owner's report in Beta 11): copies removed in "Duplicates" (and "Similar photos") showed in Library health as
/// missing. What the person removed through Pearl is never "missing"; a file deleted or moved outside Pearl still is.
/// </summary>
public sealed class RemovedNotMissingT198Tests
{
    [Fact]
    public async Task A_copy_Duplicates_moved_to_the_Recycle_Bin_is_not_missing_while_a_file_deleted_in_Explorer_still_is()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "b.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "c.jpg", DuplicateTestFiles.Content(1200, 7));
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var a = await fixture.AssetIdAsync("a.jpg");
        var b = await fixture.AssetIdAsync("b.jpg");
        using var bin = new FakeRecycleBin();
        var group = await DuplicateActionTests.GroupAsync(fixture, bin);

        var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, b, DuplicateRemovalMode.WindowsRecycleBin, a);
        Assert.True(result.Succeeded, result.Message);
        // Item 3: a real loss, beside it.
        File.Delete(Path.Combine(fixture.SourceRoot, "c.jpg"));
        await fixture.ReconcileAsync();

        Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, b));
        Assert.Equal(PersonRemoval.DuplicateRecycleBin, await RemovedByAsync(fixture.Paths, b));
        Assert.Equal(["c.jpg"], (await new MissingItemsService(fixture.Paths).FindAsync()).Select(item => item.FileName));
        Assert.Equal(1, (await new CatalogHealthQueries(fixture.Paths).ListRootsAsync()).Single(root => root.Id == fixture.Folder.Id).MissingAssets);
        var report = await new LibraryHealthReportService().RunAsync(fixture.Paths);
        Assert.Equal(1, report.Category(LibraryHealthReportService.FoldersKey)!.Count(HealthFacts.Missing));
        Assert.True(LibraryHealthStatusBuilder.Build(report, false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow).Area(LibraryHealthReportService.FoldersKey)!.OffersMissingReview);
        // The removed copy is hidden like before (its file is gone), and the kept one is there.
        var shown = (await fixture.ListCatalogAsync()).Select(view => view.AssetId).ToList();
        Assert.Contains(a, shown);
        Assert.DoesNotContain(b, shown);
    }

    [Fact]
    public async Task A_Live_Photo_copy_moved_to_the_Recycle_Bin_leaves_no_missing_photo_or_movie()
    {
        await using var fixture = await DuplicateTestFiles.CreateLivePhotoCopiesAsync(identicalMovies: true);
        using var bin = new FakeRecycleBin();
        var group = Assert.Single((await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups);
        var keep = group.Copies.Single(copy => copy.AssetId == group.SuggestedKeeperId);
        var removed = group.Copies.Single(copy => copy.AssetId != keep.AssetId);

        var result = await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, removed.AssetId, DuplicateRemovalMode.WindowsRecycleBin, keep.AssetId);
        Assert.True(result.Succeeded, result.Message);
        await fixture.ReconcileAsync();

        Assert.Equal(PersonRemoval.DuplicateRecycleBin, await RemovedByAsync(fixture.Paths, removed.AssetId));
        Assert.Equal(PersonRemoval.DuplicateRecycleBin, await RemovedByAsync(fixture.Paths, removed.MotionAssetId!));
        Assert.Empty(await new MissingItemsService(fixture.Paths).FindAsync());
        Assert.Equal(0, (await new CatalogHealthQueries(fixture.Paths).ListRootsAsync()).Single(root => root.Id == fixture.Folder.Id).MissingAssets);
        var live = await new CatalogHealthQueries(fixture.Paths).CountLivePhotoIssuesAsync();
        Assert.Equal(0, live.CompleteWithStillFileMissing);
        Assert.Equal(0, live.CompleteWithMotionFileMissing);
    }

    [Fact]
    public async Task A_late_answer_of_the_Recycle_Bin_and_the_fallback_write_mark_the_copy_removed_not_missing()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "b.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "c.jpg", DuplicateTestFiles.Content(1200, 5));
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var a = await fixture.AssetIdAsync("a.jpg");
        var b = await fixture.AssetIdAsync("b.jpg");
        var c = await fixture.AssetIdAsync("c.jpg");
        var release = new TaskCompletionSource();
        using var bin = new FakeRecycleBin { LateRelease = release };
        try
        {
            var group = await DuplicateActionTests.GroupAsync(fixture, bin);
            var timedOut = await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, b, DuplicateRemovalMode.WindowsRecycleBin, a);
            Assert.Equal(DuplicateRefusal.RecycleBinTimedOut, timedOut.Refusal);

            release.SetResult();
            await PendingRecycleOperations.WhenAllFinishedAsync(fixture.Paths);
        }
        finally
        {
            release.TrySetResult();
            await PendingRecycleOperations.WhenAllFinishedAsync(fixture.Paths);
        }

        Assert.Equal(PersonRemoval.DuplicateRecycleBin, await RemovedByAsync(fixture.Paths, b));

        // The fallback write (the catalog could not take the whole action after the file had left): the same mark.
        File.Delete(Path.Combine(fixture.SourceRoot, "c.jpg"));
        await new DuplicateActionStore(fixture.Paths).MarkMissingAsync([c]);
        Assert.Equal(PersonRemoval.DuplicateRecycleBin, await RemovedByAsync(fixture.Paths, c));

        await fixture.ReconcileAsync();
        Assert.Empty(await new MissingItemsService(fixture.Paths).FindAsync());
        Assert.Equal(0, (await new CatalogHealthQueries(fixture.Paths).ListRootsAsync()).Single(root => root.Id == fixture.Folder.Id).MissingAssets);
    }

    [Fact]
    public async Task Copies_in_Pearl_Trash_from_Duplicates_or_Similar_photos_are_never_missing_even_when_their_file_goes_and_after_emptying()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "b.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "keep.jpg", DuplicateTestFiles.Content(1200, 8));
            DuplicateTestFiles.Write(root, "similar.jpg", DuplicateTestFiles.Content(1300, 9));
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var a = await fixture.AssetIdAsync("a.jpg");
        var b = await fixture.AssetIdAsync("b.jpg");
        var keep = await fixture.AssetIdAsync("keep.jpg");
        var similar = await fixture.AssetIdAsync("similar.jpg");
        using var bin = new FakeRecycleBin();
        var group = await DuplicateActionTests.GroupAsync(fixture, bin);
        Assert.True((await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, b, DuplicateRemovalMode.PearlTrashOnly, a)).Succeeded);
        await new KeepAndTrashService(fixture.Paths).ApplyAsync([new KeepAndTrashGroup([keep], [similar])]);

        // The person then deletes those files in Explorer (Pearl said the file stays): the folder check marks them Missing.
        File.Delete(Path.Combine(fixture.SourceRoot, "b.jpg"));
        File.Delete(Path.Combine(fixture.SourceRoot, "similar.jpg"));
        await fixture.ReconcileAsync();

        Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, b));
        Assert.Empty(await new MissingItemsService(fixture.Paths).FindAsync());
        Assert.Equal(0, (await new CatalogHealthQueries(fixture.Paths).ListRootsAsync()).Single(root => root.Id == fixture.Folder.Id).MissingAssets);
        var report = await new LibraryHealthReportService().RunAsync(fixture.Paths);
        Assert.Equal(0, report.Category(LibraryHealthReportService.FoldersKey)!.Count(HealthFacts.Missing));
        Assert.Equal(2, (await new TrashService().ListTrashAsync(fixture.Paths)).Count);

        // Emptying Pearl Trash (delete for good): still never missing, also after the next folder check.
        foreach (var id in new[] { b, similar })
        {
            await new TrashService().PermanentlyDeleteAsync(fixture.Paths, id, confirmPermanentDelete: true);
        }

        await fixture.ReconcileAsync();
        Assert.Empty(await new MissingItemsService(fixture.Paths).FindAsync());
        Assert.Equal(0, (await new CatalogHealthQueries(fixture.Paths).ListRootsAsync()).Single(root => root.Id == fixture.Folder.Id).MissingAssets);
    }

    [Fact]
    public async Task A_Pearl_Originals_shot_trashed_in_Similar_photos_and_deleted_for_good_is_not_a_missing_original()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "one.png"));
            TestImageFactory.CreatePng(Path.Combine(source, "two.png"), 33, 17);
            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            var ids = await IdsAsync(paths);
            Assert.Equal(2, ids.Count);

            await new KeepAndTrashService(paths).ApplyAsync([new KeepAndTrashGroup([ids[0]], [ids[1]])]);
            var report = await new LibraryHealthReportService().RunAsync(paths, new LibraryHealthOptions(HealthCheckDepth.Deep));
            Assert.Equal(0, report.Category(LibraryHealthReportService.ManagedKey)!.Count(HealthFacts.Missing));

            // Delete for good: Pearl deletes its own copy in Originals; the record is history, not missing.
            await new TrashService().PermanentlyDeleteAsync(paths, ids[1], confirmPermanentDelete: true);
            Assert.Empty(await new MissingItemsService(paths).FindAsync());
            report = await new LibraryHealthReportService().RunAsync(paths, new LibraryHealthOptions(HealthCheckDepth.Deep));
            Assert.Equal(0, report.Category(LibraryHealthReportService.ManagedKey)!.Count(HealthFacts.Missing));

            // A Pearl Originals file lost outside Pearl is still missing (item 3).
            var kept = (await new AssetRepository(paths).GetByIdAsync(ids[0]))!;
            File.Delete(AssetOriginalPathResolver.ResolveAbsolutePath(paths, kept)!);
            Assert.Single(await new MissingItemsService(paths).FindAsync());
            report = await new LibraryHealthReportService().RunAsync(paths, new LibraryHealthOptions(HealthCheckDepth.Deep));
            Assert.Equal(1, report.Category(LibraryHealthReportService.ManagedKey)!.Count(HealthFacts.Missing));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(source);
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_copy_put_back_from_the_Recycle_Bin_comes_back_with_its_favorite_and_album()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "b.jpg", DuplicateTestFiles.Shared);
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var a = await fixture.AssetIdAsync("a.jpg");
        var b = await fixture.AssetIdAsync("b.jpg");
        await new AssetRepository(fixture.Paths).SetFavoriteAsync(b, true);
        await DuplicateTestFiles.ExecuteAsync(fixture.Paths,
            $"INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ('album-t198', 'Trip', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z'); INSERT INTO album_assets (album_id, asset_id, added_at_utc) VALUES ('album-t198', '{b}', '2026-01-01T00:00:00Z');");
        var bPath = Path.Combine(fixture.SourceRoot, "b.jpg");
        var written = File.GetLastWriteTimeUtc(bPath);
        using var bin = new FakeRecycleBin();
        var group = await DuplicateActionTests.GroupAsync(fixture, bin);
        Assert.True((await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, b, DuplicateRemovalMode.WindowsRecycleBin, a)).Succeeded);

        // "Restore" in the Windows Recycle Bin puts the same file back in its place.
        File.WriteAllBytes(bPath, DuplicateTestFiles.Shared);
        File.SetLastWriteTimeUtc(bPath, written);
        await fixture.ReconcileAsync();

        Assert.Equal("Present", await DuplicateActionTests.SourceStateAsync(fixture.Paths, b));
        Assert.Null(await RemovedByAsync(fixture.Paths, b));
        Assert.True((await new AssetRepository(fixture.Paths).GetByIdAsync(b))!.IsFavorite);
        Assert.Equal(1, await DuplicateSafetyHelpers.ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM album_assets WHERE album_id = 'album-t198' AND asset_id = '{b}';"));
        Assert.Contains(b, (await fixture.ListCatalogAsync()).Select(view => view.AssetId));
        Assert.Empty(await new MissingItemsService(fixture.Paths).FindAsync());

        // Deleted in Explorer afterwards, it is a real loss again: missing.
        File.Delete(bPath);
        await fixture.ReconcileAsync();
        Assert.Equal("b.jpg", Assert.Single(await new MissingItemsService(fixture.Paths).FindAsync()).FileName);
    }

    [Fact]
    public async Task A_Beta_11_catalog_is_repaired_once_only_where_Pearl_logged_the_Recycle_Bin_move_after_a_backup()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "b.jpg", DuplicateTestFiles.Shared);
            DuplicateTestFiles.Write(root, "c.jpg", DuplicateTestFiles.Content(1200, 3));
            DuplicateTestFiles.Write(root, "d.jpg", DuplicateTestFiles.Content(1200, 3));
            DuplicateTestFiles.Write(root, "e.jpg", DuplicateTestFiles.Content(1300, 4));
        });
        await new HashBackfillRunner(fixture.Paths).RunAsync();
        var (a, b, c, d) = (await fixture.AssetIdAsync("a.jpg"), await fixture.AssetIdAsync("b.jpg"), await fixture.AssetIdAsync("c.jpg"), await fixture.AssetIdAsync("d.jpg"));
        var e = await fixture.AssetIdAsync("e.jpg");
        using var bin = new FakeRecycleBin();
        var groups = (await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups;
        var actions = new DuplicateActionService(fixture.Paths, recycleBin: bin);
        Assert.True((await actions.RemoveCopyAsync(groups.Single(group => group.FileSize == 1000).Sha256, b, DuplicateRemovalMode.WindowsRecycleBin, a)).Succeeded);
        Assert.True((await actions.RemoveCopyAsync(groups.Single(group => group.FileSize == 1200).Sha256, d, DuplicateRemovalMode.WindowsRecycleBin, c)).Succeeded);
        // d was put back and lost again much later: a real loss, though Pearl once recycled it.
        await DuplicateTestFiles.ExecuteAsync(fixture.Paths, $"UPDATE assets SET missing_since_utc = '2099-01-01T00:00:00.0000000Z' WHERE id = '{d}';");
        // e: deleted in Explorer, no log entry.
        File.Delete(Path.Combine(fixture.SourceRoot, "e.jpg"));
        await fixture.ReconcileAsync();

        await DowngradeToBeta11Async(fixture.Paths);
        Assert.Equal(["b.jpg", "d.jpg", "e.jpg"], (await FindWithoutTheColumnAsync(fixture.Paths)).Order());

        await new LibraryDatabaseService().InitializeAsync(fixture.Paths);

        Assert.Equal(27, await DuplicateSafetyHelpers.ScalarAsync(fixture.Paths, "SELECT MAX(version) FROM schema_migrations;"));
        Assert.Single(Directory.EnumerateFiles(fixture.Paths.DatabaseBackups, "pre_migration_v23_to_v27_*.sqlite"));
        Assert.Equal(PersonRemoval.DuplicateRecycleBin, await RemovedByAsync(fixture.Paths, b));
        Assert.Null(await RemovedByAsync(fixture.Paths, d));
        Assert.Null(await RemovedByAsync(fixture.Paths, e));
        Assert.Equal(["d.jpg", "e.jpg"], (await new MissingItemsService(fixture.Paths).FindAsync()).Select(item => item.FileName).Order());
        Assert.Equal(1, await DuplicateSafetyHelpers.ScalarAsync(fixture.Paths,
            $"SELECT COUNT(*) FROM diagnostic_events WHERE event_code = '{DiagnosticEventCodes.RemovedCopiesNotMissing}' AND message LIKE '1 record(s)%';"));

        // Once: opening again changes nothing (the migration is done).
        await new LibraryDatabaseService().InitializeAsync(fixture.Paths);
        Assert.Single(Directory.EnumerateFiles(fixture.Paths.DatabaseBackups, "pre_migration_v23_to_v27_*.sqlite"));
    }

    [Fact]
    public async Task A_Beta_11_catalog_gets_back_a_recycled_Live_Photo_photo_and_its_movie()
    {
        await using var fixture = await DuplicateTestFiles.CreateLivePhotoCopiesAsync(identicalMovies: true);
        using var bin = new FakeRecycleBin();
        var group = Assert.Single((await new DuplicateGroupService(fixture.Paths, bin).ListAsync()).Groups);
        var keep = group.Copies.Single(copy => copy.AssetId == group.SuggestedKeeperId);
        var removed = group.Copies.Single(copy => copy.AssetId != keep.AssetId);
        Assert.True((await new DuplicateActionService(fixture.Paths, recycleBin: bin).RemoveCopyAsync(group.Sha256, removed.AssetId, DuplicateRemovalMode.WindowsRecycleBin, keep.AssetId)).Succeeded);

        await DowngradeToBeta11Async(fixture.Paths);
        await new LibraryDatabaseService().InitializeAsync(fixture.Paths);

        Assert.Equal(PersonRemoval.DuplicateRecycleBin, await RemovedByAsync(fixture.Paths, removed.AssetId));
        Assert.Equal(PersonRemoval.DuplicateRecycleBin, await RemovedByAsync(fixture.Paths, removed.MotionAssetId!));
        Assert.Empty(await new MissingItemsService(fixture.Paths).FindAsync());
    }

    // Helpers ---------------------------------------------------------------------------------------------------------

    /// <summary>The catalog as Beta 11 left it: schema 23, no removed_by_person (recycled copies plain Missing).</summary>
    private static readonly string[] Migration025PlacesVersionTriggers =
    [
        "trg_places_metadata_insert", "trg_places_metadata_delete", "trg_places_metadata_gps", "trg_places_assets_insert",
        "trg_places_assets_delete", "trg_places_assets_state", "trg_places_live_insert", "trg_places_live_update",
        "trg_places_live_delete", "trg_places_dvd_insert", "trg_places_dvd_delete", "trg_places_folders", "trg_places_folders_delete"
    ];

    private static async Task DowngradeToBeta11Async(LibraryPaths paths)
    {
        // Beta 11 had neither schema 24 nor what came after it (T200's places version, whose triggers name the column; T205's
        // People, whose tables are made again as they were; T207's column for faces marked by hand).
        var triggers = string.Concat(Migration025PlacesVersionTriggers.Select(name => $"DROP TRIGGER IF EXISTS {name}; "));
        await DuplicateTestFiles.ExecuteAsync(paths, triggers + "DROP TABLE IF EXISTS places_version; ALTER TABLE faces DROP COLUMN manual; DELETE FROM schema_migrations WHERE version >= 25;");
        await DuplicateTestFiles.ExecuteAsync(paths, "ALTER TABLE assets DROP COLUMN removed_by_person; DELETE FROM schema_migrations WHERE version = 24;");
        SqliteConnection.ClearAllPools();
    }

    /// <summary>What Beta 11's "Missing items" query found: library-folder records marked Missing (no T198 filter).</summary>
    private static async Task<List<string>> FindWithoutTheColumnAsync(LibraryPaths paths)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT original_filename FROM assets WHERE source_state = 'Missing' AND deleted_permanently_at_utc IS NULL;";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static async Task<string?> RemovedByAsync(LibraryPaths paths, string assetId)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT removed_by_person FROM assets WHERE id = $id;";
        command.Parameters.AddWithValue("$id", assetId);
        return await command.ExecuteScalarAsync() as string;
    }

    private static async Task<List<string>> IdsAsync(LibraryPaths paths)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM assets ORDER BY original_filename;";
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }
}
