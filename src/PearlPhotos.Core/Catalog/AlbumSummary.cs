namespace PearlPhotos.Core;

/// <summary>
/// Lightweight local album information for desktop selection surfaces.
/// </summary>
public sealed record AlbumSummary(
    string AlbumId,
    string Name,
    int AssetCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);
