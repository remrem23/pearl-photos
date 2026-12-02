using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILibraryFolderService
{
    Task<IReadOnlyList<LibraryFolder>> ListAsync(
        LibraryPaths paths,
        bool includeInactive = false,
        CancellationToken cancellationToken = default);

    Task<LibraryFolder> AddOrReactivateAsync(
        LibraryPaths paths,
        string folderPath,
        LibraryFolderKind kind = LibraryFolderKind.UserMedia,
        bool makeDefaultImportDestination = false,
        CancellationToken cancellationToken = default);

    Task<LibraryFolder> ResolveImportDestinationAsync(
        LibraryPaths paths,
        string? folderId,
        string? folderPath,
        CancellationToken cancellationToken = default);

    Task RemoveAsync(
        LibraryPaths paths,
        string folderIdOrPath,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null);

    Task SetDefaultImportDestinationAsync(
        LibraryPaths paths,
        string folderIdOrPath,
        CancellationToken cancellationToken = default);
}
