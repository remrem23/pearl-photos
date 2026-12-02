using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILivePhotoRepository
{
    Task UpsertAsync(LivePhoto livePhoto, CancellationToken cancellationToken = default);

    Task<LivePhoto?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<LivePhoto?> GetByStillAssetIdAsync(string stillAssetId, CancellationToken cancellationToken = default);

    Task<LivePhoto?> GetByMotionAssetIdAsync(string motionAssetId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LivePhoto>> ListAsync(int limit = 200, int offset = 0, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LivePhoto>> ListIncompleteAsync(int limit = 200, CancellationToken cancellationToken = default);

    Task<int> CountByStatusAsync(LivePhotoPairingStatus status, CancellationToken cancellationToken = default);
}
