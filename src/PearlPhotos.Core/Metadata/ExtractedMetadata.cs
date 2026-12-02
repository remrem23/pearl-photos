namespace PearlPhotos.Core;

/// <summary>
/// Basic local metadata extracted from an imported original.
/// </summary>
public sealed record ExtractedMetadata(
    string AssetId,
    string MetadataSource,
    string MetadataConfidence,
    DateTimeOffset? TakenAtUtc = null,
    int? Width = null,
    int? Height = null,
    long? DurationMs = null,
    string? CameraMake = null,
    string? CameraModel = null,
    string? LensModel = null,
    double? GpsLat = null,
    double? GpsLon = null,
    string? Orientation = null,
    string? Format = null,
    string? Iso = null,
    string? Aperture = null,
    string? ShutterSpeed = null,
    string? FocalLength = null,
    string? ContentIdentifier = null,
    string? MediaGroupUuid = null,
    string? QuickTimeContentIdentifier = null,
    bool? LivePhotoHint = null,
    string? RawJson = null);
