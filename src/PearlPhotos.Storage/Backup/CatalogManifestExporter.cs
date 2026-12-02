using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed record CatalogManifestRoot(
    string Id,
    string Kind,
    string Availability,
    int PresentItems,
    int MissingItems,
    DateTimeOffset? LastCheckedUtc,
    string PathFingerprint,
    string? Path);

public sealed record CatalogManifestBackup(string FileName, string Kind, DateTimeOffset CreatedAtUtc, long SizeBytes);

public sealed record CatalogManifest(
    int ManifestVersion,
    string AppVersion,
    int SchemaVersion,
    string LibraryId,
    DateTimeOffset LibraryCreatedAtUtc,
    DateTimeOffset ExportedAtUtc,
    IReadOnlyDictionary<string, int> Counts,
    IReadOnlyList<CatalogManifestRoot> Roots,
    string CatalogSha256,
    IReadOnlyList<CatalogManifestBackup> Backups,
    bool ContainsPaths);

/// <summary>
/// Writes a small JSON description of the catalog: versions, counts, library folders and their state, a checksum of a
/// consistent snapshot of the catalog, and the catalog backups. Privacy-safe by default: folder paths appear only as a
/// salted fingerprint (the same folder gives the same fingerprint within this library) unless the user explicitly
/// asks for paths; no file names, GPS, device identifiers or photo content are included.
/// </summary>
public sealed class CatalogManifestExporter
{
    public const int ManifestVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<CatalogManifest> BuildAsync(LibraryPaths paths, bool includePaths = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var queries = new CatalogHealthQueries(paths);
        var (libraryId, createdAt, schemaVersion) = await ReadLibraryInfoAsync(paths, cancellationToken).ConfigureAwait(false);

        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var table in new[] { "assets", "albums", "album_assets", "live_photos", "import_sessions", "library_folders" })
        {
            counts[table] = await queries.CountAsync(table, cancellationToken).ConfigureAwait(false);
        }

        counts["trash"] = (await queries.CountTrashIssuesAsync(cancellationToken).ConfigureAwait(false)).Items;
        var roots = (await queries.ListRootsAsync(cancellationToken).ConfigureAwait(false))
            .Select(root => new CatalogManifestRoot(
                root.Id,
                root.Kind.ToString(),
                root.StoredAvailability.ToString(),
                root.PresentAssets,
                root.MissingAssets,
                root.LastReconciledAtUtc,
                Fingerprint(libraryId, root.RootPath),
                includePaths ? root.RootPath : null))
            .ToList();
        var backups = new CatalogBackupService().List(paths)
            .Select(backup => new CatalogManifestBackup(backup.FileName, backup.Kind.ToString(), backup.CreatedAtUtc, backup.SizeBytes))
            .ToList();

        return new CatalogManifest(
            ManifestVersion,
            AppVersion(),
            schemaVersion,
            libraryId,
            createdAt,
            DateTimeOffset.UtcNow,
            counts,
            roots,
            await SnapshotChecksumAsync(paths, cancellationToken).ConfigureAwait(false),
            backups,
            includePaths);
    }

    public async Task<string> ExportAsync(LibraryPaths paths, string outputPath, bool includePaths = false, CancellationToken cancellationToken = default)
    {
        var manifest = await BuildAsync(paths, includePaths, cancellationToken).ConfigureAwait(false);
        var full = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(manifest, JsonOptions), cancellationToken).ConfigureAwait(false);
        File.Move(temp, full, overwrite: true);
        return full;
    }

    public static string Serialize(CatalogManifest manifest) => JsonSerializer.Serialize(manifest, JsonOptions);

    private static string Fingerprint(string libraryId, string rootPath)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(libraryId + "|" + LibraryPathKeys.RootKey(rootPath)));
        return Convert.ToHexString(bytes, 0, 8).ToLowerInvariant();
    }

    /// <summary>Checksum of a consistent copy (the live file may have un-checkpointed WAL pages).</summary>
    private static async Task<string> SnapshotChecksumAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.DatabaseBackups);
        // Same prefix as backup temp files, so a crash here leaves nothing the safe repair cannot recognise.
        var temp = Path.Combine(paths.DatabaseBackups, CatalogBackupService.TempPrefix + "manifest-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            await using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString()))
            {
                await source.OpenAsync(cancellationToken).ConfigureAwait(false);
                await target.OpenAsync(cancellationToken).ConfigureAwait(false);
                await CatalogSnapshotCopy.CopyAsync(source, target, CatalogSnapshotCopy.DefaultWait, cancellationToken).ConfigureAwait(false);
            }

            await using var stream = File.OpenRead(temp);
            return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
        }
        catch (SqliteException ex) when (StorageErrors.IsCatalogBusy(ex))
        {
            throw new CatalogBackupException($"The manifest could not be made: {StorageErrors.CatalogBusyMessage}", ex);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task<(string LibraryId, DateTimeOffset CreatedAt, int SchemaVersion)> ReadLibraryInfoAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT library_id, created_at_utc, (SELECT COALESCE(MAX(version), 0) FROM schema_migrations) FROM library_info LIMIT 1;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (reader.GetString(0), SqliteValue.ParseDate(reader.GetString(1)), reader.GetInt32(2))
            : ("unknown", DateTimeOffset.MinValue, 0);
    }

    private static string AppVersion()
        => (Assembly.GetEntryAssembly() ?? typeof(CatalogManifestExporter).Assembly)
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(CatalogManifestExporter).Assembly.GetName().Version?.ToString()
            ?? "unknown";
}
