using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ITrashRepository
{
    Task AddAsync(TrashItem item, CancellationToken cancellationToken = default);

    Task<TrashItem?> GetByAssetIdAsync(string assetId, CancellationToken cancellationToken = default);

    Task<TrashItem?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TrashItemView>> ListAsync(
        LibraryPaths paths,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default);

    Task RemoveByAssetIdAsync(string assetId, CancellationToken cancellationToken = default);

    Task<int> CountAsync(CancellationToken cancellationToken = default);
}
