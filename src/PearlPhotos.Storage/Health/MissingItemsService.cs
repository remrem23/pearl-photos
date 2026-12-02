using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public enum MissingItemLiveRole
{
    None,
    /// <summary>The photo of a Live Photo (its movie stays if it is still there).</summary>
    Photo,
    /// <summary>The movie of a Live Photo (the photo stays, as a photo).</summary>
    Movie
}

/// <summary>A catalog record whose file is gone while the place it lived in can be read.</summary>
public sealed record MissingItem(
    string AssetId,
    string FileName,
    string LastKnownPath,
    DateTimeOffset? MissingSinceUtc,
    string PlaceName,
    bool IsInPearlOriginals,
    bool IsInTrash,
    bool IsFavorite,
    IReadOnlyList<string> Albums,
    bool HasDetails,
    string? ThumbnailPath,
    MissingItemLiveRole LiveRole);

public sealed record MissingItemsRemoval(IReadOnlyList<MissingItem> Removed, int Skipped, string BackupPath);

/// <summary>
/// "Review missing items" (T21): catalog records whose file was deleted or moved outside Pearl. An item counts as
/// missing only when its file is not on disk right now (checked again each time, never taken from an old mark) AND the
/// place it lives in can be read: Pearl Originals, or a library folder that is reachable and not empty. Records of a
/// folder or drive that cannot be reached right now are never offered (they are "Unavailable", and come back with it).
/// Removing deletes only Pearl's records (and Pearl's own thumbnails of them) after a catalog backup of kind
/// <see cref="CatalogBackupKind.BeforeCleanup"/>; no file of the person is opened, changed or deleted.
/// </summary>
public sealed class MissingItemsService : SqliteRepositoryBase
{
    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;

    /// <param name="writeGate">Wraps the catalog write (the library write lock). Null runs it directly.</param>
    public MissingItemsService(LibraryPaths paths, Func<Func<Task>, CancellationToken, Task>? writeGate = null, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
        this.writeGate = writeGate ?? ((write, _) => write());
    }

    public async Task<IReadOnlyList<MissingItem>> FindAsync(CancellationToken cancellationToken = default)
    {
        var rows = await ListCandidatesAsync(cancellationToken).ConfigureAwait(false);
        var roles = await ListLiveRolesAsync(cancellationToken).ConfigureAwait(false);
        var readable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var items = new List<MissingItem>();
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.ResolvedRoot is not { } root || row.ResolvedPath is not { } path)
            {
                continue;
            }

            if (!readable.TryGetValue(root, out var canRead))
            {
                // T116: Pearl Originals is inside the open library, so it can always be read, even empty or gone: its
                // records without a file are missing. "Empty is not deleted" stays for the person's folders and drives.
                canRead = row.IsOriginals ? Directory.Exists(Paths.Root) : IsReachable(root, isOriginals: false);
                readable[root] = canRead;
            }

            // An unreachable folder or drive: its items are unavailable, never missing.
            if (!canRead || FileExists(path))
            {
                continue;
            }

