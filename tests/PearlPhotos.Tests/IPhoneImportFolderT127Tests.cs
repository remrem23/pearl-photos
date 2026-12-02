using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T127 (the owner): choosing for iPhone imports a folder already in the library (D:\iPhone), or a folder inside one
/// (D:\Photo\iPhone), gave "mark the folder as the import folder in Settings". Now it simply becomes the import folder:
/// the library folder takes the imports into the chosen folder, the walk knows the imported files (no second record),
/// and the screen says so calmly. Refused only where photos can never go.
/// </summary>
public sealed class IPhoneImportFolderT127Tests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task A_folder_inside_a_library_folder_takes_the_imports_and_the_walk_knows_them()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var photos = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(photos);
            TestImageFactory.CreatePng(Path.Combine(photos, "a.png"), 20, 20);
            var photoFolder = await new LibraryFolderService().AddOrReactivateAsync(paths, photos);
            await new LibraryRootReconciler().ReconcileAsync(paths, photoFolder.Id);
            var iphone = Path.Combine(photos, "iPhone");

            var (folder, alreadyInLibrary) = await new LibraryFolderService().UseForIPhoneImportsAsync(paths, iphone);

            Assert.True(alreadyInLibrary);
            Assert.Equal(photoFolder.Id, folder.Id);
            Assert.Equal("iPhone", folder.ImportSubfolder);
            Assert.True(folder.IsDefaultImportDestination);
            Assert.Equal(iphone, LibraryFolderService.ImportFolderPath(paths, folder), ignoreCase: true);
            Assert.Single(await new LibraryFolderService().ListAsync(paths), item => item.Kind != LibraryFolderKind.InternalOriginals);

            // The import (a pretend iPhone) goes into D:\Photo\iPhone, as a file of D:\Photo.
            var sessionId = await CreateIPhoneSessionAsync(paths, ("IMG_0001.JPG", "device://IMG_0001.JPG"));
            var transfer = new IPhoneImportExecutorTests.FakeIPhoneMediaTransferService().WithBytes("device://IMG_0001.JPG", "iphone photo bytes"u8.ToArray());
            var result = await new IPhoneImportExecutor(transferService: transfer)
                .ExecuteAsync(paths, sessionId, ImportOptions.Default with { DestinationFolderPath = iphone });
            Assert.Equal(1, result.ImportedCount);
            Assert.True(File.Exists(Path.Combine(iphone, "IMG_0001.JPG")));
            Assert.Equal(("iPhone/IMG_0001.JPG", photoFolder.Id), await ImportedAsync(paths, result.ImportedAssetIds.Single()));

            // The walk of D:\Photo finds the imported file as the same record: nothing added, two records in all.
            var walk = await new LibraryRootReconciler().ReconcileAsync(paths, photoFolder.Id);
            Assert.Equal(0, walk.Added);
            Assert.Equal(2, walk.PresentAssets);
            Assert.Equal(2, await CountAsync(paths, "SELECT COUNT(*) FROM assets WHERE deleted_permanently_at_utc IS NULL;"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(photos);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task A_library_folder_itself_takes_the_imports_and_other_folders_are_added_as_before()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var iphone = TestLibraryFactory.CreateTempLibraryPath();
        var other = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(iphone);
            var added = await new LibraryFolderService().AddOrReactivateAsync(paths, iphone);
            var (same, inLibrary) = await new LibraryFolderService().UseForIPhoneImportsAsync(paths, iphone);
            Assert.True(inLibrary);
            Assert.Equal(added.Id, same.Id);
            Assert.Null(same.ImportSubfolder);

            var (fresh, wasIn) = await new LibraryFolderService().UseForIPhoneImportsAsync(paths, other);
            Assert.False(wasIn);
            Assert.Equal(LibraryFolderKind.IPhoneImportDestination, fresh.Kind);
            Assert.True(Directory.Exists(other));

            // "Use for imports" on a folder's row: into the folder itself again.
            await new LibraryFolderService().UseForIPhoneImportsAsync(paths, Path.Combine(iphone, "2026"));
            await new LibraryFolderService().SetDefaultImportDestinationAsync(paths, added.Id);
            Assert.Null((await new LibraryFolderService().ListAsync(paths)).Single(folder => folder.Id == added.Id).ImportSubfolder);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(iphone);
            TestLibraryFactory.DeleteTempLibrary(other);
        }
    }

    [Fact]
    public async Task Only_places_photos_can_never_go_are_refused()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var service = new LibraryFolderService();
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.UseForIPhoneImportsAsync(paths, paths.Root));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.UseForIPhoneImportsAsync(paths, Path.Combine(paths.Cache, "iPhone")));
            var windows = await Assert.ThrowsAsync<InvalidOperationException>(() => service.UseForIPhoneImportsAsync(paths, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Pearl-test")));
            Assert.Contains("is a Windows folder", windows.Message, StringComparison.Ordinal);
            // Pearl Originals is a place for imports (as before).
            var (originals, inLibrary) = await service.UseForIPhoneImportsAsync(paths, paths.Originals);
            Assert.True(inLibrary);
            Assert.Equal(LibraryFolderKind.InternalOriginals, originals.Kind);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static async Task<(string Relative, string FolderId)> ImportedAsync(LibraryPaths paths, string assetId)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT relative_path_within_folder, storage_folder_id FROM assets WHERE id = $id;";
        command.Parameters.AddWithValue("$id", assetId);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetString(0), reader.GetString(1));
    }

    private static async Task<int> CountAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task<string> CreateIPhoneSessionAsync(LibraryPaths paths, params (string Filename, string SourcePath)[] items)
    {
        var session = new ImportSession(
            Id: AssetId.New().Value,
            SourceType: ImportSourceType.IPhone.ToString(),
            Status: ImportSessionStatus.Pending,
            StartedAtUtc: DateTimeOffset.UtcNow,
            SourceName: "Test iPhone",
            SourcePath: "redacted-test-device",
            TotalFound: items.Length,
            ScanStatus: IPhoneMediaScanStatuses.Completed,
            ScanTerminationReason: IPhoneScanTerminationReasons.Exhausted,
            ScanBackend: "FakeWPD",
            IsActionable: true);
        await new ImportSessionRepository(paths).AddAsync(session);
        var itemRepository = new ImportSessionItemRepository(paths);
        foreach (var item in items)
        {
            await itemRepository.AddAsync(new ImportSessionItem(
                Id: AssetId.New().Value,
                SessionId: session.Id,
                SourceName: item.Filename,
                Status: ImportItemStatus.Pending,
                SourcePath: item.SourcePath,
                IsSelected: true,
                SelectedAtUtc: DateTimeOffset.UtcNow,
                PlanningStatus: IPhoneMediaPlanningStatus.New.ToString(),
                MediaType: MediaType.Photo.ToString(),
                AccessStatus: IPhoneMediaAccessStatus.Readable.ToString()));
        }

        return session.Id;
    }
}
