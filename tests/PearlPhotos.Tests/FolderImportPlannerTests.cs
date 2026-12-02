using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class FolderImportPlannerTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task PlanAsync_creates_import_session_and_items_with_counts()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await CreateFixtureSetAsync(source);
            var planner = new FolderImportPlanner();

            var plan = await planner.PlanAsync(paths, source);

            Assert.Equal(4, plan.TotalFound);
            Assert.Equal(2, plan.PhotoCount);
            Assert.Equal(1, plan.VideoCount);
            Assert.Equal(1, plan.RawCount);
            Assert.Equal(0, plan.UnknownCount);
            Assert.Equal(1, plan.UnsupportedCount);
            Assert.Equal(1, plan.SkippedByExtensionCount);
            Assert.Equal("Folder", plan.ImportSession.SourceType);
            Assert.Equal(ImportSessionStatus.Pending, plan.ImportSession.Status);
            Assert.Equal(4, plan.ImportSession.TotalFound);
            Assert.Equal(4, plan.Items.Count);

            var storedSession = await new ImportSessionRepository(paths).GetByIdAsync(plan.ImportSession.Id);
            var storedItems = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(plan.ImportSession.Id);

            Assert.Equal(plan.ImportSession, storedSession);
            Assert.Equal(4, storedItems.Count);
            Assert.All(storedItems, item =>
            {
                Assert.Equal(plan.ImportSession.Id, item.SessionId);
                Assert.Equal(ImportItemStatus.Pending, item.Status);
                Assert.Null(item.AssetId);
            });
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task PlanAsync_does_not_create_assets_hashes_or_media_files()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await CreateFixtureSetAsync(source);
            var planner = new FolderImportPlanner();

            await planner.PlanAsync(paths, source);

            Assert.Empty(await new AssetRepository(paths).ListAsync());
            Assert.Equal(0, await CountRowsAsync(paths, "asset_hashes"));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Sidecars, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task PlanAsync_empty_folder_creates_zero_item_session()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var planner = new FolderImportPlanner();

            var plan = await planner.PlanAsync(paths, source);

            Assert.Equal(0, plan.TotalFound);
            Assert.Empty(plan.Candidates);
            Assert.Empty(plan.Items);
            var storedItems = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(plan.ImportSession.Id);
            Assert.Empty(storedItems);
            Assert.NotNull(await new ImportSessionRepository(paths).GetByIdAsync(plan.ImportSession.Id));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static async Task CreateFixtureSetAsync(string source)
    {
        Directory.CreateDirectory(Path.Combine(source, "nested"));
        await File.WriteAllTextAsync(Path.Combine(source, "photo1.jpg"), "photo1");
        await File.WriteAllTextAsync(Path.Combine(source, "nested", "photo2.HEIC"), "photo2");
        await File.WriteAllTextAsync(Path.Combine(source, "video1.mov"), "video1");
        await File.WriteAllTextAsync(Path.Combine(source, "raw1.dng"), "raw1");
        await File.WriteAllTextAsync(Path.Combine(source, "notes.txt"), "notes");
    }

    private static async Task<int> CountRowsAsync(LibraryPaths paths, string tableName)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result);
    }
}
