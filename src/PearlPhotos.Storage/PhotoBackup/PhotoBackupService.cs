using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

/// <summary>
/// Full backups of the photos and videos (T114, the owner's decisions D36 and D37): the places copies go and what each
/// holds. Every library folder and Pearl Originals are copied with the same shape as the original
/// (<c>&lt;place&gt;\&lt;folder name&gt;\…</c>), so a copy opens in Explorer without Pearl, with a fresh copy of the
/// catalog beside them. A file deleted in the original stays in the copy (listed; removed only when the person says so);
/// a changed file's older copy is moved to <c>&lt;place&gt;\Прежние версии\&lt;date&gt;\…</c> (same path).
/// Pearl never changes or deletes anything in the photo folders; in a place it deletes only what the person removes
/// (<see cref="RemoveDeletedCopiesAsync"/>) and its own temporary files. Copying itself: <see cref="PhotoBackupPass"/>.
/// </summary>
public sealed class PhotoBackupService : SqliteRepositoryBase
{
    /// <summary>The file that marks a folder as this library's copy (and tells a person what the folder is).</summary>
    public const string MarkerFileName = "Pearl Photos backup.json";

    /// <summary>The fresh copy of the catalog, beside the folders.</summary>
    public const string CatalogFolderName = "Pearl Catalog";

    /// <summary>Pearl Originals' folder name in a place.</summary>
    public const string OriginalsFolderName = "Pearl Originals";

    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;

    /// <param name="writeGate">Wraps catalog writes (the library write lock). Null runs them directly.</param>
    public PhotoBackupService(LibraryPaths paths, Func<Func<Task>, CancellationToken, Task>? writeGate = null, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
        this.writeGate = writeGate ?? ((write, _) => write());
    }

    internal Func<Func<Task>, CancellationToken, Task> WriteGate => writeGate;

    internal LibraryPaths LibraryPaths => Paths;

    internal Task<SqliteConnection> OpenConnectionForBackupAsync(CancellationToken cancellationToken) => OpenConnectionAsync(cancellationToken);

