using PearlPhotos.Core;

namespace PearlPhotos.Media;

public sealed record ThumbnailGenerationResult(
    string AssetId,
    ThumbnailSize Size,
    ThumbnailStatus Status,
    string? OutputPath = null,
    string? RelativePath = null,
    int? Width = null,
    int? Height = null,
    string? Error = null)
{
    /// <summary>Short machine-readable reason (see <see cref="ThumbnailErrorCategories"/>).</summary>
    public string? ErrorCategory { get; init; }

    /// <summary>Source fingerprint the thumbnail was built from.</summary>
    public string? Fingerprint { get; init; }

    public long? DurationMs { get; init; }

    /// <summary>The failure may go away on a later attempt (file locked, timed out).</summary>
    public bool IsTransient { get; init; }
}
