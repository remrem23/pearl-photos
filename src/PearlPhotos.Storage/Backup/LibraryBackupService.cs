using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;

namespace PearlPhotos.Storage;

public sealed class LibraryBackupService : ILibraryBackupService
{
    private const int BackupRecommendationDays = 7;

    private readonly IDatabaseConnectionFactory connectionFactory;
    private readonly ILibraryManifestService manifestService;
    private readonly ILibraryDatabaseService databaseService;

    public LibraryBackupService(
        IDatabaseConnectionFactory? connectionFactory = null,
        ILibraryManifestService? manifestService = null,
        ILibraryDatabaseService? databaseService = null)
    {
        this.connectionFactory = connectionFactory ?? new SqliteConnectionFactory();
        this.manifestService = manifestService ?? new LibraryManifestService();
        this.databaseService = databaseService ?? new LibraryDatabaseService(
            this.connectionFactory,
            new DatabaseMigrationRunner(LibraryDatabaseService.CurrentMigrations));
    }

    public Task<DatabaseBackupInfo> BackupDatabaseAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
        => BackupDatabaseAsync(paths, CatalogBackupKind.Manual, cancellationToken);

    public async Task<DatabaseBackupInfo> BackupDatabaseAsync(
        LibraryPaths paths,
        CatalogBackupKind kind,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var diagnosticWriter = CreateDiagnosticWriter(paths);

        try
        {
            if (!File.Exists(paths.DatabaseFile))
            {
                throw new FileNotFoundException("Library database does not exist.", paths.DatabaseFile);
            }

            // Temporary file -> validation -> atomic rename, with bounded rotation (CatalogBackupService).
            var backup = await new CatalogBackupService(connectionFactory)
                .CreateAsync(paths, kind, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var now = backup.CreatedAtUtc;
            var backupPath = backup.Path;

            var refreshedManifest = await RefreshManifestAsync(paths, cancellationToken).ConfigureAwait(false);
            var manifestWithBackup = refreshedManifest with { LastBackupAtUtc = now };
            await manifestService.WriteManifestAsync(paths, manifestWithBackup, cancellationToken).ConfigureAwait(false);

            var info = new DatabaseBackupInfo(
                BackupFilePath: backupPath,
                CreatedAtUtc: now,
                SizeBytes: new FileInfo(backupPath).Length,
                SourceDatabasePath: paths.DatabaseFile,
                SchemaVersion: await databaseService.GetSchemaVersionAsync(paths, cancellationToken).ConfigureAwait(false),
                AppVersion: GetAppVersion(),
                Kind: CatalogBackupRetention.Label(kind));

            await diagnosticWriter.InfoAsync(
                DiagnosticModules.Library,
                DiagnosticEventCodes.DatabaseBackupCreated,
                kind == CatalogBackupKind.Automatic
                    ? "Automatic catalog backup created and validated (the catalog only; original photos are not copied)."
                    : "Catalog backup created and validated (the catalog only; original photos are not copied).",
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return info;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.Library,
                DiagnosticEventCodes.DatabaseBackupFailed,
                $"Database backup failed: {ex.Message}",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<DatabaseBackupInfo>> ListDatabaseBackupsAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(paths.DatabaseBackups))
        {
            return [];
        }

        var schemaVersion = File.Exists(paths.DatabaseFile)
            ? await databaseService.GetSchemaVersionAsync(paths, cancellationToken).ConfigureAwait(false)
            : 0;
        // Every kind Pearl makes: manual, automatic (weekly, when Pearl closes), before an update and before a recovery.
        return new CatalogBackupService(connectionFactory).List(paths)
            .Select(file => new DatabaseBackupInfo(
                BackupFilePath: file.Path,
                CreatedAtUtc: file.CreatedAtUtc,
                SizeBytes: file.SizeBytes,
                SourceDatabasePath: paths.DatabaseFile,
                SchemaVersion: schemaVersion,
                AppVersion: GetAppVersion(),
                Kind: CatalogBackupRetention.Label(file.Kind)))
            .ToList();
    }

    public async Task<BackupStatusView> GetBackupStatusAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var backups = await ListDatabaseBackupsAsync(paths, cancellationToken).ConfigureAwait(false);
        var latest = backups.FirstOrDefault();
        var manifest = await manifestService.ReadManifestAsync(paths, cancellationToken).ConfigureAwait(false);
        var lastBackupAt = manifest?.LastBackupAtUtc ?? latest?.CreatedAtUtc;
        int? daysSinceBackup = lastBackupAt is null
            ? null
            : Math.Max(0, (int)Math.Floor((DateTimeOffset.UtcNow - lastBackupAt.Value).TotalDays));
        var recommended = lastBackupAt is null || daysSinceBackup >= BackupRecommendationDays;
        var message = lastBackupAt is null
            ? "No database backup has been created yet. Create a local backup before relying on this library."
            : recommended
                ? "Last database backup is older than 7 days. Create a fresh local backup."
                : "Recent local database backup exists.";

        if (recommended && File.Exists(paths.DatabaseFile))
        {
            await CreateDiagnosticWriter(paths).WarningAsync(
                DiagnosticModules.Library,
                DiagnosticEventCodes.BackupRecommended,
                message,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return new BackupStatusView(
            LastBackupAtUtc: lastBackupAt,
            LastBackupFilePath: latest?.BackupFilePath,
            DaysSinceLastBackup: daysSinceBackup,
            BackupRecommended: recommended,
            RecommendationMessage: message,
            BackupCount: backups.Count);
    }

    public async Task<LibraryManifest> RefreshManifestAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var diagnosticWriter = CreateDiagnosticWriter(paths);

        try
        {
            var existing = await manifestService.ReadManifestAsync(paths, cancellationToken).ConfigureAwait(false)
                ?? await manifestService.CreateManifestAsync(paths, cancellationToken).ConfigureAwait(false);
            var refreshed = existing with
            {
                SchemaVersion = await databaseService.GetSchemaVersionAsync(paths, cancellationToken).ConfigureAwait(false),
                AssetCount = File.Exists(paths.DatabaseFile)
                    ? await new AssetRepository(paths, connectionFactory).CountAsync(cancellationToken).ConfigureAwait(false)
                    : existing.AssetCount,
                OriginalsPath = LibraryPaths.OriginalsRelativePath,
                DatabasePath = LibraryPaths.DatabaseRelativePath,
                CachePath = LibraryPaths.CacheRelativePath
            };

            await manifestService.WriteManifestAsync(paths, refreshed, cancellationToken).ConfigureAwait(false);
            return refreshed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.Library,
                DiagnosticEventCodes.ManifestRefreshFailed,
                $"Manifest refresh failed: {ex.Message}",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<string> ExportManifestAsync(
        LibraryPaths paths,
        string? outputPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var diagnosticWriter = CreateDiagnosticWriter(paths);

        try
        {
            // library.json stays the layout manifest; the export is the privacy-safe catalog manifest (no folder paths).
            await RefreshManifestAsync(paths, cancellationToken).ConfigureAwait(false);
            var manifest = await new CatalogManifestExporter().BuildAsync(paths, includePaths: false, cancellationToken).ConfigureAwait(false);
            var exportPath = string.IsNullOrWhiteSpace(outputPath)
                ? Path.Combine(paths.Logs, $"library_manifest_export_{DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.json")
                : Path.GetFullPath(outputPath);
            exportPath = GetUniqueFilePath(exportPath);
            var parent = Path.GetDirectoryName(exportPath);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            await File.WriteAllTextAsync(
                exportPath,
                CatalogManifestExporter.Serialize(manifest) + Environment.NewLine,
                cancellationToken).ConfigureAwait(false);

            await diagnosticWriter.InfoAsync(
                DiagnosticModules.Library,
                DiagnosticEventCodes.ManifestExported,
                "Catalog manifest exported locally (counts, versions and checksums; no folder paths).",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            return exportPath;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.Library,
                DiagnosticEventCodes.ManifestRefreshFailed,
                $"Manifest export failed: {ex.Message}",
                cancellationToken: cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private static string GetUniqueFilePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var index = 1; ; index++)
        {
            var candidate = Path.Combine(directory, $"{name}_{index:00}{extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static string GetAppVersion()
        => Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
            ?? typeof(LibraryBackupService).Assembly.GetName().Version?.ToString()
            ?? "0.1.0-dev";

    private static IDiagnosticEventWriter CreateDiagnosticWriter(LibraryPaths paths)
        => File.Exists(paths.DatabaseFile)
            ? new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync)
            : NullDiagnosticEventWriter.Instance;
}