    public async Task<IReadOnlyList<PhotoBackupDestination>> ListDestinationsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT id, root_path, volume_label, is_enabled, previous_versions_name, created_at_utc, last_full_match_at_utc, last_error, last_error_at_utc
            FROM backup_destinations ORDER BY created_at_utc;
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var list = new List<PhotoBackupDestination>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new PhotoBackupDestination(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt32(3) == 1,
                reader.GetString(4),
                SqliteValue.ParseDate(reader.GetString(5)),
                reader.IsDBNull(6) ? null : SqliteValue.ParseDate(reader.GetString(6)),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : SqliteValue.ParseDate(reader.GetString(8))));
        }

        return list;
    }

    public async Task<PhotoBackupDestination?> GetDestinationAsync(string id, CancellationToken cancellationToken = default)
        => (await ListDestinationsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(destination => destination.Id == id);

    /// <summary>
    /// What a chosen folder is for copies. Allowed: a new or empty folder, or this library's copy. Refused: a folder with
    /// other files, another library's copy, inside the library or a photo folder (or holding one: its copies would be
    /// read as photos). On the photos' own drive: allowed with a warning.
    /// </summary>
    public async Task<PhotoBackupPlaceCheck> CheckPlaceAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Invalid, path ?? "", Strings.Backup_PlaceChoose, false);
        }

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Invalid, path, PearlText.Format(Strings.Folders_LocationNotAPath, path), false);
        }

        if (File.Exists(full) || Path.GetPathRoot(full) is { } root && string.Equals(Path.TrimEndingDirectorySeparator(root), full, StringComparison.OrdinalIgnoreCase))
        {
            // A file, or a whole drive's root (the copies get a folder of their own).
            return new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Invalid, full, Strings.Backup_PlaceNeedsFolder, false);
        }

        var sources = await SourceRootsAsync(cancellationToken).ConfigureAwait(false);
        if (sources.Any(source => IsSameOrInside(full, source) || IsSameOrInside(source, full)))
        {
            return new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.InsideLibraryOrPhotos, full, Strings.Backup_PlaceInsideLibrary, false);
        }

        var sharesDrive = Path.GetPathRoot(full) is { Length: > 0 } drive && !drive.StartsWith(@"\\", StringComparison.Ordinal)
            && sources.Any(source => string.Equals(Path.GetPathRoot(source), drive, StringComparison.OrdinalIgnoreCase));
        if ((await ListDestinationsAsync(cancellationToken).ConfigureAwait(false)).Any(destination => string.Equals(Path.TrimEndingDirectorySeparator(destination.RootPath), full, StringComparison.OrdinalIgnoreCase)))
        {
            return new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.AlreadyAdded, full, Strings.Backup_PlaceAlreadyAdded, sharesDrive);
        }

        if (!Directory.Exists(full))
        {
            return new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Empty, full, null, sharesDrive);
        }

        var marker = Path.Combine(full, MarkerFileName);
        if (File.Exists(marker))
        {
            return ReadMarker(marker)?.LibraryId == await LibraryIdAsync(cancellationToken).ConfigureAwait(false)
                ? new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.ThisLibrarysCopy, full, null, sharesDrive)
                : new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.OtherLibrarysCopy, full, Strings.Backup_PlaceOtherLibrary, sharesDrive);
        }

        try
        {
            return Directory.EnumerateFileSystemEntries(full).Any()
                ? new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.NotEmpty, full, Strings.Backup_PlaceNotEmpty, sharesDrive)
                : new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Empty, full, null, sharesDrive);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Invalid, full, PearlText.Format(Strings.Folders_LocationUnreadable, ex.Message), sharesDrive);
        }
    }

    /// <summary>
    /// Adds a place (checked first; throws <see cref="InvalidOperationException"/> with the reason when refused). The folder
    /// is made with its marker file; copying starts with the next pass. A place that already holds this library's copy
    /// goes on from what is there (files that match are not copied again).
    /// </summary>
    public async Task<PhotoBackupDestination> AddDestinationAsync(string path, CancellationToken cancellationToken = default)
    {
        var check = await CheckPlaceAsync(path, cancellationToken).ConfigureAwait(false);
        if (check.IsRefused)
        {
            throw new InvalidOperationException(check.Problem);
        }

        var libraryId = await LibraryIdAsync(cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(check.Path);
        var existing = check.Kind == PhotoBackupPlaceKind.ThisLibrarysCopy ? ReadMarker(Path.Combine(check.Path, MarkerFileName)) : null;
        var now = DateTimeOffset.UtcNow;
        var destination = new PhotoBackupDestination(
            Id: existing?.DestinationId ?? Guid.NewGuid().ToString("N"),
            RootPath: check.Path,
            VolumeLabel: VolumeLabelOf(check.Path),
            IsEnabled: true,
            PreviousVersionsName: existing?.PreviousVersionsName ?? Strings.Backup_PreviousVersionsFolder,
            CreatedAtUtc: now,
            LastFullMatchAtUtc: null,
            LastError: null,
            LastErrorAtUtc: null);
        WriteMarker(check.Path, new Marker("Pearl Photos", libraryId, destination.Id, destination.PreviousVersionsName, now,
            "A copy of a Pearl Photos library's photos and videos, kept by Pearl. The folders open without Pearl."));

        await writeGate(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand(
                """
                INSERT INTO backup_destinations (id, root_path, volume_label, is_enabled, previous_versions_name, created_at_utc)
                VALUES ($id, $root, $label, 1, $previous, $now);
                """);
            command.AddParameter("$id", destination.Id);
            command.AddParameter("$root", destination.RootPath);
            command.AddParameter("$label", destination.VolumeLabel);
            command.AddParameter("$previous", destination.PreviousVersionsName);
            command.AddParameter("$now", SqliteValue.ToUtcString(now));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        PearlLog.Info("backup", $"Backup place added: {destination.RootPath} ({check.Kind}{(check.SharesDriveWithPhotos ? ", on the photos' drive" : "")}).");
        return destination;
    }

    /// <summary>Turns copying to a place on or off (its copies stay).</summary>
    public Task SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken = default)
        => ExecuteAsync("UPDATE backup_destinations SET is_enabled = $value WHERE id = $id;", cancellationToken, ("$id", id), ("$value", enabled ? 1 : 0));

    /// <summary>Forgets a place: Pearl stops copying there; every copy and the folder stay as they are.</summary>
    public async Task RemoveDestinationAsync(string id, CancellationToken cancellationToken = default)
    {
        await ExecuteAsync("DELETE FROM backup_files WHERE destination_id = $id; DELETE FROM backup_folder_names WHERE destination_id = $id; DELETE FROM backup_destinations WHERE id = $id;", cancellationToken, ("$id", id)).ConfigureAwait(false);
        PearlLog.Info("backup", $"Backup place {id} forgotten; its copies stay where they are.");
    }

    /// <summary>D37: copies whose original was deleted, oldest gone first. They stay until removed by the person.</summary>
    public async Task<IReadOnlyList<PhotoBackupDeletedItem>> ListDeletedInOriginalAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "SELECT source_key, copy_path, size, source_gone_since_utc FROM backup_files WHERE destination_id = $id AND source_gone_since_utc IS NOT NULL ORDER BY source_gone_since_utc, copy_path;");
        command.AddParameter("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var list = new List<PhotoBackupDeletedItem>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new PhotoBackupDeletedItem(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), SqliteValue.ParseDate(reader.GetString(3))));
        }

        return list;
    }

    /// <summary>
    /// The person removes copies whose original is gone (D37; the screen asks first). Only listed ones, only inside the
    /// place, only while their original is still gone. Returns how many were removed.
    /// </summary>
    public async Task<int> RemoveDeletedCopiesAsync(string id, IReadOnlyCollection<string> sourceKeys, CancellationToken cancellationToken = default)
    {
        var destination = await GetDestinationAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Backup place not found: {id}");
        var chosen = sourceKeys.ToHashSet(StringComparer.Ordinal);
        var removable = (await ListDeletedInOriginalAsync(id, cancellationToken).ConfigureAwait(false)).Where(item => chosen.Contains(item.SourceKey)).ToList();
        var removed = new List<string>();
        foreach (var item in removable)
        {
            var file = InsidePlace(destination.RootPath, item.CopyPath);
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }

                removed.Add(item.SourceKey);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PearlLog.Warning("backup", $"A copy could not be removed: {file}.", ex);
            }
        }

        await writeGate(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            foreach (var key in removed)
            {
                await using var command = connection.CreateCommand("DELETE FROM backup_files WHERE destination_id = $id AND source_key = $key;", transaction);
                command.AddParameter("$id", id);
                command.AddParameter("$key", key);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        PearlLog.Info("backup", $"The person removed {removed.Count} copies whose original was deleted, in {destination.RootPath}.");
        return removed.Count;
    }

    /// <summary>A path inside a place (never outside it, whatever the catalog says).</summary>
    internal static string InsidePlace(string placeRoot, string relativePath)
        => AssetOriginalPathResolver.ResolveInsideDirectory(placeRoot, relativePath);

    internal async Task<string> LibraryIdAsync(CancellationToken cancellationToken)
        => (await new LibraryManifestService().ReadManifestAsync(Paths, cancellationToken).ConfigureAwait(false))?.LibraryId.ToString()
           ?? throw new InvalidOperationException("The library's manifest could not be read.");

    /// <summary>The library and its active photo folders on disk.</summary>
    private async Task<IReadOnlyList<string>> SourceRootsAsync(CancellationToken cancellationToken)
    {
        var roots = new List<string> { Path.TrimEndingDirectorySeparator(Path.GetFullPath(Paths.Root)) };
        foreach (var folder in await new LibraryFolderRepository(Paths).ListAsync(includeInactive: false, cancellationToken).ConfigureAwait(false))
        {
            if (folder.Kind != LibraryFolderKind.InternalOriginals)
            {
                roots.Add(Path.TrimEndingDirectorySeparator(AssetOriginalPathResolver.ResolveStorageRoot(Paths, folder.RootPath)));
            }
        }

        return roots;
    }

    private static bool IsSameOrInside(string path, string folder)
        => string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
           || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static string? VolumeLabelOf(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return root;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady && drive.VolumeLabel.Length > 0 ? $"{drive.VolumeLabel} ({root.TrimEnd('\\')})" : root.TrimEnd('\\');
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
        => await writeGate(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand(sql);
            foreach (var (name, value) in parameters)
            {
                command.AddParameter(name, value);
            }

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

    internal sealed record Marker(string App, string LibraryId, string DestinationId, string PreviousVersionsName, DateTimeOffset CreatedAtUtc, string About);

    private static readonly JsonSerializerOptions MarkerJson = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    internal static Marker? ReadMarker(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<Marker>(File.ReadAllText(file), MarkerJson);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void WriteMarker(string root, Marker marker)
        => AtomicFile.WriteAllTextAsync(Path.Combine(root, MarkerFileName), JsonSerializer.Serialize(marker, MarkerJson) + Environment.NewLine, CancellationToken.None).GetAwaiter().GetResult();
}
