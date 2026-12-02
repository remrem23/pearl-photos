using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILibraryLockService
{
    Task<LibraryLockHandle> AcquireAsync(
        LibraryPaths paths,
        LibraryLockMode mode,
        LibraryLockOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<bool> IsLockedAsync(LibraryPaths paths, CancellationToken cancellationToken = default);

    Task<LibraryLockStatus> GetStatusAsync(
        LibraryPaths paths,
        LibraryLockOptions? options = null,
        CancellationToken cancellationToken = default);
}
