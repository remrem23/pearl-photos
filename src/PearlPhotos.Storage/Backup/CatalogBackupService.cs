using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public enum CatalogBackupKind
{
    Manual,
    PreMigration,
    PreRecovery,
    /// <summary>The weekly copy made when Pearl closes (<see cref="AutomaticCatalogBackup"/>).</summary>
    Automatic,
    /// <summary>Made before records of missing files are removed (Library Health, T21).</summary>
    BeforeCleanup,
    /// <summary>The catalog as it was just before another backup was restored (so the person can change their mind).</summary>
    BeforeRestore
}

/// <summary>
/// How many catalog backups of each kind are kept. Each kind is rotated on its own, so automatic copies never push out
/// manual ones. The newest valid backup is never removed.
/// </summary>
public sealed record CatalogBackupRetention(int Manual, int PreMigration, int PreRecovery, int Automatic = 4, int BeforeCleanup = 5, int BeforeRestore = 5)
{
    public static CatalogBackupRetention Default { get; } = new(Manual: 10, PreMigration: 5, PreRecovery: 5, Automatic: 4, BeforeCleanup: 5, BeforeRestore: 5);

    public int For(CatalogBackupKind kind) => kind switch
    {
        CatalogBackupKind.Manual => Manual,
        CatalogBackupKind.PreMigration => PreMigration,
        CatalogBackupKind.Automatic => Automatic,
        CatalogBackupKind.BeforeCleanup => BeforeCleanup,
        CatalogBackupKind.BeforeRestore => BeforeRestore,
        _ => PreRecovery
    };

    /// <summary>The kind in the user's words: Manual, Automatic, Before update, Before recovery.</summary>
    public static string Label(CatalogBackupKind kind) => kind switch
    {
        CatalogBackupKind.Manual => Strings.Backup_KindManual,
        CatalogBackupKind.Automatic => Strings.Backup_KindAutomatic,
        CatalogBackupKind.PreMigration => Strings.Backup_KindBeforeUpdate,
        CatalogBackupKind.BeforeCleanup => Strings.Backup_KindBeforeCleanup,
        CatalogBackupKind.BeforeRestore => Strings.Backup_KindBeforeRestore,
        _ => Strings.Backup_KindBeforeRecovery
    };
}

/// <param name="TimeUnknown">
/// The time in the file name lies in the future (the computer's clock was ahead when it was made, T90): the copy is
/// sorted as made at its file's last write time, or as the oldest when that is in the future too, so it neither stays
/// "newest" for ever nor stops the weekly copies.
/// </param>
public sealed record CatalogBackupFile(string Path, CatalogBackupKind Kind, DateTimeOffset CreatedAtUtc, long SizeBytes, bool TimeUnknown = false)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

public sealed record CatalogBackupValidation(bool IsValid, int SchemaVersion, string? Problem);

/// <summary>Stages of a backup, for fault-injection tests.</summary>
public enum CatalogBackupStage
{
    BeforeCopy,
    AfterCopy,
    BeforeFinalize
}

