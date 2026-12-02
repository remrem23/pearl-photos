using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILibraryManifestService
{
    Task<LibraryManifest> CreateManifestAsync(LibraryPaths paths, CancellationToken cancellationToken = default);

    Task<LibraryManifest?> ReadManifestAsync(LibraryPaths paths, CancellationToken cancellationToken = default);

    Task WriteManifestAsync(LibraryPaths paths, LibraryManifest manifest, CancellationToken cancellationToken = default);

    LibraryValidationResult ValidateManifest(LibraryPaths paths, LibraryManifest? manifest);
}
