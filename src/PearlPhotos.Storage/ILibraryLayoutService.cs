using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILibraryLayoutService
{
    LibraryPaths GetPaths(string rootPath);

    Task<LibraryPaths> CreateLayoutAsync(string rootPath, CancellationToken cancellationToken = default);

    LibraryValidationResult ValidateLayout(string rootPath);
}
