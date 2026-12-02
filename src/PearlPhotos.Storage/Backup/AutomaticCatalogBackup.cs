using PearlPhotos.Core;
using PearlPhotos.Diagnostics;

namespace PearlPhotos.Storage;

public enum AutomaticBackupResult
{
    /// <summary>Settings → Backups: automatic backup is off.</summary>
    Disabled,
    /// <summary>A catalog backup (manual or automatic) younger than a week exists.</summary>
    NotDue,
    Created,
    /// <summary>The copy did not finish; nothing else changed. Recorded as an event and shown by Library Health.</summary>
    Failed
}

public sealed record AutomaticBackupOutcome(AutomaticBackupResult Result, string? BackupPath = null, string? Problem = null);

/// <summary>
/// The weekly catalog backup made when Pearl closes: when the newest manual or automatic backup is missing or older
/// than <see cref="Interval"/>, a validated copy of kind <see cref="CatalogBackupKind.Automatic"/> is made through the
/// same <see cref="LibraryBackupService"/> as "Back up catalog now" (temporary file, validation, rename, rotation of its
/// own kind). A failure never throws: it is written as <see cref="DiagnosticEventCodes.CatalogAutomaticBackupFailed"/>,
/// which Library Health shows until a later backup succeeds.
/// </summary>
public sealed class AutomaticCatalogBackup
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    private readonly ILibraryBackupService backupService;
    private readonly TimeProvider clock;

    public AutomaticCatalogBackup(ILibraryBackupService? backupService = null, TimeProvider? clock = null)
    {
        this.backupService = backupService ?? new LibraryBackupService();
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>The newest backup a person would count on (manual or automatic), or null.</summary>
    public static DateTimeOffset? LatestCopyAtUtc(LibraryPaths paths)
        => new CatalogBackupService().List(paths)
            .Where(file => file.Kind is CatalogBackupKind.Manual or CatalogBackupKind.Automatic)
            .Select(file => (DateTimeOffset?)file.CreatedAtUtc)
            .Max();

    public bool IsDue(LibraryPaths paths)
        => LatestCopyAtUtc(paths) is not { } latest || latest > clock.GetUtcNow() || clock.GetUtcNow() - latest >= Interval;

    public async Task<AutomaticBackupOutcome> RunIfDueAsync(LibraryPaths paths, bool enabled, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!enabled)
        {
            return new AutomaticBackupOutcome(AutomaticBackupResult.Disabled);
        }

        try
        {
            if (!IsDue(paths))
            {
                return new AutomaticBackupOutcome(AutomaticBackupResult.NotDue);
            }

            var backup = await backupService.BackupDatabaseAsync(paths, CatalogBackupKind.Automatic, cancellationToken).ConfigureAwait(false);
            return new AutomaticBackupOutcome(AutomaticBackupResult.Created, backup.BackupFilePath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var problem = ex is OperationCanceledException ? "Pearl closed before the copy was finished." : ex.Message;
            await RecordFailureAsync(paths, problem).ConfigureAwait(false);
            return new AutomaticBackupOutcome(AutomaticBackupResult.Failed, Problem: problem);
        }
    }

    public static async Task RecordFailureAsync(LibraryPaths paths, string problem)
    {
        if (!File.Exists(paths.DatabaseFile))
        {
            return;
        }

        // DiagnosticEventWriter never throws: a catalog that cannot even take this row simply has no record.
        await new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync)
            .ErrorAsync(
                DiagnosticModules.Library,
                DiagnosticEventCodes.CatalogAutomaticBackupFailed,
                $"The automatic catalog backup did not finish: {problem}")
            .ConfigureAwait(false);
    }
}
