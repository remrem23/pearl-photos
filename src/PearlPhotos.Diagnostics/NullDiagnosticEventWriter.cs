using PearlPhotos.Core;

namespace PearlPhotos.Diagnostics;

public sealed class NullDiagnosticEventWriter : IDiagnosticEventWriter
{
    public static NullDiagnosticEventWriter Instance { get; } = new();

    private NullDiagnosticEventWriter()
    {
    }

    public Task WriteAsync(DiagnosticEvent diagnosticEvent, CancellationToken cancellationToken = default)
    {
        _ = diagnosticEvent;
        _ = cancellationToken;
        return Task.CompletedTask;
    }

    public Task InfoAsync(
        string module,
        string eventCode,
        string message,
        string? operationId = null,
        string? assetId = null,
        CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task WarningAsync(
        string module,
        string eventCode,
        string message,
        string? operationId = null,
        string? assetId = null,
        CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task ErrorAsync(
        string module,
        string eventCode,
        string message,
        string? operationId = null,
        string? assetId = null,
        CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
