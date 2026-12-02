using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface IFolderImportPlanner
{
    Task<ImportPlan> PlanAsync(LibraryPaths libraryPaths, string folderPath, CancellationToken cancellationToken = default);
}
