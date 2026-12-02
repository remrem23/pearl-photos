using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class AssetRepository : SqliteRepositoryBase, IAssetRepository
{
    public AssetRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    internal const string InsertSql =
            """
            INSERT INTO assets (
                id,
                media_type,
                library_path,
                original_filename,
                library_filename,
                extension,
                file_size,
                taken_at_utc,
                imported_at_utc,
                modified_at_utc,
                width,
                height,
                duration_ms,
                is_favorite,
                is_hidden,
                is_deleted,
                deleted_permanently_at_utc,
                storage_folder_id,
                relative_path_within_folder
            )
            VALUES (
                $id,
                $media_type,
                $library_path,
                $original_filename,
                $library_filename,
                $extension,
                $file_size,
                $taken_at_utc,
                $imported_at_utc,
                $modified_at_utc,
                $width,
                $height,
                $duration_ms,
                $is_favorite,
                $is_hidden,
                $is_deleted,
                $deleted_permanently_at_utc,
                $storage_folder_id,
                $relative_path_within_folder
            );
            """;

    public async Task AddAsync(Asset asset, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(InsertSql);

        AddAssetParameters(command, asset);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<Asset?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT
                a.*,
                lf.root_path AS storage_folder_root_path,
                lf.kind AS storage_folder_kind,
                lf.is_active AS storage_folder_is_active
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.id = $id;
            """);
        command.AddParameter("$id", id);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadAsset(reader) : null;
    }

    /// <summary>The assets with these ids, in no particular order; ids that are not in the catalog are left out.</summary>
    public async Task<IReadOnlyList<Asset>> GetByIdsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var assets = new List<Asset>(ids.Count);
        if (ids.Count == 0)
        {
            return assets;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var chunk in ids.Distinct(StringComparer.Ordinal).Chunk(500))
        {
            await using var command = connection.CreateCommand(
                $"""
                 SELECT
                     a.*,
                     lf.root_path AS storage_folder_root_path,
                     lf.kind AS storage_folder_kind,
                     lf.is_active AS storage_folder_is_active
                 FROM assets a
                 LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
                 WHERE a.id IN ({string.Join(", ", chunk.Select((_, index) => $"$id_{index}"))});
                 """);
            for (var index = 0; index < chunk.Length; index++)
            {
                command.AddParameter($"$id_{index}", chunk[index]);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                assets.Add(ReadAsset(reader));
            }
        }

        return assets;
    }

    public async Task<IReadOnlyList<Asset>> ListAsync(int limit = 100, int offset = 0, CancellationToken cancellationToken = default)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }

        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "Offset cannot be negative.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT
                a.*,
                lf.root_path AS storage_folder_root_path,
                lf.kind AS storage_folder_kind,
                lf.is_active AS storage_folder_is_active
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            ORDER BY a.imported_at_utc DESC, a.id
            LIMIT $limit OFFSET $offset;
            """);
        command.AddParameter("$limit", limit);
        command.AddParameter("$offset", offset);

        var assets = new List<Asset>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            assets.Add(ReadAsset(reader));
        }

        return assets;
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT COUNT(*) FROM assets;");
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result);
    }

    public async Task<int> CountFavoritesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            SELECT COUNT(*)
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.is_deleted = 0
              AND a.source_state <> 'Missing'
              AND a.is_hidden = 0
              AND a.is_favorite = 1
              AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
              AND {{LogicalAssetSql.IsVisible("a")}};
            """);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<bool> ExistsAsync(string assetId, CancellationToken cancellationToken = default)
    {
        ValidateAssetId(assetId);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT 1 FROM assets WHERE id = $id LIMIT 1;");
        command.AddParameter("$id", assetId);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is not null;
    }

    /// <summary>Moves an asset into Pearl Trash (shared with the duplicate actions, which run it in their own transaction).</summary>
    internal const string MarkDeletedSql =
        """
        UPDATE assets
        SET
            is_deleted = 1,
            deleted_permanently_at_utc = NULL
        WHERE id = $id;
        """;

    public async Task MarkDeletedAsync(string assetId, DateTimeOffset deletedAtUtc, CancellationToken cancellationToken = default)
    {
        ValidateAssetId(assetId);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(MarkDeletedSql);
        command.AddParameter("$id", assetId);

        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Asset was not found: {assetId}");
        }
    }

    public async Task RestoreAsync(string assetId, CancellationToken cancellationToken = default)
    {
        ValidateAssetId(assetId);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE assets
            SET
                is_deleted = 0,
                deleted_permanently_at_utc = NULL
            WHERE id = $id;
            """);
        command.AddParameter("$id", assetId);

        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Asset was not found: {assetId}");
        }
    }

    public async Task MarkPermanentlyDeletedAsync(
        string assetId,
        DateTimeOffset deletedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ValidateAssetId(assetId);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE assets
            SET
                is_deleted = 1,
                deleted_permanently_at_utc = $deleted_permanently_at_utc
            WHERE id = $id;
            """);
        command.AddParameter("$id", assetId);
        command.AddParameter("$deleted_permanently_at_utc", SqliteValue.ToUtcString(deletedAtUtc));

        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Asset was not found: {assetId}");
        }
    }

    public async Task SetFavoriteAsync(string assetId, bool isFavorite, CancellationToken cancellationToken = default)
    {
        ValidateAssetId(assetId);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            UPDATE assets
            SET is_favorite = $is_favorite
            WHERE id = {{LogicalAssetSql.LogicalId("$id")}};
            """);
        command.AddParameter("$id", assetId);
        command.AddParameter("$is_favorite", isFavorite ? 1 : 0);

        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Asset was not found: {assetId}");
        }
    }

    public async Task UpdateMetadataFieldsAsync(
        string assetId,
        DateTimeOffset? takenAtUtc,
        int? width,
        int? height,
        long? durationMs,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE assets
            SET
                taken_at_utc = COALESCE($taken_at_utc, taken_at_utc),
                width = COALESCE($width, width),
                height = COALESCE($height, height),
                duration_ms = COALESCE($duration_ms, duration_ms)
            WHERE id = $id;
            """);
        command.AddParameter("$id", assetId);
        command.AddParameter("$taken_at_utc", SqliteValue.ToDbDate(takenAtUtc));
        command.AddParameter("$width", width);
        command.AddParameter("$height", height);
        command.AddParameter("$duration_ms", durationMs);

        var changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Asset was not found: {assetId}");
        }
    }

    internal static void AddAssetParameters(SqliteCommand command, Asset asset)
    {
        command.AddParameter("$id", asset.Id);
        command.AddParameter("$media_type", asset.MediaType.ToString());
        command.AddParameter("$library_path", asset.LibraryPath);
        command.AddParameter("$original_filename", asset.OriginalFilename);
        command.AddParameter("$library_filename", asset.LibraryFilename);
        command.AddParameter("$extension", asset.Extension);
        command.AddParameter("$file_size", asset.FileSize);
        command.AddParameter("$taken_at_utc", SqliteValue.ToDbDate(asset.TakenAtUtc));
        command.AddParameter("$imported_at_utc", SqliteValue.ToUtcString(asset.ImportedAtUtc));
        command.AddParameter("$modified_at_utc", SqliteValue.ToDbDate(asset.ModifiedAtUtc));
        command.AddParameter("$width", asset.Width);
        command.AddParameter("$height", asset.Height);
        command.AddParameter("$duration_ms", asset.DurationMs);
        command.AddParameter("$is_favorite", asset.IsFavorite ? 1 : 0);
        command.AddParameter("$is_hidden", asset.IsHidden ? 1 : 0);
        command.AddParameter("$is_deleted", asset.IsDeleted ? 1 : 0);
        command.AddParameter("$deleted_permanently_at_utc", SqliteValue.ToDbDate(asset.DeletedPermanentlyAtUtc));
        command.AddParameter("$storage_folder_id", asset.StorageFolderId);
        command.AddParameter("$relative_path_within_folder", asset.RelativePathWithinFolder);
    }

    private static void ValidateAssetId(string assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }
    }

    private static Asset ReadAsset(SqliteDataReader reader)
    {
        return new Asset(
            Id: reader.GetString(reader.GetOrdinal("id")),
            MediaType: Enum.Parse<MediaType>(reader.GetString(reader.GetOrdinal("media_type"))),
            LibraryPath: reader.GetString(reader.GetOrdinal("library_path")),
            OriginalFilename: reader.GetString(reader.GetOrdinal("original_filename")),
            LibraryFilename: reader.GetString(reader.GetOrdinal("library_filename")),
            Extension: reader.GetString(reader.GetOrdinal("extension")),
            FileSize: reader.GetInt64(reader.GetOrdinal("file_size")),
            ImportedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("imported_at_utc"))),
            TakenAtUtc: SqliteValue.GetNullableDate(reader, "taken_at_utc"),
            ModifiedAtUtc: SqliteValue.GetNullableDate(reader, "modified_at_utc"),
            Width: SqliteValue.GetNullableInt32(reader, "width"),
            Height: SqliteValue.GetNullableInt32(reader, "height"),
            DurationMs: SqliteValue.GetNullableInt64(reader, "duration_ms"),
            IsFavorite: reader.GetInt32(reader.GetOrdinal("is_favorite")) == 1,
            IsHidden: reader.GetInt32(reader.GetOrdinal("is_hidden")) == 1,
            IsDeleted: reader.GetInt32(reader.GetOrdinal("is_deleted")) == 1,
            DeletedPermanentlyAtUtc: SqliteValue.GetNullableDate(reader, "deleted_permanently_at_utc"),
            StorageFolderId: GetOptionalString(reader, "storage_folder_id"),
            RelativePathWithinFolder: GetOptionalString(reader, "relative_path_within_folder"),
            StorageFolderRootPath: GetOptionalString(reader, "storage_folder_root_path"),
            StorageFolderKind: GetOptionalEnum<LibraryFolderKind>(reader, "storage_folder_kind"),
            IsStorageFolderActive: GetOptionalInt(reader, "storage_folder_is_active") != 0);
    }

    private static string? GetOptionalString(SqliteDataReader reader, string column)
    {
        try
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static int? GetOptionalInt(SqliteDataReader reader, string column)
    {
        try
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static TEnum? GetOptionalEnum<TEnum>(SqliteDataReader reader, string column)
        where TEnum : struct
    {
        var value = GetOptionalString(reader, column);
        return Enum.TryParse<TEnum>(value, out var parsed) ? parsed : null;
    }
}
