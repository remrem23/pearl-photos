using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IDiagnosticService
{
    Task<DiagnosticSummaryView> GetSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default);

    Task<PerformanceSummaryView> GetPerformanceSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiagnosticEventView>> ListRecentAsync(
        LibraryPaths paths,
        int limit = 200,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiagnosticEventView>> ListErrorsAsync(
        LibraryPaths paths,
        int limit = 200,
        CancellationToken cancellationToken = default);

    Task<string> ExportReportAsync(
        LibraryPaths paths,
        DiagnosticExportOptions options,
        CancellationToken cancellationToken = default);
}
