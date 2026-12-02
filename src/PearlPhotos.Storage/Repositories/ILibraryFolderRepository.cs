using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILibraryFolderRepository
{
    Task AddAsync(LibraryFolder folder, CancellationToken cancellationToken = default);

    Task UpsertAsync(LibraryFolder folder, CancellationToken cancellationToken = default);

    Task<LibraryFolder?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<LibraryFolder?> FindByRootPathAsync(string rootPath, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LibraryFolder>> ListAsync(bool includeInactive = false, CancellationToken cancellationToken = default);

    Task SetActiveAsync(string id, bool isActive, DateTimeOffset updatedAtUtc, CancellationToken cancellationToken = default);

    Task SetDefaultImportDestinationAsync(string id, DateTimeOffset updatedAtUtc, CancellationToken cancellationToken = default);
}
