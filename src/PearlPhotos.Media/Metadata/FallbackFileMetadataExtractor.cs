using PearlPhotos.Core;

namespace PearlPhotos.Media;

/// <summary>
/// Low-confidence local fallback used only when explicitly wired by a caller.
/// </summary>
public sealed class FallbackFileMetadataExtractor : IMetadataExtractor
{
    public Task<MetadataExtractionResult> ExtractAsync(
        LibraryPaths paths,
        Asset asset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(asset);
        cancellationToken.ThrowIfCancellationRequested();

        var metadata = new ExtractedMetadata(
            AssetId: asset.Id,
            MetadataSource: MetadataSources.Fallback,
            MetadataConfidence: MetadataConfidence.Low.ToString(),
            Format: asset.Extension.TrimStart('.').ToUpperInvariant());
        return Task.FromResult(MetadataExtractionResult.Succeeded(metadata));
    }
}

