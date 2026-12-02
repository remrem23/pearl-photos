using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class LibraryFolderServiceTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task Add_rescan_remove_and_reactivate_external_library_folder_without_deleting_files()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var mediaFolder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(mediaFolder);
            var mediaPath = Path.Combine(mediaFolder, "IMG_0001.jpg");
            TestImageFactory.CreateJpeg(mediaPath);

            var folderService = new LibraryFolderService();
            var folder = await folderService.AddOrReactivateAsync(
                paths,
                mediaFolder,
                LibraryFolderKind.IPhoneImportDestination,
                makeDefaultImportDestination: true);

            Assert.True(folder.IsActive);
            Assert.True(folder.IsDefaultImportDestination);
            Assert.Equal(Path.GetFullPath(mediaFolder), folder.RootPath);

            var result = await new LibraryFolderIndexer().RescanAsync(paths, folder.Id);

            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(0, result.FailedCount);
            Assert.True(File.Exists(mediaPath));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));

            var activeAssets = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery());
            var asset = Assert.Single(activeAssets);
            Assert.Equal(folder.Id, asset.StorageFolderId);
            Assert.Equal(folder.RootPath, asset.LibraryFolderRootPath);
            Assert.Equal("IMG_0001.jpg", asset.RelativePathWithinFolder);
            Assert.False(asset.IsLibraryManagedOriginal);
            Assert.Equal(mediaPath, asset.AbsoluteLibraryPath);

            await folderService.RemoveAsync(paths, folder.Id);

            Assert.True(File.Exists(mediaPath));
            Assert.DoesNotContain(await folderService.ListAsync(paths), item => item.Id == folder.Id);
            Assert.Empty(await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery()));

            var allFolders = await folderService.ListAsync(paths, includeInactive: true);
            var inactive = Assert.Single(allFolders.Where(item => item.Id == folder.Id));
            Assert.False(inactive.IsActive);
            Assert.False(inactive.IsDefaultImportDestination);

            var reactivated = await folderService.AddOrReactivateAsync(paths, mediaFolder, LibraryFolderKind.IPhoneImportDestination);

            Assert.Equal(folder.Id, reactivated.Id);
            Assert.True(reactivated.IsActive);
            // T126 (D38): its records went with it; added again, the folder is read as a new one.
            Assert.Empty(await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery()));
            await new LibraryFolderIndexer().RescanAsync(paths, reactivated.Id);
            var again = Assert.Single(await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery()));
            Assert.NotEqual(asset.AssetId, again.AssetId);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(mediaFolder);
        }
    }

    [Fact]
    public async Task Remove_refuses_internal_originals_folder()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new LibraryFolderService().RemoveAsync(paths, LibraryFolderRepository.InternalOriginalsFolderId));

            Assert.Contains("internal Originals folder cannot be removed", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
}
