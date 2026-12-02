namespace PearlPhotos.Core;

/// <summary>
/// Planned final placement for an original file and its local metadata sidecar.
/// </summary>
public sealed record AssetFileLayout(
    AssetId AssetId,
    string OriginalFilename,
    string LibraryFilename,
    string RelativeOriginalsPath,
    string AbsoluteOriginalsPath,
    string SidecarRelativePath,
    string SidecarAbsolutePath,
    string? StorageFolderId = null,
    string? RelativePathWithinFolder = null,
    string? DestinationRootPath = null,
    bool IsLibraryManagedOriginal = true);
