namespace PearlPhotos.Core;

/// <summary>
/// Read-only row for the local app Trash page and CLI inspection.
/// </summary>
public sealed record TrashItemView(
    string TrashItemId,
    string AssetId,
    string OriginalFilename,
    MediaType MediaType,
    long FileSize,
    DateTimeOffset DeletedAtUtc,
    string? OriginalLocation,
    string? Reason,
    string? SmallThumbnailPath,
    ThumbnailStatus SmallThumbnailStatus,
    string? MediumThumbnailPath,
    ThumbnailStatus MediumThumbnailStatus,
    string RelativeLibraryPath,
    string? AbsoluteLibraryPath,
    string? SidecarPath)
{
    /// <summary>
    /// True when the original lives in a registered library folder (a folder indexed in place or an iPhone import
    /// destination). Permanent delete then removes the item from Pearl only; the file stays on disk. Only files
    /// Pearl copied into its own Originals folder are deleted (see <c>AssetOriginalPathResolver.IsOriginalFileManagedByLibrary</c>).
    /// </summary>
    public bool OriginalStaysOnDiskAfterPermanentDelete
        => RelativeLibraryPath.StartsWith("LibraryFolders/", StringComparison.OrdinalIgnoreCase);
}
