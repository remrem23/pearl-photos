using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class TrashRepository : SqliteRepositoryBase, ITrashRepository
{
    public TrashRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <summary>Adds a Pearl Trash row (shared with the duplicate actions, which run it in their own transaction).</summary>
    internal const string InsertSql =
        """
        INSERT INTO trash_items (
            id,
            asset_id,
            deleted_at_utc,
            original_location,
            reason
        )
        VALUES (
            $id,
            $asset_id,
            $deleted_at_utc,
            $original_location,
            $reason
        );
        """;

    public async Task AddAsync(TrashItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ValidateId(item.Id, nameof(item));
        ValidateId(item.AssetId, nameof(item));

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(InsertSql);
        AddTrashParameters(command, item);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<TrashItem?> GetByAssetIdAsync(string assetId, CancellationToken cancellationToken = default)
    {
        ValidateId(assetId, nameof(assetId));
        return GetOneAsync("WHERE asset_id = $value ORDER BY deleted_at_utc DESC, id DESC LIMIT 1;", assetId, cancellationToken);
    }

    public Task<TrashItem?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        ValidateId(id, nameof(id));
        return GetOneAsync("WHERE id = $value LIMIT 1;", id, cancellationToken);
    }

    public async Task<IReadOnlyList<TrashItemView>> ListAsync(
        LibraryPaths paths,
        int limit = 200,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ValidateLimit(limit);
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "Offset cannot be negative.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            SELECT
                ti.id AS trash_item_id,
                ti.asset_id,
                ti.deleted_at_utc,
                ti.original_location,
                ti.reason,
                a.original_filename,
                a.media_type,
                a.file_size,
                a.library_path,
                a.storage_folder_id,
                a.relative_path_within_folder,
                lf.root_path AS library_folder_root_path,
                ts.small_status,
                ts.small_path,
                ts.medium_status,
                ts.medium_path
            FROM trash_items ti
            INNER JOIN assets a ON a.id = ti.asset_id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
            WHERE a.is_deleted = 1
              AND a.deleted_permanently_at_utc IS NULL
              AND {{LogicalAssetSql.IsVisible("a")}}
            ORDER BY ti.deleted_at_utc DESC, ti.id DESC
            LIMIT $limit OFFSET $offset;
            """);
        command.AddParameter("$limit", limit);
        command.AddParameter("$offset", offset);

        var rows = new List<TrashItemView>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var relativePath = reader.GetString(reader.GetOrdinal("library_path"));
            var storageFolderId = SqliteValue.GetNullableString(reader, "storage_folder_id");
            var relativePathWithinFolder = SqliteValue.GetNullableString(reader, "relative_path_within_folder");
            rows.Add(new TrashItemView(
                TrashItemId: reader.GetString(reader.GetOrdinal("trash_item_id")),
                AssetId: reader.GetString(reader.GetOrdinal("asset_id")),
                OriginalFilename: reader.GetString(reader.GetOrdinal("original_filename")),
                MediaType: Enum.Parse<MediaType>(reader.GetString(reader.GetOrdinal("media_type"))),
                FileSize: reader.GetInt64(reader.GetOrdinal("file_size")),
                DeletedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("deleted_at_utc"))),
                OriginalLocation: SqliteValue.GetNullableString(reader, "original_location"),
                Reason: SqliteValue.GetNullableString(reader, "reason"),
                SmallThumbnailPath: SqliteValue.GetNullableString(reader, "small_path"),
                SmallThumbnailStatus: GetThumbnailStatus(reader, "small_status"),
                MediumThumbnailPath: SqliteValue.GetNullableString(reader, "medium_path"),
                MediumThumbnailStatus: GetThumbnailStatus(reader, "medium_status"),
                RelativeLibraryPath: relativePath,
                AbsoluteLibraryPath: ResolveOriginalPath(
                    paths,
                    SqliteValue.GetNullableString(reader, "library_folder_root_path"),
                    relativePathWithinFolder,
                    relativePath),
                SidecarPath: GetSidecarPath(storageFolderId, relativePathWithinFolder, relativePath)));
        }

        return rows;
    }

    public async Task RemoveByAssetIdAsync(string assetId, CancellationToken cancellationToken = default)
    {
        ValidateId(assetId, nameof(assetId));

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("DELETE FROM trash_items WHERE asset_id = $asset_id;");
        command.AddParameter("$asset_id", assetId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves the assets to Pearl Trash in one transaction (T90): each is marked deleted and gets its Trash row together,
    /// so a failure in between can no longer leave a photo hidden from the grid and missing from Trash. Assets that already
    /// have a Trash row keep it.
    /// </summary>
    public async Task MoveIntoTrashAsync(IReadOnlyList<TrashItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var item in items)
            {
                await using (var mark = connection.CreateCommand(AssetRepository.MarkDeletedSql, transaction))
                {
                    mark.AddParameter("$id", item.AssetId);
                    if (await mark.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
                    {
                        throw new InvalidOperationException($"Asset was not found: {item.AssetId}");
                    }
                }

                await using (var existing = connection.CreateCommand("SELECT COUNT(*) FROM trash_items WHERE asset_id = $asset_id;", transaction))
                {
                    existing.AddParameter("$asset_id", item.AssetId);
                    if (Convert.ToInt32(await existing.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0)
                    {
                        continue;
                    }
                }

                await using var insert = connection.CreateCommand(InsertSql, transaction);
                AddTrashParameters(insert, item);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Takes the assets out of Pearl Trash in one transaction (T90): the asset and its Trash row together.</summary>
    public async Task RestoreFromTrashAsync(IReadOnlyList<string> assetIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var assetId in assetIds)
            {
                ValidateId(assetId, nameof(assetIds));
                await using var command = connection.CreateCommand(
                    """
                    UPDATE assets SET is_deleted = 0, deleted_permanently_at_utc = NULL WHERE id = $asset_id;
                    DELETE FROM trash_items WHERE asset_id = $asset_id;
                    """,
                    transaction);
                command.AddParameter("$asset_id", assetId);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            SELECT COUNT(*)
            FROM trash_items ti
            INNER JOIN assets a ON a.id = ti.asset_id
            WHERE a.is_deleted = 1
              AND a.deleted_permanently_at_utc IS NULL
              AND {{LogicalAssetSql.IsVisible("a")}};
            """);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result);
    }

    private async Task<TrashItem?> GetOneAsync(string whereClause, string value, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT *
            FROM trash_items
            {whereClause}
            """);
        command.AddParameter("$value", value);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadTrashItem(reader) : null;
    }

    internal static void AddTrashParameters(SqliteCommand command, TrashItem item)
    {
        command.AddParameter("$id", item.Id);
        command.AddParameter("$asset_id", item.AssetId);
        command.AddParameter("$deleted_at_utc", SqliteValue.ToUtcString(item.DeletedAtUtc));
        command.AddParameter("$original_location", item.OriginalLocation);
        command.AddParameter("$reason", item.Reason);
    }

    private static TrashItem ReadTrashItem(SqliteDataReader reader)
        => new(
            Id: reader.GetString(reader.GetOrdinal("id")),
            AssetId: reader.GetString(reader.GetOrdinal("asset_id")),
            DeletedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("deleted_at_utc"))),
            OriginalLocation: SqliteValue.GetNullableString(reader, "original_location"),
            Reason: SqliteValue.GetNullableString(reader, "reason"));

    private static string? ResolveOriginalPath(
        LibraryPaths paths,
        string? storageRootPath,
        string? relativePathWithinFolder,
        string relativePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(storageRootPath)
                && !string.IsNullOrWhiteSpace(relativePathWithinFolder))
            {
                var storageRoot = AssetOriginalPathResolver.ResolveStorageRoot(paths, storageRootPath);
                return AssetOriginalPathResolver.ResolveInsideDirectory(storageRoot, relativePathWithinFolder);
            }

            return LibraryPathSafety.ResolveLibraryPath(paths, relativePath);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string GetSidecarPath(
        string? storageFolderId,
        string? relativePathWithinFolder,
        string relativeLibraryPath)
    {
        if (!string.IsNullOrWhiteSpace(storageFolderId)
            && !string.Equals(storageFolderId, LibraryFolderRepository.InternalOriginalsFolderId, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(relativePathWithinFolder))
        {
            return $"Sidecars/LibraryFolders/{storageFolderId}/{relativePathWithinFolder.Replace('\\', '/')}.json";
        }

        const string originalsPrefix = "Originals/";
        var normalized = relativeLibraryPath.Replace('\\', '/');
        return normalized.StartsWith(originalsPrefix, StringComparison.OrdinalIgnoreCase)
            ? $"Sidecars/{normalized[originalsPrefix.Length..]}.json"
            : $"Sidecars/{normalized}.json";
    }

    private static ThumbnailStatus GetThumbnailStatus(SqliteDataReader reader, string column)
    {
        var ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal)
            ? ThumbnailStatus.Pending
            : Enum.Parse<ThumbnailStatus>(reader.GetString(ordinal));
    }

    private static void ValidateId(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Id cannot be empty.", parameterName);
        }
    }

    private static void ValidateLimit(int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }
    }
}