public sealed class CatalogBackupException : IOException
{
    public CatalogBackupException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Backups of the Pearl catalog (the SQLite database: roots, assets, metadata, albums, favorites, Live Photo links,
/// import history). A catalog backup is NOT a backup of the photos themselves.
/// Every backup is written to a temporary file, validated (opens, integrity check, core tables, schema version) and
/// only then renamed into place, so a file named like a backup is always a valid one. Only files this service names
/// are ever rotated away, and only inside <c>Database/Backups</c>.
/// </summary>
public sealed class CatalogBackupService
{
    public const string TempPrefix = ".pearl-backup-";
    private const string ManualPrefix = "library_";
    private const string PreMigrationPrefix = "pre_migration_";
    private const string PreRecoveryPrefix = "pre_recovery_";
    private const string AutomaticPrefix = "automatic_";
    private const string BeforeCleanupPrefix = "pre_cleanup_";
    private const string BeforeRestorePrefix = "pre_restore_";
    private static readonly string[] CoreTables = ["schema_migrations", "library_info", "assets"];

    private readonly IDatabaseConnectionFactory connectionFactory;
    private readonly CatalogBackupRetention retention;
    private readonly Func<CatalogBackupStage, Task>? faultHook;
    private readonly TimeSpan busyWait;

    /// <param name="busyWait">How long a copy waits for a catalog in use (<see cref="CatalogSnapshotCopy.DefaultWait"/>).</param>
    public CatalogBackupService(
        IDatabaseConnectionFactory? connectionFactory = null,
        CatalogBackupRetention? retention = null,
        Func<CatalogBackupStage, Task>? faultHook = null,
        TimeSpan? busyWait = null)
    {
        this.busyWait = busyWait ?? CatalogSnapshotCopy.DefaultWait;
        this.connectionFactory = connectionFactory ?? new SqliteConnectionFactory();
        this.retention = retention ?? CatalogBackupRetention.Default;
        this.faultHook = faultHook;
    }

    /// <param name="keep">
    /// Backups the rotation after this copy must not remove (T90: the backup about to be restored). The new copy itself
    /// is never removed by its own rotation either.
    /// </param>
    public async Task<CatalogBackupFile> CreateAsync(
        LibraryPaths paths,
        CatalogBackupKind kind,
        string? versionLabel = null,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? keep = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!File.Exists(paths.DatabaseFile))
        {
            throw new CatalogBackupException("There is no catalog database to back up.");
        }

        Directory.CreateDirectory(paths.DatabaseBackups);
        CleanStaleTemporaryFiles(paths, TimeSpan.FromHours(1));
        var now = DateTimeOffset.UtcNow;
        var finalPath = GetUniquePath(Path.Combine(paths.DatabaseBackups, BuildFileName(kind, now, versionLabel)));
        var tempPath = Path.Combine(paths.DatabaseBackups, $"{TempPrefix}{Guid.NewGuid():N}.tmp");
        try
        {
            await InvokeHookAsync(CatalogBackupStage.BeforeCopy).ConfigureAwait(false);
            await using (var source = connectionFactory.CreateConnection(paths))
            {
                await source.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = tempPath,
                    Pooling = false
                }.ToString());
                await destination.OpenAsync(cancellationToken).ConfigureAwait(false);
                await CatalogSnapshotCopy.CopyAsync(source, destination, busyWait, cancellationToken).ConfigureAwait(false);

                // One self-contained file: no -wal/-shm companions next to the backup.
                await using var journal = destination.CreateCommand("PRAGMA journal_mode = DELETE;");
                await journal.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await InvokeHookAsync(CatalogBackupStage.AfterCopy).ConfigureAwait(false);
            var validation = await ValidateAsync(tempPath, cancellationToken).ConfigureAwait(false);
            if (!validation.IsValid)
            {
                throw new CatalogBackupException($"The new catalog backup did not pass validation: {validation.Problem}");
            }

            await InvokeHookAsync(CatalogBackupStage.BeforeFinalize).ConfigureAwait(false);
            File.Move(tempPath, finalPath, overwrite: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryDeleteOwnedTemp(paths, tempPath);
            if (ex is CatalogBackupException)
            {
                throw;
            }

            throw new CatalogBackupException(
                StorageErrors.IsDiskFull(ex)
                    ? $"{StorageErrors.DiskFullMessage} The catalog backup was not created."
                    : $"The catalog backup could not be created: {StorageErrors.Describe(ex)}",
                ex);
        }
        catch
        {
            TryDeleteOwnedTemp(paths, tempPath);
            throw;
        }

        ApplyRetention(paths, [finalPath, .. keep ?? []]);
        return ToFile(finalPath) ?? throw new CatalogBackupException("The catalog backup disappeared after it was written.");
    }

    /// <summary>A backup is valid when SQLite opens it read-only, its integrity check passes and the core tables exist.</summary>
    public async Task<CatalogBackupValidation> ValidateAsync(string backupPath, CancellationToken cancellationToken = default)
    {
        try
        {
            var header = await new DatabaseHealthChecker().QuickCheckAsync(backupPath, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (header.Status is DatabaseHealthStatus.Missing or DatabaseHealthStatus.Empty or DatabaseHealthStatus.NotADatabase or DatabaseHealthStatus.Truncated or DatabaseHealthStatus.Corrupt)
            {
                return new CatalogBackupValidation(false, 0, header.Summary);
            }

            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = backupPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (var check = connection.CreateCommand("PRAGMA integrity_check(5);"))
            {
                var result = Convert.ToString(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return new CatalogBackupValidation(false, 0, PearlText.Format(Strings.Backup_ProblemIntegrity, result));
                }
            }

            foreach (var table in CoreTables)
            {
                await using var exists = connection.CreateCommand("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;");
                exists.AddParameter("$name", table);
                if (Convert.ToInt32(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
                {
                    return new CatalogBackupValidation(false, 0, PearlText.Format(Strings.Backup_ProblemMissingTable, table));
                }
            }

            await using var version = connection.CreateCommand("SELECT COALESCE(MAX(version), 0) FROM schema_migrations;");
            var schemaVersion = Convert.ToInt32(await version.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            return schemaVersion < 1
                ? new CatalogBackupValidation(false, schemaVersion, Strings.Backup_ProblemNoSchemaVersion)
                : schemaVersion > LibraryDatabaseService.LatestSchemaVersion
                    // T90: a copy made by a newer Pearl is never restored by this one.
                    ? new CatalogBackupValidation(false, schemaVersion, PearlText.Format(Strings.Backup_ProblemNewerVersion, schemaVersion))
                    : new CatalogBackupValidation(true, schemaVersion, null);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return new CatalogBackupValidation(false, 0, ex is SqliteException sqlite ? $"SQLite {sqlite.SqliteErrorCode}" : ex.GetType().Name);
        }
    }

    public IReadOnlyList<CatalogBackupFile> List(LibraryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!Directory.Exists(paths.DatabaseBackups))
        {
            return [];
        }

        return Directory.EnumerateFiles(paths.DatabaseBackups, "*.sqlite", SearchOption.TopDirectoryOnly)
            .Select(ToFile)
            .OfType<CatalogBackupFile>()
            .OrderByDescending(file => file.CreatedAtUtc)
            .ThenByDescending(file => file.FileName, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The newest backup that passes validation, or null. Invalid backups are skipped, never deleted.</summary>
    public async Task<(CatalogBackupFile Backup, CatalogBackupValidation Validation)?> FindLatestValidAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        foreach (var backup in List(paths))
        {
            var validation = await ValidateAsync(backup.Path, cancellationToken).ConfigureAwait(false);
            if (validation.IsValid)
            {
                return (backup, validation);
            }
        }

        return null;
    }

    /// <summary>
    /// Keeps the newest N backups of each kind (see <see cref="CatalogBackupRetention"/>). <paramref name="keep"/> are
    /// never removed (a backup just made, one about to be restored); they still count towards the N.
    /// </summary>
    public int ApplyRetention(LibraryPaths paths, IReadOnlyCollection<string>? keep = null)
    {
        var all = List(paths);
        var newest = all.FirstOrDefault();
        var kept = new HashSet<string>((keep ?? []).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        foreach (var group in all.GroupBy(file => file.Kind))
        {
            foreach (var stale in group.Skip(Math.Max(1, retention.For(group.Key))))
            {
                if (ReferenceEquals(stale, newest) || kept.Contains(Path.GetFullPath(stale.Path)) || !IsOwnedBackupPath(paths, stale.Path))
                {
                    continue;
                }

                try
                {
                    File.Delete(stale.Path);
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Rotation is best effort; a backup that cannot be removed is simply kept.
                }
            }
        }

        return removed;
    }

    /// <summary>Removes temporary files an interrupted backup left behind (only Pearl's own naming, only in Backups).</summary>
    public int CleanStaleTemporaryFiles(LibraryPaths paths, TimeSpan olderThan)
    {
        if (!Directory.Exists(paths.DatabaseBackups))
        {
            return 0;
        }

        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(paths.DatabaseBackups, TempPrefix + "*.tmp", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(file);
            if (DateTime.UtcNow - info.LastWriteTimeUtc >= olderThan && TryDeleteOwnedTemp(paths, file))
            {
                removed++;
            }
        }

        return removed;
    }

    public static CatalogBackupKind? KindOf(string fileName)
        => fileName.StartsWith(PreMigrationPrefix, StringComparison.Ordinal) ? CatalogBackupKind.PreMigration
            : fileName.StartsWith(PreRecoveryPrefix, StringComparison.Ordinal) ? CatalogBackupKind.PreRecovery
            : fileName.StartsWith(ManualPrefix, StringComparison.Ordinal) ? CatalogBackupKind.Manual
            : fileName.StartsWith(AutomaticPrefix, StringComparison.Ordinal) ? CatalogBackupKind.Automatic
            : fileName.StartsWith(BeforeCleanupPrefix, StringComparison.Ordinal) ? CatalogBackupKind.BeforeCleanup
            : fileName.StartsWith(BeforeRestorePrefix, StringComparison.Ordinal) ? CatalogBackupKind.BeforeRestore
            : null;

    private static string BuildFileName(CatalogBackupKind kind, DateTimeOffset now, string? versionLabel)
    {
        var stamp = now.UtcDateTime.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        return kind switch
        {
            CatalogBackupKind.PreMigration => $"{PreMigrationPrefix}{versionLabel ?? "unknown"}_{stamp}.sqlite",
            CatalogBackupKind.PreRecovery => $"{PreRecoveryPrefix}{stamp}.sqlite",
            CatalogBackupKind.Automatic => $"{AutomaticPrefix}{stamp}.sqlite",
            CatalogBackupKind.BeforeCleanup => $"{BeforeCleanupPrefix}{stamp}.sqlite",
            CatalogBackupKind.BeforeRestore => $"{BeforeRestorePrefix}{stamp}.sqlite",
            _ => $"{ManualPrefix}{stamp}.sqlite"
        };
    }

    private static CatalogBackupFile? ToFile(string path)
    {
        var name = Path.GetFileName(path);
        if (KindOf(name) is not { } kind || !File.Exists(path))
        {
            return null;
        }

        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return null;
        }

        var written = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        var named = ParseTimestamp(name) ?? written;
        // A little slack for clocks that were adjusted by a few seconds or minutes.
        var latestPossible = DateTimeOffset.UtcNow.AddHours(1);
        return named <= latestPossible
            ? new CatalogBackupFile(path, kind, named, info.Length)
            : new CatalogBackupFile(path, kind, written <= latestPossible ? written : DateTimeOffset.UnixEpoch, info.Length, TimeUnknown: true);
    }

    private static DateTimeOffset? ParseTimestamp(string fileName)
    {
        // ..._yyyyMMdd_HHmmss[_NN].sqlite
        var parts = Path.GetFileNameWithoutExtension(fileName).Split('_');
        for (var index = parts.Length - 2; index >= 0; index--)
        {
            if (parts[index].Length == 8 && parts[index + 1].Length == 6
                && DateTime.TryParseExact(parts[index] + parts[index + 1], "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                return new DateTimeOffset(parsed, TimeSpan.Zero);
            }
        }

        return null;
    }

    /// <summary>
    /// A free name that also sorts after every backup already taken in the same second (rotation keeps the newest by
    /// name, so a reused lower suffix would make a new backup look like the oldest one).
    /// </summary>
    private static string GetUniquePath(string path)
    {
        var directory = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var highest = File.Exists(path) ? 0 : -1;
        foreach (var existing in Directory.EnumerateFiles(directory, name + "_*.sqlite", SearchOption.TopDirectoryOnly))
        {
            var suffix = Path.GetFileNameWithoutExtension(existing)[(name.Length + 1)..];
            if (suffix.Length == 2 && int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                highest = Math.Max(highest, index);
            }
        }

        return highest < 0 ? path : Path.Combine(directory, $"{name}_{highest + 1:00}.sqlite");
    }

    private static bool IsOwnedBackupPath(LibraryPaths paths, string path)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetFullPath(paths.DatabaseBackups);
        return string.Equals(Path.GetDirectoryName(full), directory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
            && KindOf(Path.GetFileName(full)) is not null;
    }

    private static bool TryDeleteOwnedTemp(LibraryPaths paths, string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var name = Path.GetFileName(full);
            if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(paths.DatabaseBackups).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                || !name.StartsWith(TempPrefix, StringComparison.Ordinal) || !name.EndsWith(".tmp", StringComparison.Ordinal)
                || !File.Exists(full))
            {
                return false;
            }

            File.Delete(full);
            foreach (var companion in new[] { full + "-journal", full + "-wal", full + "-shm" })
            {
                if (File.Exists(companion))
                {
                    File.Delete(companion);
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private Task InvokeHookAsync(CatalogBackupStage stage) => faultHook?.Invoke(stage) ?? Task.CompletedTask;
}
