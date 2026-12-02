using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILibraryDatabaseService
{
    Task InitializeAsync(LibraryPaths paths, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(LibraryPaths paths, CancellationToken cancellationToken = default);

    Task<int> GetSchemaVersionAsync(LibraryPaths paths, CancellationToken cancellationToken = default);

    Task<LibraryValidationResult> ValidateAsync(LibraryPaths paths, CancellationToken cancellationToken = default);
}
