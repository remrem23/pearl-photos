using System.Globalization;
using System.Text.Json;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public enum LibraryOpenState
{
    /// <summary>The catalog opened normally (or there is none yet and this is a new library).</summary>
    Ready,
    /// <summary>The catalog is damaged or missing; the library must go through recovery before normal use.</summary>
    NeedsRecovery,
    /// <summary>Another process holds the catalog (busy or open in another window).</summary>
    Busy,
    /// <summary>The catalog cannot be written (read-only folder, access denied).</summary>
    ReadOnly
}

public sealed record LibraryOpenAssessment(
    LibraryOpenState State,
    DatabaseHealthResult Database,
    PreviousShutdown PreviousShutdown,
    string Reason)
{
    public bool CanOpen => State == LibraryOpenState.Ready;
}

public sealed record CatalogRecoveryResult(
    string RecoveryFolder,
    string? PreservedCatalogPath,
    string RestoredBackupPath,
    DateTimeOffset BackupCreatedAtUtc,
    int BackupSchemaVersion);

/// <summary>A restore chosen by the person: what was restored, and the backup of the catalog as it was just before.</summary>
public sealed record CatalogRestore(CatalogRecoveryResult Result, CatalogBackupFile BeforeRestore);

public sealed class CatalogRecoveryException : IOException
{
    public CatalogRecoveryException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The catalog is damaged or missing: the library is shown in its recovery state instead of being opened.</summary>
public sealed class LibraryNeedsRecoveryException : InvalidOperationException
{
    public LibraryNeedsRecoveryException(LibraryPaths paths, LibraryOpenAssessment assessment, Exception? inner = null)
        : base("Library needs attention: " + assessment.Reason, inner)
    {
        Paths = paths;
        Assessment = assessment;
    }

    public LibraryPaths Paths { get; }

    public LibraryOpenAssessment Assessment { get; }
}

/// <summary>
/// Decides whether a library's catalog can be opened, and restores a damaged or missing catalog from a validated
/// backup. The damaged database (and its -wal/-shm files) is always preserved under <c>Database/Recovery/&lt;stamp&gt;</c>
/// before anything replaces it; the replacement is a validated copy of the backup that is renamed into place last.
/// Nothing outside <c>Database/</c> is touched: originals, library folders and cache are never modified here.
/// </summary>
public sealed class CatalogRecoveryService
{
    public const string RecoveryFolderName = "Recovery";

    private readonly CatalogBackupService backups;
    private readonly DatabaseHealthChecker checker;
    private readonly Func<string, Task>? faultHook;

    public CatalogRecoveryService(CatalogBackupService? backups = null, DatabaseHealthChecker? checker = null, Func<string, Task>? faultHook = null)
    {
        this.backups = backups ?? new CatalogBackupService();
        this.checker = checker ?? new DatabaseHealthChecker();
        this.faultHook = faultHook;
    }

    public static string GetRecoveryRoot(LibraryPaths paths) => Path.Combine(paths.Database, RecoveryFolderName);

    /// <summary>
    /// Cheap check before the catalog is opened. After an abnormal shutdown SQLite's quick_check is added. A crash alone
    /// is never reported as damage: only a failed check is.
    /// </summary>
    public async Task<LibraryOpenAssessment> AssessAsync(LibraryPaths paths, PreviousShutdown previous, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var health = await checker.QuickCheckAsync(paths.DatabaseFile, runQuickCheck: previous == PreviousShutdown.Abnormal, cancellationToken)
            .ConfigureAwait(false);
        return health.Status switch
        {
            DatabaseHealthStatus.Healthy => new(LibraryOpenState.Ready, health, previous, health.Summary),
            DatabaseHealthStatus.Missing or DatabaseHealthStatus.Empty when !LibraryDatabaseService.HasEvidenceOfExistingCatalog(paths)
                => new(LibraryOpenState.Ready, health, previous, "New library: the catalog will be created."),
            DatabaseHealthStatus.Locked => new(LibraryOpenState.Busy, health, previous, health.Summary),
            DatabaseHealthStatus.ReadOnly => new(LibraryOpenState.ReadOnly, health, previous, health.Summary),
            _ => new(LibraryOpenState.NeedsRecovery, health, previous, health.Summary)
        };
    }

