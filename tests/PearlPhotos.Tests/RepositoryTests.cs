using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class RepositoryTests
{
    [Fact]
    public async Task AssetRepository_can_add_get_and_list_assets()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new AssetRepository(paths);
            var asset = CreateAsset("asset-1", DateTimeOffset.Parse("2026-05-20T12:00:00Z"));

            await repository.AddAsync(asset);

            var byId = await repository.GetByIdAsync(asset.Id);
            var list = await repository.ListAsync();

            Assert.Equal(asset, byId);
            Assert.Single(list);
            Assert.Equal(asset.Id, list[0].Id);

            await repository.SetFavoriteAsync(asset.Id, true);
            var favorite = await repository.GetByIdAsync(asset.Id);
            Assert.True(favorite?.IsFavorite);

            await repository.SetFavoriteAsync(asset.Id, false);
            var unfavorite = await repository.GetByIdAsync(asset.Id);
            Assert.False(unfavorite?.IsFavorite);
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SetFavoriteAsync("missing", true));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task AssetHashRepository_can_store_same_hash_for_multiple_assets()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var assets = new AssetRepository(paths);
            var hashes = new AssetHashRepository(paths);
            var timestamp = DateTimeOffset.Parse("2026-05-20T12:00:00Z");
            var first = CreateAsset("asset-1", timestamp);
            var second = CreateAsset("asset-2", timestamp.AddMinutes(1));
            await assets.AddAsync(first);
            await assets.AddAsync(second);

            var hash = new AssetHash(first.Id, "sha256", new string('a', 64), timestamp);
            await hashes.AddHashAsync(hash);
            await hashes.AddHashAsync(hash with { AssetId = second.Id, CreatedAtUtc = timestamp.AddMinutes(2) });

            var foundAssetId = await hashes.FindAssetIdByHashAsync(hash.HashType, hash.HashValue);
            var foundAssetIds = await hashes.FindAssetsByHashAsync(hash.HashType, hash.HashValue);

            Assert.Equal(first.Id, foundAssetId);
            Assert.Equal([first.Id, second.Id], foundAssetIds);
            await Assert.ThrowsAsync<SqliteException>(() => hashes.AddHashAsync(hash));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ImportSessionRepository_can_add_and_get_session()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new ImportSessionRepository(paths);
            var session = new ImportSession(
                Id: "session-1",
                SourceType: "folder",
                Status: ImportSessionStatus.Pending,
                StartedAtUtc: DateTimeOffset.Parse("2026-05-20T12:00:00Z"),
                SourceName: "Camera Roll",
                SourcePath: "C:/Photos",
                TotalFound: 10);

            await repository.AddAsync(session);
            await repository.UpdateAsync(session with
            {
                Status = ImportSessionStatus.Running,
                ImportedCount = 3,
                SkippedDuplicates = 2,
                ErrorCount = 1,
                FinishedAtUtc = DateTimeOffset.Parse("2026-05-20T13:00:00Z")
            });

            var byId = await repository.GetByIdAsync(session.Id);

            Assert.NotNull(byId);
            Assert.Equal(ImportSessionStatus.Running, byId.Status);
            Assert.Equal(3, byId.ImportedCount);
            Assert.Equal(2, byId.SkippedDuplicates);
            Assert.Equal(1, byId.ErrorCount);
            Assert.NotNull(byId.FinishedAtUtc);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ImportSessionItemRepository_can_add_and_list_items_by_session()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessions = new ImportSessionRepository(paths);
            var items = new ImportSessionItemRepository(paths);
            var session = new ImportSession(
                Id: "session-items-1",
                SourceType: "Folder",
                Status: ImportSessionStatus.Pending,
                StartedAtUtc: DateTimeOffset.Parse("2026-05-21T12:00:00Z"),
                TotalFound: 2);
            await sessions.AddAsync(session);
            var first = new ImportSessionItem("item-1", session.Id, "a.jpg", ImportItemStatus.Pending, SourcePath: "C:/source/a.jpg");
            var second = new ImportSessionItem("item-2", session.Id, "b.jpg", ImportItemStatus.Pending, SourcePath: "C:/source/b.jpg");

            await items.AddAsync(second);
            await items.AddAsync(first);

            await items.UpdateAsync(first with
            {
                Status = ImportItemStatus.Imported,
                AssetId = null
            });

            var listed = await items.ListBySessionIdAsync(session.Id);
            var pending = await items.ListPendingBySessionIdAsync(session.Id);
            var byId = await items.GetByIdAsync(first.Id);

            Assert.Equal(2, listed.Count);
            Assert.Equal(["a.jpg", "b.jpg"], listed.Select(item => item.SourceName).ToArray());
            Assert.Equal(ImportItemStatus.Imported, byId?.Status);
            Assert.Single(pending);
            Assert.Equal(second.Id, pending[0].Id);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task DiagnosticEventRepository_can_add_and_list_recent_events()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = CreateAsset("asset-diagnostic", DateTimeOffset.Parse("2026-05-20T11:00:00Z"));
            await new AssetRepository(paths).AddAsync(asset);
            var repository = new DiagnosticEventRepository(paths);
            var first = new DiagnosticEvent(
                Id: "event-1",
                Severity: DiagnosticSeverity.Info,
                Module: "storage",
                EventCode: "DB_READY",
                Message: "Database ready",
                CreatedAtUtc: DateTimeOffset.Parse("2026-05-20T12:00:00Z"));
            var second = first with
            {
                Id = "event-2",
                Severity = DiagnosticSeverity.Warning,
                AssetId = asset.Id,
                EventCode = "DB_WARN",
                CreatedAtUtc = DateTimeOffset.Parse("2026-05-20T13:00:00Z")
            };

            await repository.AddAsync(first);
            await repository.AddAsync(second);

            var recent = await repository.ListRecentAsync(limit: 10);
            var warnings = await repository.ListBySeverityAsync(DiagnosticSeverity.Warning, limit: 10);
            var assetEvents = await repository.ListByAssetIdAsync(asset.Id, limit: 10);
            var warningCount = await repository.CountBySeverityAsync(DiagnosticSeverity.Warning);
            var addedEvents = recent
                .Where(item => item.Id is "event-1" or "event-2")
                .ToArray();

            Assert.Equal(2, addedEvents.Length);
            Assert.Equal(second.Id, addedEvents[0].Id);
            Assert.Equal(first.Id, addedEvents[1].Id);
            Assert.Single(warnings);
            Assert.Equal(second.Id, warnings[0].Id);
            Assert.Single(assetEvents);
            Assert.Equal(second.Id, assetEvents[0].Id);
            Assert.Equal(1, warningCount);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static Asset CreateAsset(string id, DateTimeOffset importedAtUtc)
        => new(
            Id: id,
            MediaType: MediaType.Photo,
            LibraryPath: $"Originals/2026/05/{id}.jpg",
            OriginalFilename: $"{id}.jpg",
            LibraryFilename: $"{id}.jpg",
            Extension: ".jpg",
            FileSize: 1024,
            ImportedAtUtc: importedAtUtc,
            TakenAtUtc: importedAtUtc.AddDays(-1),
            Width: 4000,
            Height: 3000);
}
