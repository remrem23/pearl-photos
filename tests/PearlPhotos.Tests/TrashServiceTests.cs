using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

public sealed class TrashServiceTests
{
    [Fact]
    public async Task TrashRepository_add_get_list_remove_and_count_work()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var asset = await ImportOneImageAsync(paths, source, runThumbnailJobs: true);
            var assetRepository = new AssetRepository(paths);
            var trashRepository = new TrashRepository(paths);
            var deletedAtUtc = DateTimeOffset.UtcNow;
            var item = new TrashItem(
                Id: AssetId.New().Value,
                AssetId: asset.Id,
                DeletedAtUtc: deletedAtUtc,
                OriginalLocation: asset.LibraryPath,
                Reason: "repository-test");

            await assetRepository.MarkDeletedAsync(asset.Id, deletedAtUtc);
            await trashRepository.AddAsync(item);

            var byAssetId = await trashRepository.GetByAssetIdAsync(asset.Id);
            var byId = await trashRepository.GetByIdAsync(item.Id);
            var rows = await trashRepository.ListAsync(paths);
            var count = await trashRepository.CountAsync();
            var service = new TrashService();
            var firstPage = await service.ListTrashAsync(paths, limit: 1, offset: 0);
            var pastEnd = await service.ListTrashAsync(paths, limit: 1, offset: 1);

            Assert.NotNull(byAssetId);
            Assert.Equal(item.Id, byAssetId.Id);
            Assert.NotNull(byId);
            Assert.Single(rows);
            Assert.Equal(asset.Id, rows[0].AssetId);
            Assert.Equal("repository-test", rows[0].Reason);
            Assert.Equal(asset.OriginalFilename, rows[0].OriginalFilename);
            Assert.Equal(1, count);
            Assert.Equal(1, await service.CountTrashAsync(paths));
            Assert.Single(firstPage);
            Assert.Empty(pastEnd);

            await trashRepository.RemoveByAssetIdAsync(asset.Id);
            Assert.Null(await trashRepository.GetByAssetIdAsync(asset.Id));
            Assert.Equal(0, await trashRepository.CountAsync());
            Assert.Equal(0, await service.CountTrashAsync(paths));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task MoveToTrash_is_idempotent_and_keeps_managed_files()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var asset = await ImportOneImageAsync(paths, source, runThumbnailJobs: true);
            var details = await RequireDetailsAsync(paths, asset.Id);
            var originalPath = RequireFullPath(paths, details.RelativeLibraryPath);
            var sidecarPath = RequireFullPath(paths, details.SidecarPath!);
            var smallPath = RequireFullPath(paths, details.SmallThumbnailPath!);
            var mediumPath = RequireFullPath(paths, details.MediumThumbnailPath!);
            var trashService = new TrashService();

            await trashService.MoveToTrashAsync(paths, asset.Id, "first");
            await trashService.MoveToTrashAsync(paths, asset.Id, "second");

