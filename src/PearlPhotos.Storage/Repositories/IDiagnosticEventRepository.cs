using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IDiagnosticEventRepository
{
    Task AddAsync(DiagnosticEvent diagnosticEvent, CancellationToken cancellationToken = default);

    Task AddRangeAsync(IReadOnlyList<DiagnosticEvent> diagnosticEvents, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiagnosticEvent>> ListRecentAsync(int limit = 100, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiagnosticEvent>> ListBySeverityAsync(
        DiagnosticSeverity severity,
        int limit = 100,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiagnosticEvent>> ListByAssetIdAsync(
        string assetId,
        int limit = 100,
        CancellationToken cancellationToken = default);

    Task<int> CountBySeverityAsync(DiagnosticSeverity severity, CancellationToken cancellationToken = default);
}
