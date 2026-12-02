using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T21: records whose file is gone (folder there) are offered, reviewed and removed after a catalog backup; records of a
/// folder or drive that can't be reached are never offered, and no file on disk is ever touched.
/// </summary>
public sealed class MissingItemsTests
{
    [Fact]
    public async Task A_file_gone_from_a_reachable_folder_is_offered_and_an_unreachable_folder_never_is()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        File.Delete(Path.Combine(fixture.SourceRoot, "b.jpg"));
        await fixture.ReconcileAsync();

        var offered = await new MissingItemsService(fixture.Paths).FindAsync();
        var item = Assert.Single(offered);
        Assert.Equal("b.jpg", item.FileName);
        Assert.Equal(Path.Combine(fixture.SourceRoot, "b.jpg"), item.LastKnownPath);
        Assert.False(item.IsInPearlOriginals);
        Assert.NotNull(item.MissingSinceUtc);

        // The drive is gone (the folder can't be reached): unavailable, never offered, even the record already marked.
        Directory.Move(fixture.SourceRoot, fixture.SourceRoot + "-unplugged");
        try
        {
            Assert.Empty(await new MissingItemsService(fixture.Paths).FindAsync());
            var report = await new LibraryHealthReportService().RunAsync(fixture.Paths);
            Assert.Equal(HealthStatus.Unavailable, report.Category(LibraryHealthReportService.FoldersKey)!.Status);
            Assert.False(LibraryHealthStatusBuilder.Build(report, false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow).Area(LibraryHealthReportService.FoldersKey)!.OffersMissingReview);

            // An empty folder in its place (an unmounted share) is not "everything deleted" either.
            Directory.CreateDirectory(fixture.SourceRoot);
            Assert.Empty(await new MissingItemsService(fixture.Paths).FindAsync());
            Directory.Delete(fixture.SourceRoot);
        }
        finally
        {
            Directory.Move(fixture.SourceRoot + "-unplugged", fixture.SourceRoot);
        }
    }

    // T116 (the owner's walkthrough): records in Pearl Originals with no files and no Originals folder at all were
    // "unavailable", so "Nothing to remove". Pearl Originals is inside the open library: always readable.
    [Fact]
    public async Task Records_of_an_empty_or_gone_Pearl_Originals_are_offered_and_removed_after_a_backup()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "one.png"));
            TestImageFactory.CreatePng(Path.Combine(source, "two.png"), 33, 17);
            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);

            // Emptied, then the folder itself gone.
            Directory.Delete(paths.Originals, recursive: true);
            Directory.CreateDirectory(paths.Originals);
            Assert.Equal(2, (await new MissingItemsService(paths).FindAsync()).Count);
            Directory.Delete(paths.Originals, recursive: true);
            var offered = await new MissingItemsService(paths).FindAsync();
            Assert.Equal(2, offered.Count);
            Assert.All(offered, item => Assert.True(item.IsInPearlOriginals));

            var backupsBefore = new CatalogBackupService().List(paths).Count;
            var removal = await new MissingItemsService(paths).RemoveAsync(offered.Select(item => item.AssetId).ToList());
            Assert.Equal(2, removal.Removed.Count);
            Assert.Empty(await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery()));
            Assert.True(new CatalogBackupService().List(paths).Count > backupsBefore, "a catalog backup is made before the removal");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    // T116: a folder taken out of the library leaves no photos behind in All Photos or in Home's counts.
    [Fact]
    public async Task A_removed_folder_takes_its_photos_out_of_All_Photos_and_the_counts()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        var catalog = new LibraryCatalogService();
        Assert.NotEmpty(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery()));

        await new DesktopLibraryCoordinator().RemoveLibraryFolderAsync(fixture.Paths, fixture.Folder.Id);

        Assert.Empty(await catalog.ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery()));
        Assert.Equal(0, (await catalog.GetSummaryAsync(fixture.Paths)).TotalAssets);
        Assert.Empty(await new MissingItemsService(fixture.Paths).FindAsync());
    }
    [Fact]
    public async Task A_copied_original_that_is_gone_is_offered_without_any_mark()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "kept.png"));
            TestImageFactory.CreatePng(Path.Combine(source, "gone.png"), 33, 17);
            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            var gone = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery())).Single(asset => asset.OriginalFilename == "gone.png");
            File.Delete(LibraryPathSafety.ResolveLibraryPath(paths, gone.RelativeLibraryPath));

            var item = Assert.Single(await new MissingItemsService(paths).FindAsync());
            Assert.Equal(gone.AssetId, item.AssetId);
            Assert.True(item.IsInPearlOriginals);
            Assert.Equal("Pearl Originals", item.PlaceName);

            var removal = await new MissingItemsService(paths).RemoveAsync([item.AssetId]);
            Assert.Single(removal.Removed);
            Assert.Single(await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery()));
            Assert.True(File.Exists(Path.Combine(source, "gone.png")), "the import source is never touched");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task A_file_that_came_back_before_the_confirmation_is_not_removed_and_a_part_can_be_chosen()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        var bytes = File.ReadAllBytes(Path.Combine(fixture.SourceRoot, "b.jpg"));
        foreach (var name in new[] { "b.jpg", "c.jpg", "d.jpg" })
        {
            File.Delete(Path.Combine(fixture.SourceRoot, name));
        }

        await fixture.ReconcileAsync();
        var offered = await new MissingItemsService(fixture.Paths).FindAsync();
        Assert.Equal(["b.jpg", "c.jpg", "d.jpg"], offered.Select(item => item.FileName).Order());

        // b.jpg is back (the drive was slow, the person moved it back); d.jpg is not chosen.
        File.WriteAllBytes(Path.Combine(fixture.SourceRoot, "b.jpg"), bytes);
        var chosen = offered.Where(item => item.FileName != "d.jpg").Select(item => item.AssetId).ToList();
        var removal = await new MissingItemsService(fixture.Paths).RemoveAsync(chosen);

        Assert.Equal(["c.jpg"], removal.Removed.Select(item => item.FileName));
        Assert.Equal(1, removal.Skipped);
        var left = (await ListAssetsAsync(fixture.Paths)).ToList();
        Assert.Contains("b.jpg", left);
        Assert.Contains("d.jpg", left);
        Assert.DoesNotContain("c.jpg", left);
    }

    [Fact]
    public async Task Removing_makes_a_catalog_backup_first_and_takes_albums_favorites_and_thumbnails_with_the_record()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        var gone = await fixture.AssetIdAsync("b.jpg");
        var stays = await fixture.AssetIdAsync("a.jpg");
        Directory.CreateDirectory(fixture.Paths.ThumbnailCache);
        var thumb = Path.Combine(fixture.Paths.ThumbnailCache, "gone-small.jpg");
        File.WriteAllBytes(thumb, [0xFF, 0xD8, 0xFF, 0xE0]);
        await ExecuteAsync(fixture.Paths,
            $"""
            INSERT INTO albums (id, name, created_at_utc, updated_at_utc) VALUES ('trip', 'Trip', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
            INSERT INTO album_assets (album_id, asset_id, added_at_utc) VALUES ('trip', '{gone}', '2026-01-01T00:00:00Z'), ('trip', '{stays}', '2026-01-01T00:00:00Z');
            UPDATE assets SET is_favorite = 1 WHERE id = '{gone}';
            INSERT OR REPLACE INTO thumbnail_status (asset_id, small_status, medium_status, large_status, small_path, updated_at_utc)
            VALUES ('{gone}', 'Completed', 'Pending', 'Pending', 'Cache/Thumbnails/gone-small.jpg', '2026-01-01T00:00:00Z');
            """);
        File.Delete(Path.Combine(fixture.SourceRoot, "b.jpg"));
        await fixture.ReconcileAsync();
        var userFiles = Snapshot(fixture.SourceRoot, fixture.Paths.Originals);

        var item = Assert.Single(await new MissingItemsService(fixture.Paths).FindAsync());
        Assert.True(item.IsFavorite);
        Assert.Equal(["Trip"], item.Albums);
        Assert.Equal(thumb, item.ThumbnailPath);
        var removal = await new MissingItemsService(fixture.Paths).RemoveAsync([item.AssetId]);

        // The backup: Before cleanup, made before anything was removed (the record is still in it).
        var backup = Assert.Single(new CatalogBackupService().List(fixture.Paths));
        Assert.Equal(CatalogBackupKind.BeforeCleanup, backup.Kind);
        Assert.Equal(backup.Path, removal.BackupPath);
        Assert.Equal("Before cleanup", CatalogBackupRetention.Label(backup.Kind));
        Assert.Equal(1, await ScalarAsync(backup.Path, $"SELECT COUNT(*) FROM assets WHERE id = '{gone}';"));

        Assert.Equal(0, await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM assets WHERE id = '{gone}';"));
        Assert.Equal(0, await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM album_assets WHERE asset_id = '{gone}';"));
        Assert.Equal(0, await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM thumbnail_status WHERE asset_id = '{gone}';"));
        Assert.Equal(1, await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM album_assets WHERE asset_id = '{stays}';"));
        Assert.False(File.Exists(thumb), "Pearl's own thumbnail of the record goes with it");
        Assert.Equal(userFiles, Snapshot(fixture.SourceRoot, fixture.Paths.Originals));
        Assert.Contains(await new DiagnosticService().ListRecentAsync(fixture.Paths, 50), entry => entry.EventCode == DiagnosticEventCodes.MissingItemsRemoved);

        // Library Health no longer counts them.
        var report = await new LibraryHealthReportService().RunAsync(fixture.Paths);
        Assert.Equal(0, report.Category(LibraryHealthReportService.FoldersKey)!.Count(HealthFacts.Missing));
        Assert.False(LibraryHealthStatusBuilder.Build(report, false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow).HasMissingItems);
    }

    [Fact]
    public async Task A_Live_Photo_that_lost_its_movie_keeps_its_photo()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            File.WriteAllText(Path.Combine(root, "IMG_1.JPG"), "still");
            File.WriteAllText(Path.Combine(root, "IMG_1.MOV"), "movie");
            File.WriteAllText(Path.Combine(root, "IMG_2.JPG"), "still 2");
            File.WriteAllText(Path.Combine(root, "IMG_2.MOV"), "movie 2");
        });
        var still = await fixture.AssetIdAsync("IMG_1.JPG");
        var motion = await fixture.AssetIdAsync("IMG_1.MOV");
        var still2 = await fixture.AssetIdAsync("IMG_2.JPG");
        var motion2 = await fixture.AssetIdAsync("IMG_2.MOV");
        await ExecuteAsync(fixture.Paths,
            $"""
            DELETE FROM live_photos;
            INSERT INTO live_photos (id, still_asset_id, motion_asset_id, pairing_method, pairing_confidence_score, status, created_at_utc, updated_at_utc)
            VALUES ('pair1', '{still}', '{motion}', 'Test', 100, 'Complete', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z'),
                   ('pair2', '{still2}', '{motion2}', 'Test', 100, 'Complete', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
            """);
        File.Delete(Path.Combine(fixture.SourceRoot, "IMG_1.MOV"));
        File.Delete(Path.Combine(fixture.SourceRoot, "IMG_2.JPG"));
        await fixture.ReconcileAsync();

        var offered = await new MissingItemsService(fixture.Paths).FindAsync();
        Assert.Equal(MissingItemLiveRole.Movie, offered.Single(item => item.AssetId == motion).LiveRole);
        Assert.Equal(MissingItemLiveRole.Photo, offered.Single(item => item.AssetId == still2).LiveRole);
        await new MissingItemsService(fixture.Paths).RemoveAsync(offered.Select(item => item.AssetId).ToList());

        Assert.Equal(1, await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM assets WHERE id = '{still}';"));
        Assert.Equal("IncompleteStillOnly", await TextAsync(fixture.Paths, "SELECT status FROM live_photos WHERE id = 'pair1';"));
        Assert.Equal(1, await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM assets WHERE id = '{motion2}';"));
        Assert.Equal("IncompleteMotionOnly", await TextAsync(fixture.Paths, "SELECT status FROM live_photos WHERE id = 'pair2';"));
        Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "IMG_1.JPG")));
        Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "IMG_2.MOV")));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Library_Health_offers_the_review_outside_fix_safe_issues_and_the_desktop_removes_only_after_a_yes()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        File.Delete(Path.Combine(fixture.SourceRoot, "b.jpg"));
        await fixture.ReconcileAsync();

        var report = await new LibraryHealthReportService().RunAsync(fixture.Paths);
        var status = LibraryHealthStatusBuilder.Build(report, false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow);
        Assert.True(status.HasMissingItems);
        Assert.True(status.Area(LibraryHealthReportService.FoldersKey)!.OffersMissingReview);
        Assert.DoesNotContain(status.SafeFixes, fix => fix.Description.Contains("missing", StringComparison.OrdinalIgnoreCase) && fix.Kind != SafeRepairKind.RunLibraryFolderReconciliation);

        var dialogs = new Dialogs(confirm: false);
        var settings = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings), missingItemsDialogService: dialogs);
        try
        {
            await viewModel.OpenLibraryAsync(fixture.Paths.Root);
            var before = (await ListAssetsAsync(fixture.Paths)).Count;
            await viewModel.ReviewMissingItemsAsync();
            Assert.Equal(1, dialogs.Shown!.Rows.Count);
            Assert.Equal("Remove 1 item from Pearl", dialogs.Shown.ConfirmText);
            Assert.Equal(MissingItemsDialogViewModel.NothingTouchedNote, dialogs.Shown.NothingTouched);
            Assert.Equal("Nothing was removed.", viewModel.StatusMessage);
            Assert.Equal(before, (await ListAssetsAsync(fixture.Paths)).Count);

            dialogs.ConfirmResult = true;
            await viewModel.ReviewMissingItemsAsync();
            Assert.Single(viewModel.LastMissingItemsRemoval!.Removed);
            Assert.Equal(before - 1, (await ListAssetsAsync(fixture.Paths)).Count);
            Assert.False(viewModel.HasMissingItems);
            Assert.StartsWith("Removed 1 item from Pearl.", viewModel.StatusMessage, StringComparison.Ordinal);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settings)!);
        }
    }

    [Fact]
    public void The_dialog_counts_the_choice_and_what_goes_with_it()
    {
        static MissingItem Item(string id, bool favorite, params string[] albums)
            => new(id, id + ".jpg", @"D:\Photos\" + id + ".jpg", DateTimeOffset.UtcNow, "Photos", false, false, favorite, albums, true, null, MissingItemLiveRole.None);
        var dialog = new MissingItemsDialogViewModel([Item("a", true, "Trip"), Item("b", false, "Trip", "Family"), Item("c", false)]);

        Assert.Equal("Remove 3 items from Pearl", dialog.ConfirmText);
        Assert.Equal("Also removed with them: 1 favorite, 2 items in 2 albums, photo details of 3 items.", dialog.LossText);
        dialog.Rows[0].IsSelected = false;
        dialog.Rows[1].IsSelected = false;
        Assert.Equal("Remove 1 item from Pearl", dialog.ConfirmText);
        Assert.Equal(["c"], dialog.SelectedAssetIds);
        dialog.SelectNoneCommand.Execute(null);
        Assert.False(dialog.CanRemove);
        dialog.SelectAllCommand.Execute(null);
        Assert.Equal("3 of 3 chosen", dialog.SelectionText);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void Ten_thousand_records_are_chosen_and_counted_at_once()
    {
        var items = Enumerable.Range(0, 10_000)
            .Select(index => new MissingItem($"id-{index}", $"IMG_{index}.JPG", $@"D:\Photos\IMG_{index}.JPG", null, "Photos", false, false,
                index % 10 == 0, index % 4 == 0 ? ["Trip"] : [], true, null, MissingItemLiveRole.None))
            .ToList();
        var load = MachineLoad.Start();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var dialog = new MissingItemsDialogViewModel(items);
        var changes = 0;
        dialog.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MissingItemsDialogViewModel.SelectedCount))
            {
                changes++;
            }
        };

        dialog.SelectNoneCommand.Execute(null);
        Assert.Equal(0, dialog.SelectedCount);
        dialog.SelectAllCommand.Execute(null);
        Assert.Equal(10_000, dialog.SelectedCount);
        Assert.Equal($"Remove {PearlPhotos.Core.Localization.PearlFormat.Number(10_000)} items from Pearl", dialog.ConfirmText);
        Assert.Equal($"Also removed with them: {PearlPhotos.Core.Localization.PearlFormat.Number(1_000)} favorites, {PearlPhotos.Core.Localization.PearlFormat.Number(2_500)} items in 1 album, photo details of {PearlPhotos.Core.Localization.PearlFormat.Number(10_000)} items.", dialog.LossText);
        dialog.Rows[3].IsSelected = false;
        Assert.Equal(9_999, dialog.SelectedCount);

        // One count per Choose all / none, not one per line.
        Assert.Equal(3, changes);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"{clock.Elapsed.TotalMilliseconds:0} ms. {load.Describe()}");
    }

    // Helpers ---------------------------------------------------------------------------------------------------------

    private static void Populate(string root)
    {
        foreach (var name in new[] { "a.jpg", "b.jpg", "c.jpg", "d.jpg" })
        {
            File.WriteAllText(Path.Combine(root, name), name);
        }
    }

    /// <summary>Every file in the person's folders and in Pearl Originals: name, size and time.</summary>
    private static List<string> Snapshot(params string[] folders)
        => folders.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            .Select(file => new FileInfo(file))
            .Select(info => $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static async Task<IReadOnlyList<string>> ListAssetsAsync(LibraryPaths paths)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT original_filename FROM assets;";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static Task<int> ScalarAsync(LibraryPaths paths, string sql) => ScalarAsync(paths.DatabaseFile, sql);

    private static async Task<int> ScalarAsync(string databaseFile, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task<string?> TextAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync() as string;
    }

    private sealed class Dialogs(bool confirm) : IMissingItemsDialogService
    {
        public bool ConfirmResult { get; set; } = confirm;

        public MissingItemsDialogViewModel? Shown { get; private set; }

        public bool Confirm(MissingItemsDialogViewModel dialog)
        {
            Shown = dialog;
            return ConfirmResult;
        }
    }
}
