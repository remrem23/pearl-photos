using PearlPhotos.Core;

namespace PearlPhotos.Diagnostics;

/// <summary>
/// Diagnostics for a long run of small steps, such as an import's files (T71): Info notes are kept in memory and written
/// together, a warning or error is written at once with the notes before it. Each separate write is its own database
/// transaction, which cost the iPhone import about 9 ms a note and three notes a file. At most a second or a hundred
/// notes are held; <see cref="FlushAsync"/> writes the rest, and a crash loses only those.
/// </summary>
public sealed class BufferedDiagnosticEventWriter : IDiagnosticEventWriter
{
    private const int MaxHeld = 100;
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(1);

    private readonly Func<IReadOnlyList<DiagnosticEvent>, CancellationToken, Task> writeManyAsync;
    private readonly List<DiagnosticEvent> held = [];
    private DateTimeOffset heldSince;

    public BufferedDiagnosticEventWriter(Func<IReadOnlyList<DiagnosticEvent>, CancellationToken, Task> writeManyAsync)
    {
        this.writeManyAsync = writeManyAsync ?? throw new ArgumentNullException(nameof(writeManyAsync));
    }

    public Task WriteAsync(DiagnosticEvent diagnosticEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvent);
        if (held.Count == 0)
        {
            heldSince = DateTimeOffset.UtcNow;
        }

        held.Add(diagnosticEvent);
        return diagnosticEvent.Severity != DiagnosticSeverity.Info || held.Count >= MaxHeld || DateTimeOffset.UtcNow - heldSince >= MaxAge
            ? FlushAsync(cancellationToken)
            : Task.CompletedTask;
    }

    /// <summary>Writes what is held, in the order it came.</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        if (held.Count == 0)
        {
            return;
        }

        var events = held.ToArray();
        held.Clear();
        try
        {
            await writeManyAsync(events, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // As for DiagnosticEventWriter: a failed diagnostic write must not fail the work it describes.
        }
    }

    public Task InfoAsync(string module, string eventCode, string message, string? operationId = null, string? assetId = null, CancellationToken cancellationToken = default)
        => WriteAsync(DiagnosticEventWriter.Create(DiagnosticSeverity.Info, module, eventCode, message, operationId, assetId), cancellationToken);

    public Task WarningAsync(string module, string eventCode, string message, string? operationId = null, string? assetId = null, CancellationToken cancellationToken = default)
        => WriteAsync(DiagnosticEventWriter.Create(DiagnosticSeverity.Warning, module, eventCode, message, operationId, assetId), cancellationToken);

    public Task ErrorAsync(string module, string eventCode, string message, string? operationId = null, string? assetId = null, CancellationToken cancellationToken = default)
        => WriteAsync(DiagnosticEventWriter.Create(DiagnosticSeverity.Error, module, eventCode, message, operationId, assetId), cancellationToken);
}
