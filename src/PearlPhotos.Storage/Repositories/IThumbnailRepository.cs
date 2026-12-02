using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IThumbnailRepository
{
    Task UpsertPendingAsync(string assetId, CancellationToken cancellationToken = default);

    Task<ThumbnailInfo?> GetAsync(string assetId, CancellationToken cancellationToken = default);

    Task UpdateSmallAsync(string assetId, string status, string? path, CancellationToken cancellationToken = default);

    Task UpdateMediumAsync(string assetId, string status, string? path, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ThumbnailInfo>> ListMissingAsync(int limit = 100, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ThumbnailInfo>> ListAllAsync(int limit = 100, CancellationToken cancellationToken = default);
}
