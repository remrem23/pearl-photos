namespace PearlPhotos.Core;

/// <summary>
/// Result of a metadata extraction attempt for one asset.
/// </summary>
public sealed record MetadataExtractionResult(
    string AssetId,
    bool Success,
    ExtractedMetadata? Metadata = null,
    string? ErrorCode = null,
    string? ErrorMessage = null)
{
    public static MetadataExtractionResult Succeeded(ExtractedMetadata metadata)
        => new(metadata.AssetId, Success: true, Metadata: metadata);

    public static MetadataExtractionResult Failed(string assetId, string errorCode, string errorMessage)
        => new(assetId, Success: false, Metadata: null, ErrorCode: errorCode, ErrorMessage: errorMessage);
}