    /// <summary>
    /// Restores the newest validated catalog backup. Steps: preserve the current catalog files in a new recovery folder
    /// (copies, verified by size) → copy the backup to a temporary file → validate it → move the old -wal/-shm into the
    /// recovery folder → rename the temporary file over the catalog. Any failure before the last step leaves the
    /// current catalog exactly as it was.
    /// </summary>
    public async Task<CatalogRecoveryResult> RestoreLatestValidBackupAsync(LibraryPaths paths, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var found = await backups.FindLatestValidAsync(paths, cancellationToken).ConfigureAwait(false)
            ?? throw new CatalogRecoveryException(Strings.Restore_NoValidBackupFound);
        return await RestoreAsync(paths, found.Backup, found.Validation, reason, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Settings → Backups → Restore… (T50): the catalog goes back to the chosen backup. The chosen file must be one of
    /// the library's own backups and pass validation; the current catalog is first saved as a validated backup of kind
    /// Before restore (if that cannot be made, nothing changes), so the person can change their mind. Only the catalog
    /// changes; no photo or other file is touched. The library must be closed (no session) while this runs.
    /// </summary>
    public async Task<CatalogRestore> RestoreChosenAsync(LibraryPaths paths, string backupPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var chosen = backups.List(paths).FirstOrDefault(file => string.Equals(Path.GetFullPath(file.Path), Path.GetFullPath(backupPath), StringComparison.OrdinalIgnoreCase))
            ?? throw new CatalogRecoveryException(Strings.Restore_NotThisLibrarysBackup);
        var validation = await backups.ValidateAsync(chosen.Path, cancellationToken).ConfigureAwait(false);
        if (!validation.IsValid)
        {
            throw new CatalogRecoveryException(PearlText.Format(Strings.Restore_BackupNotValid, validation.Problem));
        }

        CatalogBackupFile current;
        try
        {
            // The chosen backup may itself be the oldest "Before restore" copy: its rotation must not remove it (T90).
            current = await backups.CreateAsync(paths, CatalogBackupKind.BeforeRestore, cancellationToken: cancellationToken, keep: [chosen.Path]).ConfigureAwait(false);
        }
        catch (CatalogBackupException ex)
        {
            throw new CatalogRecoveryException(PearlText.Format(Strings.Restore_CouldNotSaveCurrent, ex.Message), ex);
        }

        var result = await RestoreAsync(paths, chosen, validation, $"Restore of {chosen.FileName} chosen in Settings.", cancellationToken).ConfigureAwait(false);
        return new CatalogRestore(result, current);
    }

    public async Task<CatalogRecoveryResult> RestoreAsync(
        LibraryPaths paths,
        CatalogBackupFile backup,
        CatalogBackupValidation validation,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var stamp = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var folder = UniqueDirectory(Path.Combine(GetRecoveryRoot(paths), stamp));
        var temp = paths.DatabaseFile + ".restoring";
        string? preserved = null;
        try
        {
            Directory.CreateDirectory(folder);

            // 1. Preserve the current (damaged) catalog. It stays in place until the very last step.
            preserved = await PreserveCurrentCatalogAsync(paths.DatabaseFile, folder, cancellationToken).ConfigureAwait(false);
            await InvokeHookAsync("preserved").ConfigureAwait(false);

            // 2. Copy the backup to a temporary file next to the catalog and validate that copy.
            DeleteIfExists(temp);
            await CopyVerifiedAsync(backup.Path, temp, cancellationToken).ConfigureAwait(false);
            await InvokeHookAsync("copied").ConfigureAwait(false);
            var copyValidation = await backups.ValidateAsync(temp, cancellationToken).ConfigureAwait(false);
            if (!copyValidation.IsValid)
            {
                throw new CatalogRecoveryException(PearlText.Format(Strings.Restore_CopyNotValid, copyValidation.Problem));
            }

            // 3. The old -wal/-shm belong to the damaged file; they must not be replayed onto the restored catalog.
            //    Their copies are already in the recovery folder.
            foreach (var companion in Companions(paths.DatabaseFile))
            {
                DeleteIfExists(companion);
            }

            // 4. Switch.
            await InvokeHookAsync("switch").ConfigureAwait(false);
            await ReplaceWithRetryAsync(temp, paths.DatabaseFile, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not CatalogRecoveryException)
        {
            DeleteIfExists(temp);
            throw new CatalogRecoveryException(
                StorageErrors.IsDiskFull(ex)
                    ? PearlText.Format(Strings.Restore_DiskFull, StorageErrors.DiskFullMessage)
                    : PearlText.Format(Strings.Restore_CouldNotRestore, StorageErrors.Describe(ex)),
                ex);
        }
        catch
        {
            DeleteIfExists(temp);
            throw;
        }

        var result = new CatalogRecoveryResult(folder, preserved, backup.Path, backup.CreatedAtUtc, validation.SchemaVersion);
        try
        {
            await File.WriteAllTextAsync(
                    Path.Combine(folder, "RECOVERY.json"),
                    JsonSerializer.Serialize(new
                    {
                        reason,
                        recovered_at_utc = DateTimeOffset.UtcNow,
                        restored_backup = Path.GetFileName(backup.Path),
                        backup_created_at_utc = backup.CreatedAtUtc,
                        backup_schema_version = validation.SchemaVersion,
                        preserved_catalog = preserved is null ? null : Path.GetFileName(preserved)
                    }, new JsonSerializerOptions { WriteIndented = true }),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The recovery itself succeeded; the note is only for people.
        }

        return result;
    }

    /// <summary>
    /// Copies the catalog and its -wal/-shm/-journal into the recovery folder. A companion can disappear while this runs:
    /// when the last connection to the catalog closes (one still letting go after the library closed), SQLite folds the
    /// -wal into the catalog and deletes the companions. A companion that is gone has nothing left to preserve and is
    /// skipped, but the catalog was copied before the -wal was folded into it, so the whole set is copied once more.
    /// </summary>
    private async Task<string?> PreserveCurrentCatalogAsync(string databaseFile, string folder, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            string? preserved = null;
            if (File.Exists(databaseFile))
            {
                preserved = Path.Combine(folder, Path.GetFileName(databaseFile));
                await CopyVerifiedAsync(databaseFile, preserved, cancellationToken).ConfigureAwait(false);
            }

            var vanished = false;
            foreach (var companion in Companions(databaseFile))
            {
                if (!File.Exists(companion))
                {
                    continue;
                }

                var destination = Path.Combine(folder, Path.GetFileName(companion));
                try
                {
                    await InvokeHookAsync("preserving companion").ConfigureAwait(false);
                    await CopyVerifiedAsync(companion, destination, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    // Gone between the check and the copy (or before the size check): no part-copy is kept.
                    DeleteIfExists(destination);
                    vanished = true;
                }
            }

            if (!vanished || attempt == 2)
            {
                return preserved;
            }

            // The folder is new and holds only the copies made above.
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>
    /// The switch itself. Windows refuses to replace a file for a moment while something still has it open (a connection
    /// that is closing, a virus scanner looking at the new file): try again for up to about five seconds.
    /// </summary>
    private static async Task ReplaceWithRetryAsync(string source, string destination, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 33 && !StorageErrors.IsDiskFull(ex))
            {
                await Task.Delay(150, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static IReadOnlyList<string> Companions(string databaseFile)
        => [databaseFile + "-wal", databaseFile + "-shm", databaseFile + "-journal"];

    private static async Task CopyVerifiedAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        if (new FileInfo(source).Length != new FileInfo(destination).Length)
        {
            throw new IOException($"Copy of {Path.GetFileName(source)} is incomplete.");
        }
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string UniqueDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return path;
        }

        for (var index = 1; ; index++)
        {
            var candidate = $"{path}_{index:00}";
            if (!Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private Task InvokeHookAsync(string stage) => faultHook?.Invoke(stage) ?? Task.CompletedTask;
}
