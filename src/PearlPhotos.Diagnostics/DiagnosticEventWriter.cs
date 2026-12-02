using PearlPhotos.Core;

namespace PearlPhotos.Diagnostics;

public sealed class DiagnosticEventWriter : IDiagnosticEventWriter
{
    private readonly Func<DiagnosticEvent, CancellationToken, Task> writeAsync;

    public DiagnosticEventWriter(Func<DiagnosticEvent, CancellationToken, Task> writeAsync)
    {
        this.writeAsync = writeAsync ?? throw new ArgumentNullException(nameof(writeAsync));
    }

    public async Task WriteAsync(DiagnosticEvent diagnosticEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvent);

        try
        {
            await writeAsync(diagnosticEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Diagnostics are explanatory support data. A failed diagnostic write must not crash import,
            // thumbnail, metadata, or Trash operations.
        }
    }

    public Task InfoAsync(
        string module,
        string eventCode,
        string message,
        string? operationId = null,
        string? assetId = null,
        CancellationToken cancellationToken = default)
        => WriteAsync(Create(DiagnosticSeverity.Info, module, eventCode, message, operationId, assetId), cancellationToken);

    public Task WarningAsync(
        string module,
        string eventCode,
        string message,
        string? operationId = null,
        string? assetId = null,
        CancellationToken cancellationToken = default)
        => WriteAsync(Create(DiagnosticSeverity.Warning, module, eventCode, message, operationId, assetId), cancellationToken);

    public Task ErrorAsync(
        string module,
        string eventCode,
        string message,
        string? operationId = null,
        string? assetId = null,
        CancellationToken cancellationToken = default)
        => WriteAsync(Create(DiagnosticSeverity.Error, module, eventCode, message, operationId, assetId), cancellationToken);

    internal static DiagnosticEvent Create(
        DiagnosticSeverity severity,
        string module,
        string eventCode,
        string message,
        string? operationId,
        string? assetId)
    {
        if (string.IsNullOrWhiteSpace(module))
        {
            throw new ArgumentException("Diagnostic module cannot be empty.", nameof(module));
        }

        if (string.IsNullOrWhiteSpace(eventCode))
        {
            throw new ArgumentException("Diagnostic event code cannot be empty.", nameof(eventCode));
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException("Diagnostic message cannot be empty.", nameof(message));
        }

        return new DiagnosticEvent(
            Id: AssetId.New().Value,
            Severity: severity,
            Module: module.Trim(),
            EventCode: eventCode.Trim(),
            Message: message.Trim(),
            CreatedAtUtc: DateTimeOffset.UtcNow,
            OperationId: string.IsNullOrWhiteSpace(operationId) ? null : operationId.Trim(),
            AssetId: string.IsNullOrWhiteSpace(assetId) ? null : assetId.Trim());
    }
}
