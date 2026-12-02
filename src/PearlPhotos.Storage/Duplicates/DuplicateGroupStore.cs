using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// Catalog side of the Duplicates screen. A group is two or more visible logical assets (a Live Photo counts once, by its
/// photo) with the same current SHA-256 (<see cref="DuplicateHashSql.IsCurrent"/>), copies in Pearl Originals and in
/// library folders together. Trash, Missing, permanently deleted, removed folders and empty files are left out; copies in
/// an unreachable folder stay in their group, marked. Reads the catalog only; never touches files.
/// </summary>
public sealed class DuplicateGroupStore : SqliteRepositoryBase
{
    public DuplicateGroupStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    private static string CopiesCte =>
        $"""
        copies AS (
            SELECT h.hash_value, a.id, a.file_size, a.imported_at_utc,
                   {LogicalAssetSql.DisplayDate("a")} AS display_date,
                   {DuplicateHashSql.IsManagedOriginal("a", "lf")} AS is_managed
            FROM asset_hashes h
            JOIN assets a ON a.id = h.asset_id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE {DuplicateHashSql.IsCurrent("h", "a")} AND {DuplicateHashSql.IsGroupMember("a", "lf")}
        ),
        groups AS (
            SELECT hash_value, COUNT(*) AS copy_count, MAX(file_size) AS file_size, SUM(is_managed) AS managed_count,
                   MAX(display_date) AS newest
            FROM copies
            GROUP BY hash_value
            HAVING COUNT(*) > 1
        )
        """;

