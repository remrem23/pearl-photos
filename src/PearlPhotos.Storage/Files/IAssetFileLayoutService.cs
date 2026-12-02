using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IAssetFileLayoutService
{
    AssetFileLayout PlanOriginalPath(
        LibraryPaths libraryPaths,
        AssetId assetId,
        string originalFilename,
        DateTimeOffset? takenAtUtc,
        DateTimeOffset importedAtUtc);

    AssetFileLayout PlanOriginalPathInFolder(
        LibraryPaths libraryPaths,
        LibraryFolder destinationFolder,
        AssetId assetId,
        string originalFilename,
        DateTimeOffset? takenAtUtc,
        DateTimeOffset importedAtUtc);

    string SanitizeFileName(string filename);

    string GetSafeExtension(string filename);
}
