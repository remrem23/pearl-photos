using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface IIPhoneImportExecutor
{
    Task<IPhoneImportExecutionResult> ExecuteAsync(
        LibraryPaths libraryPaths,
        IPhoneImportRequest request,
        CancellationToken cancellationToken = default);

    Task<IPhoneImportExecutionResult> ExecuteAsync(
        LibraryPaths libraryPaths,
        string importSessionId,
        ImportOptions options,
        CancellationToken cancellationToken = default);

    Task<IPhoneImportExecutionResult> ScanPlanAndExecuteAsync(
        LibraryPaths libraryPaths,
        ImportOptions options,
        int? limit = null,
        CancellationToken cancellationToken = default);
}
