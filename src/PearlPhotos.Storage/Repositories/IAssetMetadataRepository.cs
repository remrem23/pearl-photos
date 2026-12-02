using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IAssetMetadataRepository
{
    Task UpsertAsync(ExtractedMetadata metadata, CancellationToken cancellationToken = default);

    Task<ExtractedMetadata?> GetByAssetIdAsync(string assetId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ExtractedMetadata>> ListRecentAsync(int limit = 100, CancellationToken cancellationToken = default);
}