    /// <summary>One page of groups with their copies (catalog facts only).</summary>
    public async Task<(int Total, IReadOnlyList<DuplicateGroupView> Groups)> ListAsync(DuplicateGroupQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit, 1, 500);
        var filter = query.Filter switch
        {
            DuplicateGroupFilter.HasPearlOriginalsCopy => "AND g.managed_count > 0",
            DuplicateGroupFilter.OnlyLibraryFolders => "AND g.managed_count = 0",
            _ => ""
        };
        var order = query.Sort switch
        {
            DuplicateGroupSort.MostCopies => "g.copy_count DESC, g.file_size DESC, g.hash_value",
            DuplicateGroupSort.Newest => "g.newest DESC, g.hash_value",
            _ => "(g.copy_count - 1) * g.file_size DESC, g.copy_count DESC, g.hash_value"
        };

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var page = new List<(string Hash, long Size, DateTimeOffset? Newest, bool Dismissed)>();
        var total = 0;
        await using (var command = connection.CreateCommand(
                         $"""
                         WITH {CopiesCte}
                         SELECT g.hash_value, g.file_size, g.newest, d.hash_value IS NOT NULL AS dismissed, COUNT(*) OVER () AS total
                         FROM groups g
                         LEFT JOIN duplicate_dismissals d ON d.hash_value = g.hash_value AND g.copy_count <= d.member_count
                         WHERE ($include_dismissed = 1 OR d.hash_value IS NULL) {filter}
                         ORDER BY {order}
                         LIMIT $limit OFFSET $offset;
                         """))
        {
            command.AddParameter("$include_dismissed", query.IncludeDismissed ? 1 : 0);
            command.AddParameter("$limit", limit);
            command.AddParameter("$offset", Math.Max(0, query.Offset));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                page.Add((reader.GetString(0), reader.GetInt64(1), ParseDate(reader, 2), reader.GetInt32(3) != 0));
                total = reader.GetInt32(4);
            }
        }

        if (page.Count == 0)
        {
            return (await CountAsync(connection, query, filter, cancellationToken).ConfigureAwait(false), []);
        }

        var copies = await LoadCopiesAsync(connection, page.Select(item => item.Hash).ToList(), cancellationToken).ConfigureAwait(false);
        var groups = page
            .Select(item => new DuplicateGroupView(item.Hash, item.Size, item.Newest, item.Dismissed, copies.GetValueOrDefault(item.Hash) ?? []))
            .ToList();
        return (total, groups);
    }

    /// <summary>The group with this SHA-256 as the catalog has it now (dismissed or not), or null when it is no longer a group.</summary>
    public async Task<DuplicateGroupView?> GetAsync(string sha256, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha256);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var copies = await LoadCopiesAsync(connection, [sha256], cancellationToken).ConfigureAwait(false);
        if (!copies.TryGetValue(sha256, out var list) || list.Count < 2)
        {
            return null;
        }

        bool dismissed;
        await using (var command = connection.CreateCommand("SELECT member_count FROM duplicate_dismissals WHERE hash_value = $hash;"))
        {
            command.AddParameter("$hash", sha256);
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            dismissed = value is long memberCount && list.Count <= memberCount;
        }

        return new DuplicateGroupView(sha256, list.Max(copy => copy.FileSize), list.Max(copy => copy.DisplayDateUtc), dismissed, list);
    }

    private static async Task<int> CountAsync(SqliteConnection connection, DuplicateGroupQuery query, string filter, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            $"""
            WITH {CopiesCte}
            SELECT COUNT(*)
            FROM groups g
            LEFT JOIN duplicate_dismissals d ON d.hash_value = g.hash_value AND g.copy_count <= d.member_count
            WHERE ($include_dismissed = 1 OR d.hash_value IS NULL) {filter};
            """);
        command.AddParameter("$include_dismissed", query.IncludeDismissed ? 1 : 0);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static async Task<Dictionary<string, List<DuplicateCopyView>>> LoadCopiesAsync(
        SqliteConnection connection,
        IReadOnlyList<string> hashes,
        CancellationToken cancellationToken)
    {
        var names = hashes.Select((_, index) => $"$h{index}").ToList();
        await using var command = connection.CreateCommand(
            $"""
            SELECT h.hash_value, a.id, {DuplicateHashSql.IsManagedOriginal("a", "lf")} AS is_managed, a.storage_folder_id,
                   lf.display_name, lf.root_path, a.library_path, a.relative_path_within_folder, a.file_size, a.source_mtime_ticks,
                   {LogicalAssetSql.DisplayDate("a")} AS display_date, a.imported_at_utc, a.is_favorite,
                   (SELECT COUNT(*) FROM album_assets aa WHERE aa.asset_id = a.id) AS album_count,
                   lp.motion_asset_id,
                   CASE WHEN m.source_state = 'Present' AND m.is_deleted = 0 AND m.deleted_permanently_at_utc IS NULL THEN m.file_size END AS motion_size,
                   mh.hash_value AS motion_hash,
                   CASE WHEN a.storage_folder_id IS NULL OR lf.kind = 'InternalOriginals' OR lf.availability <> 'Unavailable' THEN 1 ELSE 0 END AS root_available,
                   m.library_path AS motion_library_path, m.relative_path_within_folder AS motion_relative, mf.root_path AS motion_root,
                   {DuplicateHashSql.IsManagedOriginal("m", "mf")} AS motion_managed, m.source_mtime_ticks AS motion_mtime,
                   (SELECT group_concat(al.name, char(31)) FROM (SELECT al.name FROM album_assets aa JOIN albums al ON al.id = aa.album_id
                        WHERE aa.asset_id = a.id ORDER BY al.name COLLATE NOCASE) al) AS album_names,
                   a.width, a.height, am.camera_make, am.camera_model,
                   CASE WHEN {DuplicateHashSql.IsManagedOriginal("a", "lf")}
                        THEN COALESCE((SELECT o.is_default_import_destination FROM library_folders o WHERE o.kind = 'InternalOriginals' AND o.is_active = 1 LIMIT 1), 1)
                        ELSE COALESCE(lf.is_default_import_destination, 0) END AS import_folder
            FROM asset_hashes h
            JOIN assets a ON a.id = h.asset_id
            LEFT JOIN asset_metadata am ON am.asset_id = a.id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN live_photos lp ON lp.still_asset_id = a.id AND lp.status = 'Complete'
            LEFT JOIN assets m ON m.id = lp.motion_asset_id
            LEFT JOIN library_folders mf ON mf.id = m.storage_folder_id
            LEFT JOIN asset_hashes mh ON mh.asset_id = m.id AND {DuplicateHashSql.IsCurrent("mh", "m")}
            WHERE h.hash_value IN ({string.Join(", ", names)})
              AND {DuplicateHashSql.IsCurrent("h", "a")} AND {DuplicateHashSql.IsGroupMember("a", "lf")}
            ORDER BY h.hash_value, is_managed, a.imported_at_utc, a.id;
            """);
        for (var index = 0; index < hashes.Count; index++)
        {
            command.AddParameter(names[index], hashes[index]);
        }

        var result = new Dictionary<string, List<DuplicateCopyView>>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var hash = reader.GetString(0);
            var isManaged = reader.GetInt32(2) != 0;
            var libraryPath = reader.GetString(6);
            var copy = new DuplicateCopyView(
                AssetId: reader.GetString(1),
                Location: isManaged ? DuplicateCopyLocation.PearlOriginals : DuplicateCopyLocation.LibraryFolder,
                FolderId: reader.IsDBNull(3) ? null : reader.GetString(3),
                FolderDisplayName: isManaged || reader.IsDBNull(4) ? null : reader.GetString(4),
                FolderRootPath: reader.IsDBNull(5) ? null : reader.GetString(5),
                LibraryPath: libraryPath,
                RelativePath: isManaged || reader.IsDBNull(7) ? libraryPath : reader.GetString(7),
                FileSize: reader.GetInt64(8),
                SourceMtimeTicks: reader.IsDBNull(9) ? null : reader.GetInt64(9),
                DisplayDateUtc: ParseDate(reader, 10),
                ImportedAtUtc: ParseDate(reader, 11) ?? DateTimeOffset.MinValue,
                IsFavorite: reader.GetInt32(12) != 0,
                AlbumCount: reader.GetInt32(13),
                MotionAssetId: reader.IsDBNull(14) ? null : reader.GetString(14),
                MotionFileSize: reader.IsDBNull(15) ? null : reader.GetInt64(15),
                MotionSha256: reader.IsDBNull(16) ? null : reader.GetString(16),
                IsRootAvailable: reader.GetInt32(17) != 0)
            {
                Motion = reader.IsDBNull(15)
                    ? null
                    : new DuplicateFileLocation(
                        reader.GetString(18),
                        reader.IsDBNull(20) ? null : reader.GetString(20),
                        reader.IsDBNull(19) ? null : reader.GetString(19),
                        reader.GetInt32(21) != 0,
                        reader.IsDBNull(22) ? null : reader.GetInt64(22),
                        reader.GetInt64(15)),
                AlbumNames = reader.IsDBNull(23) ? [] : reader.GetString(23).Split('\u001f', StringSplitOptions.RemoveEmptyEntries),
                Width = reader.IsDBNull(24) ? null : reader.GetInt32(24),
                Height = reader.IsDBNull(25) ? null : reader.GetInt32(25),
                CameraMake = reader.IsDBNull(26) ? null : reader.GetString(26),
                CameraModel = reader.IsDBNull(27) ? null : reader.GetString(27),
                IsInImportFolder = !reader.IsDBNull(28) && reader.GetInt64(28) != 0
            };
            if (!result.TryGetValue(hash, out var list))
            {
                result[hash] = list = [];
            }

            list.Add(copy);
        }

        return result;
    }

    private static DateTimeOffset? ParseDate(SqliteDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal)
            ? null
            : DateTimeOffset.TryParse(reader.GetString(ordinal), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal, out var value)
                ? value
                : null;
}
