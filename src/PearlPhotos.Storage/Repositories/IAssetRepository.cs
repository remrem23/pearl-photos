using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IAssetRepository
{
    Task AddAsync(Asset asset, CancellationToken cancellationToken = default);

    Task<Asset?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Asset>> ListAsync(int limit = 100, int offset = 0, CancellationToken cancellationToken = default);

    Task<int> CountAsync(CancellationToken cancellationToken = default);
    Task<int> CountFavoritesAsync(CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(string assetId, CancellationToken cancellationToken = default);

    Task MarkDeletedAsync(string assetId, DateTimeOffset deletedAtUtc, CancellationToken cancellationToken = default);

    Task RestoreAsync(string assetId, CancellationToken cancellationToken = default);

    Task MarkPermanentlyDeletedAsync(
        string assetId,
        DateTimeOffset deletedAtUtc,
        CancellationToken cancellationToken = default);

    Task SetFavoriteAsync(string assetId, bool isFavorite, CancellationToken cancellationToken = default);

    Task UpdateMetadataFieldsAsync(
        string assetId,
        DateTimeOffset? takenAtUtc,
        int? width,
        int? height,
        long? durationMs,
        CancellationToken cancellationToken = default);
}
