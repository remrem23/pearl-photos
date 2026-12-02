using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ITrashService
{
    Task MoveToTrashAsync(
        LibraryPaths paths,
        string assetId,
        string? reason = null,
        CancellationToken cancellationToken = default);

    Task RestoreAsync(
        LibraryPaths paths,
        string assetId,
        CancellationToken cancellationToken = default);

    Task PermanentlyDeleteAsync(
        LibraryPaths paths,
        string assetId,
        bool confirmPermanentDelete,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TrashItemView>> ListTrashAsync(
        LibraryPaths paths,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default);

    Task<int> CountTrashAsync(LibraryPaths paths, CancellationToken cancellationToken = default);
}