            items.Add(new MissingItem(
                row.AssetId,
                row.FileName,
                path,
                row.MissingSinceUtc,
                row.PlaceName,
                row.IsOriginals,
                row.IsInTrash,
                row.IsFavorite,
                row.Albums,
                row.HasDetails,
                ExistingThumbnail(row.ThumbnailPath),
                roles.TryGetValue(row.AssetId, out var role) ? role : MissingItemLiveRole.None));
        }

        return items.OrderBy(item => item.PlaceName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.LastKnownPath, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Removes the chosen records that are still missing now (a file that came back is skipped), after a catalog backup.
    /// Throws, with nothing removed, when the backup cannot be made.
    /// </summary>
    public async Task<MissingItemsRemoval> RemoveAsync(IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        var chosen = assetIds.ToHashSet(StringComparer.Ordinal);
        var current = (await FindAsync(cancellationToken).ConfigureAwait(false)).Where(item => chosen.Contains(item.AssetId)).ToList();
        var skipped = chosen.Count - current.Count;
        if (current.Count == 0)
        {
            return new MissingItemsRemoval([], skipped, "");
        }

        CatalogBackupFile backup;
        try
        {
            backup = await new CatalogBackupService().CreateAsync(Paths, CatalogBackupKind.BeforeCleanup, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (CatalogBackupException ex)
        {
            throw new InvalidOperationException($"Nothing was removed: the catalog backup could not be made first. {ex.Message}", ex);
        }

        var removed = new List<MissingItem>();
        var thumbnails = new List<string>();
        await writeGate(async () =>
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var removing = current.Where(item => !FileExists(item.LastKnownPath)).ToList();
            // T168: the one list of what refers to a record (AssetRecordRemoval): DVD movies and parts (a DVD whole), Live
            // Photos (the other half stays), the iPhone's list, Similar photos; all in this transaction.
            await AssetRecordRemoval.PrepareAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            await AssetRecordRemoval.AddAsync(connection, transaction, removing.Select(item => item.AssetId), cancellationToken).ConfigureAwait(false);
            await AssetRecordRemoval.WholeDvdsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            thumbnails.AddRange(await AssetRecordRemoval.ThumbnailPathsAsync(connection, transaction, cancellationToken).ConfigureAwait(false));
            await AssetRecordRemoval.DeleteAsync(connection, transaction, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
            removed.AddRange(removing);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        foreach (var thumbnail in thumbnails)
        {
            DeleteCacheFile(thumbnail);
        }

        var names = string.Join(", ", removed.Take(10).Select(item => item.FileName)) + (removed.Count > 10 ? $" and {removed.Count - 10} more" : "");
        await new DiagnosticEventWriter(new DiagnosticEventRepository(Paths).AddAsync)
            .InfoAsync(
                DiagnosticModules.Library,
                DiagnosticEventCodes.MissingItemsRemoved,
                $"Removed {removed.Count} record(s) of missing files from the catalog ({names}). No file on disk was touched. Catalog backup first: {Path.GetFileName(backup.Path)}.",
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return new MissingItemsRemoval(removed, skipped + (current.Count - removed.Count), backup.Path);
    }

    private sealed record CandidateRow(
        string AssetId,
        string FileName,
        string? ResolvedRoot,
        string? ResolvedPath,
        DateTimeOffset? MissingSinceUtc,
        string PlaceName,
        bool IsOriginals,
        bool IsInTrash,
        bool IsFavorite,
        IReadOnlyList<string> Albums,
        bool HasDetails,
        string? ThumbnailPath);

    /// <summary>
    /// Pearl Originals' records (each is checked on disk) and library-folder records the folder check marked Missing in an
    /// active folder (checked on disk again). Permanently deleted records are history, never offered; T198: neither are
    /// records the person removed through Pearl (a copy Duplicates moved to the Windows Recycle Bin, anything in Pearl
    /// Trash), see <see cref="PersonRemoval"/>.
    /// </summary>
    private async Task<IReadOnlyList<CandidateRow>> ListCandidatesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT a.id, a.original_filename, a.library_path, a.relative_path_within_folder, a.missing_since_utc,
                   a.is_favorite, a.is_deleted, lf.root_path, lf.display_name,
                   CASE WHEN lf.id IS NULL OR lf.kind = 'InternalOriginals' THEN 1 ELSE 0 END AS is_originals,
                   t.small_path,
                   EXISTS (SELECT 1 FROM asset_metadata m WHERE m.asset_id = a.id),
                   (SELECT group_concat(al.name, char(31)) FROM album_assets aa JOIN albums al ON al.id = aa.album_id WHERE aa.asset_id = a.id)
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN thumbnail_status t ON t.asset_id = a.id
            WHERE a.deleted_permanently_at_utc IS NULL AND {PersonRemoval.MayBeMissing("a")}
              AND (lf.id IS NULL OR lf.kind = 'InternalOriginals' OR (a.source_state = 'Missing' AND lf.is_active = 1));
            """);
        var rows = new List<CandidateRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var isOriginals = reader.GetInt32(9) == 1;
            string? root = null;
            string? path = null;
            try
            {
                if (isOriginals)
                {
                    root = Path.GetFullPath(Paths.Originals);
                    path = AssetOriginalPathResolver.ResolveInsideDirectory(Paths.Root, reader.GetString(2));
                }
                else if (!reader.IsDBNull(7) && !reader.IsDBNull(3))
                {
                    root = AssetOriginalPathResolver.ResolveStorageRoot(Paths, reader.GetString(7));
                    path = AssetOriginalPathResolver.ResolveInsideDirectory(root, reader.GetString(3));
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or PathTooLongException)
            {
                // A path Pearl cannot resolve safely is never offered.
                root = null;
            }

            rows.Add(new CandidateRow(
                reader.GetString(0),
                reader.GetString(1),
                root,
                path,
                reader.IsDBNull(4) ? null : SqliteValue.ParseDate(reader.GetString(4)),
                isOriginals ? Strings.Settings_LocationOriginals : reader.IsDBNull(8) ? Strings.Missing_PlaceLibraryFolder : reader.GetString(8),
                isOriginals,
                reader.GetInt32(6) == 1,
                reader.GetInt32(5) == 1,
                reader.IsDBNull(12) ? [] : reader.GetString(12).Split('\u001f', StringSplitOptions.RemoveEmptyEntries),
                reader.GetInt32(11) == 1,
                reader.IsDBNull(10) ? null : reader.GetString(10)));
        }

        return rows;
    }

    private async Task<Dictionary<string, MissingItemLiveRole>> ListLiveRolesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT still_asset_id, motion_asset_id FROM live_photos WHERE status = 'Complete';");
        var roles = new Dictionary<string, MissingItemLiveRole>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0))
            {
                roles[reader.GetString(0)] = MissingItemLiveRole.Photo;
            }

            if (!reader.IsDBNull(1))
            {
                roles[reader.GetString(1)] = MissingItemLiveRole.Movie;
            }
        }

        return roles;
    }

    /// <summary>
    /// The place can be read now: the folder exists and can be listed, and (for a library folder) is not empty, which is
    /// how a disconnected drive or an unmounted share looks; the folder check treats it the same way.
    /// </summary>
    private static bool IsReachable(string root, bool isOriginals)
    {
        try
        {
            if (!Directory.Exists(root))
            {
                return false;
            }

            using var entries = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
            return entries.MoveNext() || isOriginals;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool FileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cannot tell: treat it as present, so nothing is offered for removal.
            return true;
        }
    }

    private string? ExistingThumbnail(string? relative)
        => CacheFile(relative) is { } file && File.Exists(file) ? file : null;

    /// <summary>A path inside Pearl's thumbnail cache, or null; nothing outside the cache is ever deleted here.</summary>
    private string? CacheFile(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative))
        {
            return null;
        }

        try
        {
            var full = AssetOriginalPathResolver.ResolveInsideDirectory(Paths.Root, relative);
            var cache = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Paths.ThumbnailCache)) + Path.DirectorySeparatorChar;
            return full.StartsWith(cache, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private void DeleteCacheFile(string relative)
    {
        if (CacheFile(relative) is not { } file)
        {
            return;
        }

        try
        {
            if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0)
            {
                File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An old preview left in the cache is only disk space; the health check offers to remove unused ones.
        }
    }

    public static string Describe(MissingItem item)
        => string.Create(CultureInfo.InvariantCulture,
            $"{item.FileName} | {item.PlaceName} | {item.LastKnownPath} | missing since {(item.MissingSinceUtc is { } at ? at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "unknown")}{(item.IsInTrash ? " | in Trash" : "")}{(item.LiveRole == MissingItemLiveRole.None ? "" : $" | Live Photo {item.LiveRole.ToString().ToLowerInvariant()}")}");
}
