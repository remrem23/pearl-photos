using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed record LibraryStartupRecoveryReport(
    PreviousShutdown PreviousShutdown,
    ImportRecoveryReport Imports,
    int ThumbnailsRequeued,
    int JobsRequeued,
    StagingReport Staging)
{
    public bool ChangedAnything => Imports.Total + Imports.SessionsClosed + ThumbnailsRequeued + JobsRequeued > 0;
}

/// <summary>
/// Runs when a library is opened, after the catalog is known to be healthy and migrated, and before any worker
/// starts. Puts Pearl's own interrupted work back into a consistent state: finishes or closes interrupted imports,
/// returns "Running" thumbnails and jobs to the queue, and classifies Staging (report only; nothing is deleted here).
/// Every step is idempotent and none of them deletes, moves over, renames or rewrites an original.
/// </summary>
public sealed class LibraryStartupRecoveryService
{
    /// <summary>Unless the previous session crashed, a Running job may belong to another process (the CLI); only old ones are reset.</summary>
    public static readonly TimeSpan CleanShutdownStaleJobAge = TimeSpan.FromMinutes(10);

    private readonly ImportRecoveryService importRecovery;
    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;

    public LibraryStartupRecoveryService(
        ImportRecoveryService? importRecovery = null,
        Func<Func<Task>, CancellationToken, Task>? writeGate = null)
    {
        this.importRecovery = importRecovery ?? new ImportRecoveryService();
        this.writeGate = writeGate ?? ((action, _) => action());
    }

    public async Task<LibraryStartupRecoveryReport> RunAsync(
        LibraryPaths paths,
        PreviousShutdown previousShutdown,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ImportRecoveryReport imports = new(0, 0, 0, 0, 0, 0);
        int thumbnails = 0, jobs = 0;
        await writeGate(
                async () =>
                {
                    imports = await importRecovery.RecoverAsync(paths, cancellationToken).ConfigureAwait(false);
                    thumbnails = await new ThumbnailStateStore(paths).RecoverInterruptedAsync(cancellationToken).ConfigureAwait(false);
                    // After a crash every Running job is dead. Otherwise one may belong to the CLI helper, so only old ones.
                    jobs = await new CatalogHealthQueries(paths)
                        .ResetRunningJobsAsync(previousShutdown == PreviousShutdown.Abnormal ? null : CleanShutdownStaleJobAge, cancellationToken)
                        .ConfigureAwait(false);
                },
                cancellationToken)
            .ConfigureAwait(false);

        var staging = await new StagingRecoveryService().ScanAsync(paths, cancellationToken).ConfigureAwait(false);
        var report = new LibraryStartupRecoveryReport(previousShutdown, imports, thumbnails, jobs, staging);
        await WriteDiagnosticsAsync(paths, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    private static async Task WriteDiagnosticsAsync(LibraryPaths paths, LibraryStartupRecoveryReport report, CancellationToken cancellationToken)
    {
        try
        {
            var repository = new DiagnosticEventRepository(paths);
            if (report.PreviousShutdown == PreviousShutdown.Abnormal)
            {
                await repository.AddAsync(Event(DiagnosticSeverity.Warning, DiagnosticEventCodes.PreviousSessionEndedAbnormally,
                        "Pearl Photos did not close normally last time; interrupted work was checked. This alone does not mean anything is damaged."), cancellationToken)
                    .ConfigureAwait(false);
            }

            if (report.ChangedAnything)
            {
                var imports = report.Imports;
                await repository.AddAsync(Event(DiagnosticSeverity.Info, DiagnosticEventCodes.StartupRecoveryCompleted,
                        $"Startup recovery: imports completed {imports.CompletedFromDestination + imports.CompletedFromStaging + imports.AlreadyCommitted}, "
                        + $"closed as interrupted {imports.MarkedInterrupted}, conflicts left untouched {imports.Conflicts}; "
                        + $"thumbnails requeued {report.ThumbnailsRequeued}; background jobs requeued {report.JobsRequeued}."), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // Diagnostics are best effort.
        }

        static DiagnosticEvent Event(DiagnosticSeverity severity, string code, string message)
            => new(AssetId.New().Value, severity, DiagnosticModules.Library, code, message, DateTimeOffset.UtcNow);
    }
}
