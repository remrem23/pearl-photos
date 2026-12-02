using PearlPhotos.Core;

namespace PearlPhotos.Diagnostics;

/// <summary>
/// Privacy-safe local diagnostics boundary. Implementations must not upload events.
/// </summary>
public interface IDiagnosticEventWriter
{
    Task WriteAsync(DiagnosticEvent diagnosticEvent, CancellationToken cancellationToken = default);

    Task InfoAsync(
        string module,
        string eventCode,
        string message,
        string? operationId = null,
        string? assetId = null,
        CancellationToken cancellationToken = default);

    Task WarningAsync(
        string module,
        string eventCode,
        string message,
        string? operationId = null,
        string? assetId = null,
        CancellationToken cancellationToken = default);

    Task ErrorAsync(
        string module,
        string eventCode,
        string message,
        string? operationId = null,
        string? assetId = null,
        CancellationToken cancellationToken = default);
}
