using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface IFolderImportExecutor
{
    Task<FolderImportExecutionResult> ExecuteAsync(
        LibraryPaths libraryPaths,
        string importSessionId,
        CancellationToken cancellationToken = default);

    Task<FolderImportExecutionResult> ExecuteAsync(
        LibraryPaths libraryPaths,
        string importSessionId,
        ImportOptions options,
        CancellationToken cancellationToken = default);

    Task<FolderImportExecutionResult> PlanAndExecuteAsync(
        LibraryPaths libraryPaths,
        string folderPath,
        CancellationToken cancellationToken = default);

    Task<FolderImportExecutionResult> PlanAndExecuteAsync(
        LibraryPaths libraryPaths,
        string folderPath,
        ImportOptions options,
        CancellationToken cancellationToken = default);
}
