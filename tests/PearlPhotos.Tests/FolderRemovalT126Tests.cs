using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T126, the owner's decision D38: a folder removed from the library goes completely. Its records, previews and jobs
/// leave (a catalog backup first), the size and every count drop, its files stay on disk; the question says how many
/// items go and how many of them leave albums and Favorites; folders removed before this are cleaned when the library
/// opens; the same folder added again is read as a new one.
/// </summary>
public sealed class FolderRemovalT126Tests
{
    [Fact]
    public async Task Removing_a_folder_takes_its_records_previews_and_jobs_and_leaves_its_files()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteJpegs(root, "a", 3));
        var paths = fixture.Paths;
        var kept = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            WriteJpegs(kept, "b", 2);
            var keptFolder = await new LibraryFolderService().AddOrReactivateAsync(paths, kept);
            await new LibraryRootReconciler().ReconcileAsync(paths, keptFolder.Id);

            var removing = (await AssetIdsAsync(paths, fixture.Folder.Id)).ToList();
            Assert.Equal(3, removing.Count);
            var previews = new List<string>();
            await using (var service = new ThumbnailService(paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
            {
                await service.StartAsync();
                foreach (var id in removing)
                {
                    previews.Add((await service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible)).AbsolutePath!);
                }
            }

            var album = await new AlbumRepository(paths).CreateAsync("Trip");
            await new AlbumRepository(paths).AddAssetAsync(album.AlbumId, removing[0]);
            await new AssetRepository(paths).SetFavoriteAsync(removing[1], true);
            var files = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
            var sizeBefore = (await new LibraryStorageSummaryService().GetStorageSummaryAsync(paths)).MediaFilesSizeBytes;
            Assert.True(await ScalarAsync(paths, "SELECT COUNT(*) FROM jobs;") > 0, "the folder's details jobs are queued");

            // The question's numbers: 3 items, 2 of them in an album or Favorites.
            var preview = await new LibraryFolderRemovalService(paths).PreviewAsync(fixture.Folder.Id);
            Assert.Equal((3, 2), (preview.Items, preview.InAlbumsOrFavorites));

            await new DesktopLibraryCoordinator().RemoveLibraryFolderAsync(paths, fixture.Folder.Id);

            // Nothing of the folder in the catalog, its previews gone from the cache, its jobs out of the queue.
            Assert.Empty(await AssetIdsAsync(paths, fixture.Folder.Id));
            foreach (var table in new[] { "thumbnail_status", "jobs", "album_assets", "asset_metadata", "asset_hashes", "trash_items" })
            {
                Assert.Equal(0, await ScalarAsync(paths, $"SELECT COUNT(*) FROM {table} WHERE asset_id IS NOT NULL AND asset_id NOT IN (SELECT id FROM assets);"));
            }

            Assert.All(previews, preview => Assert.False(File.Exists(preview), preview));
            Assert.Equal(0, (await new AlbumRepository(paths).ListAsync()).Single().AssetCount);

            // The size and the counts are the other folder's only.
            var counts = await new LibraryCountsQuery(paths).GetAsync();
            Assert.Equal(2, counts.ItemsInFeed);
            Assert.True((await new LibraryStorageSummaryService().GetStorageSummaryAsync(paths)).MediaFilesSizeBytes < sizeBefore);
            Assert.Equal(2, (await new CatalogHealthQueries(paths).CountBackgroundWorkAsync()).DetailsTotal);

            // The files on disk as they were; the catalog was backed up first.
            Assert.Equal(files, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
            Assert.Contains(new CatalogBackupService().List(paths), backup => backup.Kind == CatalogBackupKind.BeforeCleanup);
            Assert.DoesNotContain(await new LibraryFolderService().ListAsync(paths), folder => folder.Id == fixture.Folder.Id);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(kept);
        }
    }

    [Fact]
    public void The_question_says_how_many_items_go_and_how_many_leave_albums_and_Favorites()
    {
        Assert.Equal(
            "3 items of this folder will leave the library. 2 of them will leave albums and Favorites. The files on disk stay.",
            LibraryShellViewModel.RemoveFolderMessage(new LibraryFolderRemovalPreview(3, 2, 4)));
        // None in an album or Favorites: no such sentence.
        Assert.Equal(
            "1 item of this folder will leave the library. The files on disk stay.",
            LibraryShellViewModel.RemoveFolderMessage(new LibraryFolderRemovalPreview(1, 0, 1)));

        var ru = new CultureInfo("ru-RU");
        Assert.Equal(
            "Из медиатеки уйдёт {0:N0} снимок этой папки.|Из медиатеки уйдут {0:N0} снимка этой папки.|Из медиатеки уйдут {0:N0} снимков этой папки.",
            Strings.ResourceManager.GetString(nameof(Strings.Library_RemoveFolderMessage), ru));
        Assert.StartsWith("Из альбомов и избранного уйдёт {0:N0} из них.|", Strings.ResourceManager.GetString(nameof(Strings.Library_RemoveFolderAlbums), ru), StringComparison.Ordinal);
        Assert.Equal("Файлы на диске останутся.", Strings.ResourceManager.GetString(nameof(Strings.Library_RemoveFolderFilesKept), ru));
    }

    [Fact]
    public async Task Records_of_folders_removed_earlier_are_cleaned_once_when_the_library_opens()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteJpegs(root, "old", 3));
        var paths = fixture.Paths;
        // As a build before T126 left it: the folder marked removed, its records kept, hidden.
        await new LibraryFolderRepository(paths).SetActiveAsync(fixture.Folder.Id, false, DateTimeOffset.UtcNow);
        Assert.Equal(3, (await AssetIdsAsync(paths, fixture.Folder.Id)).Count);
        var files = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);
        // The size and the background work count only folders in the library, even before the cleanup.
        Assert.Equal(0, (await new LibraryStorageSummaryService().GetStorageSummaryAsync(paths)).MediaFilesSizeBytes);
        Assert.Equal(0, (await new CatalogHealthQueries(paths).CountBackgroundWorkAsync()).DetailsTotal);

        var settings = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settings));
        await viewModel.OpenLibraryAsync(paths.Root);
        await viewModel.RemovedFolderCleanup;
        await viewModel.ShutdownAsync();

        Assert.Empty(await AssetIdsAsync(paths, fixture.Folder.Id));
        Assert.Equal(files, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
        Assert.Contains(new CatalogBackupService().List(paths), backup => backup.Kind == CatalogBackupKind.BeforeCleanup);
        Assert.Equal(1, await ScalarAsync(paths, $"SELECT COUNT(*) FROM diagnostic_events WHERE event_code = '{DiagnosticEventCodes.RemovedFolderLeftoversRemoved}' AND message LIKE '%3 record(s)%';"));

        // Once: the next opening finds nothing and makes no backup.
        var backups = new CatalogBackupService().List(paths).Count;
        Assert.Null(await new LibraryFolderRemovalService(paths).RemoveLeftoversAsync());
        Assert.Equal(backups, new CatalogBackupService().List(paths).Count);
    }

    [Fact]
    public async Task The_same_folder_added_again_is_read_as_a_new_one()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteJpegs(root, "c", 2));
        var paths = fixture.Paths;
        var before = await AssetIdsAsync(paths, fixture.Folder.Id);
        await new LibraryFolderService().RemoveAsync(paths, fixture.Folder.Id);
        var removed = (await new LibraryFolderService().ListAsync(paths, includeInactive: true)).Single(folder => folder.Id == fixture.Folder.Id);
        Assert.Equal(0, removed.FileCount);

        var again = await new LibraryFolderService().AddOrReactivateAsync(paths, fixture.SourceRoot);
        var result = await new LibraryRootReconciler().ReconcileAsync(paths, again.Id);

        var after = await AssetIdsAsync(paths, again.Id);
        Assert.Equal(2, after.Count);
        Assert.Empty(after.Intersect(before));
        Assert.Equal(2, result.PresentAssets);
        Assert.Equal(2, (await new LibraryCountsQuery(paths).GetAsync()).ItemsInFeed);
    }

    [Fact]
    public async Task A_folder_row_says_its_files_and_the_items_they_make()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => WriteJpegs(root, "d", 3));
        var folder = (await new LibraryFolderService().ListAsync(fixture.Paths)).Single(item => item.Id == fixture.Folder.Id);
        var items = (await new LibraryCountsQuery(fixture.Paths).GetAsync(folderId: folder.Id)).ItemsInFeed;
        Assert.Equal(3, items);
        var row = new LibraryFolderRowViewModel(folder with { FileCount = 4 }, fixture.Paths.Root, items);
        Assert.Equal("4 files → 3 items", row.FileCountLabel);
        // Before it is counted: the files only, as before.
        Assert.Equal("4 files", new LibraryFolderRowViewModel(folder with { FileCount = 4 }, fixture.Paths.Root).FileCountLabel);
    }

    private static void WriteJpegs(string root, string prefix, int count)
    {
        Directory.CreateDirectory(root);
        for (var index = 0; index < count; index++)
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, $"{prefix}-{index}.jpg"), 40 + index, 30 + index);
        }
    }

    private static async Task<IReadOnlyList<string>> AssetIdsAsync(LibraryPaths paths, string folderId)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM assets WHERE storage_folder_id = $folder;";
        command.Parameters.AddWithValue("$folder", folderId);
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static async Task<int> ScalarAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }
}
