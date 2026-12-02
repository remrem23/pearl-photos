using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public sealed class LibraryManifestService : ILibraryManifestService
{
    public const string AppName = "Pearl Photos";
    public const int ManifestSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public async Task<LibraryManifest> CreateManifestAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (File.Exists(paths.ManifestFile))
        {
            var existing = await ReadManifestAsync(paths, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                return existing;
            }

            // T90: a manifest cut off by a crash or power cut is made again from the catalog's own record of the library;
            // the unreadable file is kept beside it, renamed.
            return await RebuildFromCatalogAsync(paths, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Existing manifest could not be read: {paths.ManifestFile}");
        }

        var now = DateTimeOffset.UtcNow;
        var manifest = new LibraryManifest(
            LibraryId: LibraryId.New(),
            AppName: AppName,
            CreatedAtUtc: now,
            SchemaVersion: ManifestSchemaVersion,
            AssetCount: 0,
            OriginalsPath: LibraryPaths.OriginalsRelativePath,
            DatabasePath: LibraryPaths.DatabaseRelativePath,
            CachePath: LibraryPaths.CacheRelativePath,
            LastOpenedAtUtc: now,
            LastBackupAtUtc: null);

        await WriteManifestAsync(paths, manifest, cancellationToken).ConfigureAwait(false);
        return manifest;
    }

    public async Task<LibraryManifest?> ReadManifestAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (!File.Exists(paths.ManifestFile))
        {
            return null;
        }

        try
        {
            await using var stream = AtomicFile.OpenRead(paths.ManifestFile);
            return await JsonSerializer.DeserializeAsync<LibraryManifest>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            // Empty or cut off: unreadable, like a missing manifest (CreateManifestAsync rebuilds it from the catalog).
            return null;
        }
    }

    /// <summary>Written whole or not at all (T90): a power cut during the write leaves the previous manifest.</summary>
    public async Task WriteManifestAsync(LibraryPaths paths, LibraryManifest manifest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(manifest);

        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        await AtomicFile.WriteAllTextAsync(paths.ManifestFile, json + Environment.NewLine, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A new manifest from <c>library_info</c> in the catalog (library id, creation time) and its schema version; null when
    /// the catalog cannot tell. The unreadable manifest is moved aside, never deleted.
    /// </summary>
    private async Task<LibraryManifest?> RebuildFromCatalogAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        if (!File.Exists(paths.DatabaseFile))
        {
            return null;
        }

        LibraryManifest manifest;
        try
        {
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = paths.DatabaseFile,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            // Libraries last opened by a build before T90 have no library_info row: they get a new id (nothing else in
            // the library depends on it), and the old file stays beside the new one.
            command.CommandText =
                """
                SELECT (SELECT library_id FROM library_info LIMIT 1), (SELECT created_at_utc FROM library_info LIMIT 1),
                       (SELECT COALESCE(MAX(version), 0) FROM schema_migrations), (SELECT COUNT(*) FROM assets);
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var now = DateTimeOffset.UtcNow;
            manifest = new LibraryManifest(
                LibraryId: reader.IsDBNull(0) ? LibraryId.New() : LibraryId.Parse(reader.GetString(0)),
                AppName: AppName,
                CreatedAtUtc: !reader.IsDBNull(1) && DateTimeOffset.TryParse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var created) ? created : now,
                SchemaVersion: Math.Max(ManifestSchemaVersion, reader.GetInt32(2)),
                AssetCount: reader.GetInt32(3),
                OriginalsPath: LibraryPaths.OriginalsRelativePath,
                DatabasePath: LibraryPaths.DatabaseRelativePath,
                CachePath: LibraryPaths.CacheRelativePath,
                LastOpenedAtUtc: now,
                LastBackupAtUtc: null);
        }
        catch (Exception ex) when (ex is SqliteException or FormatException or ArgumentException or InvalidCastException)
        {
            return null;
        }

        var aside = $"{paths.ManifestFile}.unreadable-{DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}";
        File.Move(paths.ManifestFile, aside, overwrite: true);
        await WriteManifestAsync(paths, manifest, cancellationToken).ConfigureAwait(false);
        return manifest;
    }

    public LibraryValidationResult ValidateManifest(LibraryPaths paths, LibraryManifest? manifest)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var errors = new List<string>();
        var warnings = new List<string>();

        if (manifest is null)
        {
            errors.Add(PearlText.Format(Strings.Health_DbManifestMissingOrUnreadable, LibraryPaths.ManifestFileName));
            return LibraryValidationResult.From(errors, warnings);
        }

        if (manifest.LibraryId == default)
        {
            errors.Add("Manifest library_id is missing.");
        }

        if (!string.Equals(manifest.AppName, AppName, StringComparison.Ordinal))
        {
            warnings.Add($"Manifest app_name is '{manifest.AppName}', expected '{AppName}'.");
        }

        if (manifest.SchemaVersion < 1)
        {
            errors.Add("Manifest schema_version must be 1 or greater.");
        }

        if (manifest.AssetCount < 0)
        {
            errors.Add("Manifest asset_count cannot be negative.");
        }

        AddPathErrorIfMismatch(errors, "originals_path", manifest.OriginalsPath, LibraryPaths.OriginalsRelativePath);
        AddPathErrorIfMismatch(errors, "database_path", manifest.DatabasePath, LibraryPaths.DatabaseRelativePath);
        AddPathErrorIfMismatch(errors, "cache_path", manifest.CachePath, LibraryPaths.CacheRelativePath);

        return LibraryValidationResult.From(errors, warnings);
    }

    private static void AddPathErrorIfMismatch(List<string> errors, string fieldName, string actual, string expected)
    {
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Manifest {fieldName} is '{actual}', expected '{expected}'.");
        }
    }
}
