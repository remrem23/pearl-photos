using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// Minimal storage boundary for future library operations.
/// </summary>
public interface IStorageService
{
    ValueTask<bool> CanOpenLibraryAsync(LibraryInfo library, CancellationToken cancellationToken = default);
}
