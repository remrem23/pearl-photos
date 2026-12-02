namespace PearlPhotos.Core;

public enum ViewerMode
{
    Photo,
    Video,
    LivePhoto,
    Unsupported,
    Missing
}

/// <summary>
/// Read-only viewer model for opening one selected asset. Grid surfaces must keep using thumbnails.
/// </summary>
public sealed record ViewerAssetView(
    string AssetId,
    MediaType MediaType,
    string OriginalFilename,
    string LibraryFilename,
    string RelativeLibraryPath,
    string? AbsoluteLibraryPath,
    long FileSize,
    DateTimeOffset? TakenAtUtc,
    DateTimeOffset ImportedAtUtc,
    int? Width,
    int? Height,
    long? DurationMs,
    string? Orientation,
    bool IsFavorite,
    string? SmallThumbnailPath,
    string? MediumThumbnailPath,
    bool IsLivePhoto,
    string? LivePhotoId,
    LivePhotoPairingStatus? LivePhotoStatus,
    string? LivePhotoMotionAssetId,
    string? LivePhotoStillAssetId,
    bool IsLivePhotoMotionComponent,
    bool IsLivePhotoStillComponent,
    ViewerMode ViewerMode,
    bool CanLoadOriginal,
    bool MissingOriginal,
    string? UnsupportedReason,
    string? CameraMake = null,
    string? CameraModel = null,
    string? LensModel = null,
    string? Format = null,
    string? MetadataConfidence = null,
    string? Iso = null,
    string? Aperture = null,
    string? ShutterSpeed = null,
    string? FocalLength = null,
    double? GpsLat = null,
    double? GpsLon = null);

public sealed record ViewerNavigationContext(
    string CurrentAssetId,
    string? PreviousAssetId,
    string? NextAssetId,
    int TotalCount,
    int CurrentIndex,
    string? QuerySummary,
    IReadOnlyList<LibraryAssetView>? VisibleItems = null);