            var deletedAsset = await new AssetRepository(paths).GetByIdAsync(asset.Id);
            var trashRows = await trashService.ListTrashAsync(paths);
            var catalogRows = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery());

            Assert.True(deletedAsset?.IsDeleted);
            Assert.Single(trashRows);
            Assert.Equal("first", trashRows[0].Reason);
            Assert.DoesNotContain(catalogRows, row => row.AssetId == asset.Id);
            Assert.True(File.Exists(originalPath));
            Assert.True(File.Exists(sidecarPath));
            Assert.True(File.Exists(smallPath));
            Assert.True(File.Exists(mediumPath));
            Assert.True(File.Exists(Path.Combine(source, asset.OriginalFilename)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task RestoreFromTrash_makes_asset_visible_again_without_moving_files()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var asset = await ImportOneImageAsync(paths, source, runThumbnailJobs: false);
            var details = await RequireDetailsAsync(paths, asset.Id);
            var originalPath = RequireFullPath(paths, details.RelativeLibraryPath);
            var trashService = new TrashService();

            await trashService.MoveToTrashAsync(paths, asset.Id, "restore-test");
            await trashService.RestoreAsync(paths, asset.Id);

            var restoredAsset = await new AssetRepository(paths).GetByIdAsync(asset.Id);
            var trashRows = await trashService.ListTrashAsync(paths);
            var catalogRows = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery());

            Assert.False(restoredAsset?.IsDeleted);
            Assert.Empty(trashRows);
            Assert.Contains(catalogRows, row => row.AssetId == asset.Id);
            Assert.True(File.Exists(originalPath));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task PermanentlyDelete_requires_confirmation_trash_state_and_deletes_only_managed_files()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var asset = await ImportOneImageAsync(paths, source, runThumbnailJobs: true);
            var details = await RequireDetailsAsync(paths, asset.Id);
            var originalPath = RequireFullPath(paths, details.RelativeLibraryPath);
            var sidecarPath = RequireFullPath(paths, details.SidecarPath!);
            var smallPath = RequireFullPath(paths, details.SmallThumbnailPath!);
            var mediumPath = RequireFullPath(paths, details.MediumThumbnailPath!);
            var sourcePath = Path.Combine(source, asset.OriginalFilename);
            var trashService = new TrashService();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                trashService.PermanentlyDeleteAsync(paths, asset.Id, confirmPermanentDelete: true));

            await trashService.MoveToTrashAsync(paths, asset.Id, "delete-test");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                trashService.PermanentlyDeleteAsync(paths, asset.Id, confirmPermanentDelete: false));

            await trashService.PermanentlyDeleteAsync(paths, asset.Id, confirmPermanentDelete: true);

            var deletedAsset = await new AssetRepository(paths).GetByIdAsync(asset.Id);
            var trashRows = await trashService.ListTrashAsync(paths);
            var catalogRows = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(IncludeDeleted: true));

            Assert.True(deletedAsset?.IsDeleted);
            Assert.NotNull(deletedAsset?.DeletedPermanentlyAtUtc);
            Assert.Empty(trashRows);
            Assert.Contains(catalogRows, row => row.AssetId == asset.Id && row.IsDeleted);
            Assert.False(File.Exists(originalPath));
            Assert.False(File.Exists(sidecarPath));
            Assert.False(File.Exists(smallPath));
            Assert.False(File.Exists(mediumPath));
            Assert.True(File.Exists(sourcePath));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task PermanentlyDelete_handles_missing_cache_files_gracefully()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var asset = await ImportOneImageAsync(paths, source, runThumbnailJobs: true);
            var details = await RequireDetailsAsync(paths, asset.Id);
            File.Delete(RequireFullPath(paths, details.SmallThumbnailPath!));
            File.Delete(RequireFullPath(paths, details.SidecarPath!));

            var trashService = new TrashService();
            await trashService.MoveToTrashAsync(paths, asset.Id);
            await trashService.PermanentlyDeleteAsync(paths, asset.Id, confirmPermanentDelete: true);

            Assert.NotNull((await new AssetRepository(paths).GetByIdAsync(asset.Id))?.DeletedPermanentlyAtUtc);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task PermanentlyDelete_blocks_paths_outside_the_library()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var outsideRoot = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(outsideRoot);
            var outsideFile = Path.Combine(outsideRoot, "outside.jpg");
            await File.WriteAllTextAsync(outsideFile, "do-not-delete");
            var asset = new Asset(
                Id: AssetId.New().Value,
                MediaType: MediaType.Photo,
                LibraryPath: outsideFile,
                OriginalFilename: "outside.jpg",
                LibraryFilename: "outside.jpg",
                Extension: ".jpg",
                FileSize: 13,
                ImportedAtUtc: DateTimeOffset.UtcNow);
            await new AssetRepository(paths).AddAsync(asset);

            var trashService = new TrashService();
            await trashService.MoveToTrashAsync(paths, asset.Id);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                trashService.PermanentlyDeleteAsync(paths, asset.Id, confirmPermanentDelete: true));

            Assert.Contains("outside", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(outsideFile));
            Assert.False(LibraryPathSafety.IsPathInsideLibrary(paths, outsideFile));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(outsideRoot);
        }
    }

    private static async Task<Asset> ImportOneImageAsync(LibraryPaths paths, string source, bool runThumbnailJobs)
    {
        Directory.CreateDirectory(source);
        TestImageFactory.CreatePng(Path.Combine(source, "trash-photo.png"));
        var result = await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
        Assert.Single(result.ImportedAssetIds);

        if (runThumbnailJobs)
        {
            await ThumbnailDrain.RunAsync(paths);
        }

        return await new AssetRepository(paths).GetByIdAsync(result.ImportedAssetIds[0])
            ?? throw new InvalidOperationException("Imported test asset was not found.");
    }

    private static async Task<AssetDetailsView> RequireDetailsAsync(LibraryPaths paths, string assetId)
        => await new LibraryCatalogService().GetAssetDetailsAsync(paths, assetId)
           ?? throw new InvalidOperationException("Asset details were not found.");

    private static string RequireFullPath(LibraryPaths paths, string relativePath)
        => LibraryPathSafety.ResolveLibraryPath(paths, relativePath);
}
