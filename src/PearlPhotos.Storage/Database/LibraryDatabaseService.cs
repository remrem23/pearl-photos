using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public sealed class LibraryDatabaseService : ILibraryDatabaseService
{
    private static readonly string[] RequiredTables =
    [
        "schema_migrations",
        "library_info",
        "assets",
        "asset_hashes",
        "asset_metadata",
        "import_sessions",
        "import_session_items",
        "thumbnail_status",
        "trash_items",
        "jobs",
        "live_photos",
        "library_folders",
        "albums",
        "album_assets",
        "diagnostic_events",
        "asset_search"
    ];

    /// <summary>The schema version whose migration creates each required table that the first one does not.</summary>
    private static readonly Dictionary<string, int> TableSince = new(StringComparer.OrdinalIgnoreCase)
    {
        ["live_photos"] = 3,
        ["library_folders"] = 5,
        ["albums"] = 8,
        ["album_assets"] = 8,
        ["asset_search"] = 19
    };

    /// <summary>Tables every current catalog must have (used by the health checker and backup validation).</summary>
    public static IReadOnlyList<string> RequiredTableNames => RequiredTables;

    /// <summary>
    /// The tables a catalog at <paramref name="schemaVersion"/> must already have (T90). A catalog of an earlier version
    /// lacks the tables of later migrations until it is migrated; it is not damaged.
    /// </summary>
    public static IReadOnlyList<string> RequiredTablesAt(int schemaVersion)
        => RequiredTables.Where(table => !TableSince.TryGetValue(table, out var since) || since <= schemaVersion).ToList();

    /// <summary>The newest catalog schema this build of Pearl knows.</summary>
    public static int LatestSchemaVersion => CurrentMigrations.Max(migration => migration.Version);

    /// <summary>The words shown when a catalog was written by a newer Pearl (T90).</summary>
    public static string NewerCatalogMessage(int schemaVersion)
        => PearlText.Format(Strings.Storage_NewerCatalog, schemaVersion, LatestSchemaVersion);

    private readonly IDatabaseConnectionFactory connectionFactory;
    private readonly DatabaseMigrationRunner migrationRunner;
    private readonly ILibraryLockService lockService;
    private readonly ILibraryManifestService manifestService;
    private readonly Func<CatalogBackupStage, Task>? backupFaultHook;

    public LibraryDatabaseService()
        : this(new SqliteConnectionFactory(), new DatabaseMigrationRunner(CurrentMigrations))
    {
    }

    public LibraryDatabaseService(
        IDatabaseConnectionFactory connectionFactory,
        DatabaseMigrationRunner migrationRunner,
        ILibraryLockService? lockService = null,
        ILibraryManifestService? manifestService = null,
        Func<CatalogBackupStage, Task>? backupFaultHook = null)
    {
        this.connectionFactory = connectionFactory;
        this.migrationRunner = migrationRunner;
        this.lockService = lockService ?? new LibraryLockService();
        this.manifestService = manifestService ?? new LibraryManifestService();
        this.backupFaultHook = backupFaultHook;
    }

    /// <summary>All migrations of the current app, in order.</summary>
    public static IReadOnlyList<IDatabaseMigration> CurrentMigrations { get; } =
    [
        new Migration001InitialSchema(),
        new Migration002AllowDuplicateAssetHashes(),
        new Migration003LivePhotos(),
        new Migration004PerformanceIndexes(),
        new Migration005LibraryFolders(),
        new Migration006IPhoneSelectionAndScanState(),
        new Migration007IPhoneScanProvenance(),
        new Migration008AlbumsAndPhotoMetadata(),
        new Migration009LibraryRootsAndThumbnailState(),
        new Migration010LivePhotoEvidence(),
        new Migration011RetireThumbnailJobs(),
        new Migration012ImportFinalizationPlan(),
        new Migration013CatalogOrderIndexes(),
        new Migration014DuplicateHashes(),
        new Migration015HealthChecks(),
        new Migration016IPhoneSourceFolder(),
        new Migration017IPhoneMemory(),
        new Migration018IPhoneFolderAbsent(),
        new Migration019SearchIndex(),
        new Migration020PhotoBackups(),
        new Migration021ImportSubfolder(),
        new Migration022DvdMovies(),
        new Migration023SimilarPhotos(),
        new Migration024RemovedByPerson(),
        new Migration025PlacesVersion(),
        new Migration026People(),
        new Migration027ManualFaces()
    ];

    public async Task InitializeAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        Directory.CreateDirectory(paths.Database);
        var databaseExistedBeforeMigration = File.Exists(paths.DatabaseFile) && new FileInfo(paths.DatabaseFile).Length > 0;
        if (!databaseExistedBeforeMigration && HasEvidenceOfExistingCatalog(paths))
        {
            throw new CatalogMissingException(
                Strings.Storage_CatalogMissing);
        }
        var lockOptions = LibraryLockOptions.Default(LibraryLockMode.MigrationExclusive) with
        {
            Owner = "Pearl Photos schema migration",
            Timeout = TimeSpan.FromSeconds(8),
            AllowWait = true
        };

        LibraryLockHandle? lockHandle = null;
        try
        {
            lockHandle = await lockService.AcquireAsync(
                    paths,
                    LibraryLockMode.MigrationExclusive,
                    lockOptions,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (LibraryLockException ex)
        {
            await WriteDiagnosticIfPossibleAsync(
                    paths,
                    DiagnosticSeverity.Warning,
                    DiagnosticEventCodes.LibraryLockFailed,
                    ex.Message,
                    cancellationToken)
                .ConfigureAwait(false);
            throw;
        }

        await using (lockHandle.ConfigureAwait(false))
        {
            // Looked at again now the lock is held: what was there before waiting may be another start's new catalog.
            databaseExistedBeforeMigration = File.Exists(paths.DatabaseFile) && new FileInfo(paths.DatabaseFile).Length > 0;
            await using var connection = connectionFactory.CreateConnection(paths);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await connection.EnableForeignKeysAsync(cancellationToken, SqliteCommandExtensions.OpeningBusyWait).ConfigureAwait(false);

            // T90: a catalog from a newer Pearl (a rolled-back beta, a restored copy) is refused, never opened or written:
            // this build does not know its newer tables and columns.
            if (await migrationRunner.GetCurrentVersionAsync(connection, cancellationToken).ConfigureAwait(false) is var current
                && current > migrationRunner.LatestVersion)
            {
                throw new CatalogFromNewerVersionException(NewerCatalogMessage(current), current);
            }

            var pending = await migrationRunner.GetPendingMigrationsAsync(connection, cancellationToken).ConfigureAwait(false);
            if (pending.Count == 0)
            {
                await UpdateManifestSchemaVersionAsync(paths, cancellationToken).ConfigureAwait(false);
                await RecordLibraryInfoAsync(paths, connection, cancellationToken).ConfigureAwait(false);
                return;
            }

            var fromVersion = await migrationRunner.GetCurrentVersionAsync(connection, cancellationToken).ConfigureAwait(false);
            var toVersion = pending.Max(migration => migration.Version);
            string? backupPath = null;

            await WriteDiagnosticIfPossibleAsync(
                    paths,
                    DiagnosticSeverity.Info,
                    DiagnosticEventCodes.MigrationStarted,
                    $"Database migration started from v{fromVersion} to v{toVersion}.",
                    cancellationToken)
                .ConfigureAwait(false);

            // A catalog cut off before its first migration has nothing to keep (and no backup of it could pass validation).
            if (databaseExistedBeforeMigration && await HasContentToKeepAsync(connection, fromVersion, cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    backupPath = await CreatePreMigrationBackupAsync(paths, fromVersion, toVersion, cancellationToken)
                        .ConfigureAwait(false);
                    await WriteDiagnosticIfPossibleAsync(
                            paths,
                            DiagnosticSeverity.Info,
                            DiagnosticEventCodes.MigrationBackupCreated,
                            $"Pre-migration database backup created: {Path.GetFileName(backupPath)}",
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await WriteDiagnosticIfPossibleAsync(
                            paths,
                            DiagnosticSeverity.Error,
                            DiagnosticEventCodes.MigrationBackupFailed,
                            $"Pre-migration database backup failed: {ex.Message}",
                            cancellationToken)
                        .ConfigureAwait(false);
                    throw new InvalidOperationException(
                        $"Database migration stopped because the pre-migration backup failed: {ex.Message}",
                        ex);
                }
            }

            try
            {
                await migrationRunner.ApplyMigrationsAsync(connection, cancellationToken).ConfigureAwait(false);
                var reached = await migrationRunner.GetCurrentVersionAsync(connection, cancellationToken).ConfigureAwait(false);
                if (reached != migrationRunner.LatestVersion)
                {
                    throw new InvalidOperationException($"Schema is at v{reached} after migrating; expected v{migrationRunner.LatestVersion}.");
                }

                await UpdateManifestSchemaVersionAsync(paths, cancellationToken).ConfigureAwait(false);
                await RecordLibraryInfoAsync(paths, connection, cancellationToken).ConfigureAwait(false);
                await WriteDiagnosticIfPossibleAsync(
                        paths,
                        DiagnosticSeverity.Info,
                        DiagnosticEventCodes.MigrationCompleted,
                        $"Database migration completed at schema v{migrationRunner.LatestVersion}.",
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var message = backupPath is null
                    ? $"Database migration failed: {ex.Message}"
                    : $"Database migration failed: {ex.Message}. Pre-migration backup: {backupPath}";
                await WriteDiagnosticIfPossibleAsync(
                        paths,
                        DiagnosticSeverity.Error,
                        DiagnosticEventCodes.MigrationFailed,
                        message,
                        cancellationToken)
                    .ConfigureAwait(false);
                await WriteDiagnosticIfPossibleAsync(
                        paths,
                        DiagnosticSeverity.Info,
                        DiagnosticEventCodes.MigrationRollbackSucceeded,
                        "Current migration transaction was rolled back by the migration runner.",
                        cancellationToken)
                    .ConfigureAwait(false);
                throw new InvalidOperationException(message, ex);
            }
        }
    }

    public Task<bool> ExistsAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(paths.DatabaseFile));
    }

    public async Task<int> GetSchemaVersionAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (!File.Exists(paths.DatabaseFile))
        {
            return 0;
        }

        await using var connection = connectionFactory.CreateConnection(paths);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.EnableForeignKeysAsync(cancellationToken, SqliteCommandExtensions.OpeningBusyWait).ConfigureAwait(false);

        if (!await TableExistsAsync(connection, "schema_migrations", cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        await using var command = connection.CreateCommand("SELECT COALESCE(MAX(version), 0) FROM schema_migrations;");
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result);
    }

    public async Task<LibraryValidationResult> ValidateAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var errors = new List<string>();
        var warnings = new List<string>();

        if (!File.Exists(paths.DatabaseFile))
        {
            errors.Add($"Database file is missing: {paths.DatabaseFile}");
            return LibraryValidationResult.From(errors, warnings);
        }

        await using var connection = connectionFactory.CreateConnection(paths);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.EnableForeignKeysAsync(cancellationToken, SqliteCommandExtensions.OpeningBusyWait).ConfigureAwait(false);

        var version = await GetSchemaVersionAsync(paths, cancellationToken).ConfigureAwait(false);
        foreach (var table in RequiredTablesAt(version))
        {
            if (!await TableExistsAsync(connection, table, cancellationToken).ConfigureAwait(false))
            {
                errors.Add($"Required database table is missing: {table}");
            }
        }

        if (version < 1)
        {
            errors.Add("Database schema version is missing or invalid.");
        }

        return LibraryValidationResult.From(errors, warnings);
    }

    private static async Task<bool> HasContentToKeepAsync(SqliteConnection connection, int fromVersion, CancellationToken cancellationToken)
    {
        if (fromVersion > 0)
        {
            return true;
        }

        await using var command = connection.CreateCommand(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name <> 'schema_migrations';");
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) > 0;
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string tableName, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;");
        command.AddParameter("$name", tableName);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result) > 0;
    }

    private async Task UpdateManifestSchemaVersionAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        var manifest = await manifestService.ReadManifestAsync(paths, cancellationToken).ConfigureAwait(false);
        if (manifest is null)
        {
            return;
        }

        // Never lowered: a manifest from a newer Pearl keeps its version (T90).
        if (manifest.SchemaVersion >= migrationRunner.LatestVersion)
        {
            return;
        }

        await manifestService.WriteManifestAsync(
                paths,
                manifest with { SchemaVersion = migrationRunner.LatestVersion },
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Records the library's id and creation time from its manifest in <c>library_info</c> once (T90), so a manifest cut
    /// off by a crash can be made again with the same id (<see cref="LibraryManifestService"/>). Earlier builds never
    /// wrote this table.
    /// </summary>
    private async Task RecordLibraryInfoAsync(LibraryPaths paths, SqliteConnection connection, CancellationToken cancellationToken)
    {
        if (await manifestService.ReadManifestAsync(paths, cancellationToken).ConfigureAwait(false) is not { } manifest
            || manifest.LibraryId == default
            || !await TableExistsAsync(connection, "library_info", cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await using var command = connection.CreateCommand(
            """
            INSERT INTO library_info (id, library_id, schema_version, app_version, created_at_utc, last_opened_at_utc)
            SELECT 'library', $library_id, (SELECT COALESCE(MAX(version), 0) FROM schema_migrations), NULL, $created_at_utc, NULL
            WHERE NOT EXISTS (SELECT 1 FROM library_info);
            """);
        command.AddParameter("$library_id", manifest.LibraryId.Value);
        command.AddParameter("$created_at_utc", SqliteValue.ToUtcString(manifest.CreatedAtUtc));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> CreatePreMigrationBackupAsync(
        LibraryPaths paths,
        int fromVersion,
        int toVersion,
        CancellationToken cancellationToken)
    {
        // Written to a temporary file, validated and only then named; see CatalogBackupService.
        var backup = await new CatalogBackupService(connectionFactory, faultHook: backupFaultHook)
            .CreateAsync(paths, CatalogBackupKind.PreMigration, $"v{fromVersion}_to_v{toVersion}", cancellationToken)
            .ConfigureAwait(false);
        return backup.Path;
    }

    /// <summary>
    /// A catalog that existed before must never be replaced by a new empty one. If the database file is gone but the
    /// library shows it had one (backups, managed originals, thumbnails, sidecars), opening stops and asks for recovery.
    /// </summary>
    public static bool HasEvidenceOfExistingCatalog(LibraryPaths paths)
    {
        static bool HasFiles(string directory, string pattern = "*")
        {
            try
            {
                return Directory.Exists(directory)
                    && Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories).Any();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        return HasFiles(paths.DatabaseBackups, "*.sqlite")
            || HasFiles(paths.Originals)
            || HasFiles(paths.ThumbnailCache)
            || HasFiles(paths.Sidecars);
    }

    private static async Task WriteDiagnosticIfPossibleAsync(
        LibraryPaths paths,
        DiagnosticSeverity severity,
        string eventCode,
        string message,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(paths.DatabaseFile))
        {
            return;
        }

        // T154: an event of the opening waits a moment, not a minute per try: when the catalog is held by another program
        // the opening itself says so, and the event could not be written anyway.
        var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths, TimeSpan.FromSeconds(1)).AddAsync);
        var diagnosticEvent = new DiagnosticEvent(
            Id: AssetId.New().Value,
            Severity: severity,
            Module: DiagnosticModules.Storage,
            EventCode: eventCode,
            Message: message,
            CreatedAtUtc: DateTimeOffset.UtcNow);
        await writer.WriteAsync(diagnosticEvent, cancellationToken).ConfigureAwait(false);
    }
}
