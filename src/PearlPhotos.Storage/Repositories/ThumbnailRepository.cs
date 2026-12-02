using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class ThumbnailRepository : SqliteRepositoryBase, IThumbnailRepository
{
    public ThumbnailRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task UpsertPendingAsync(string assetId, CancellationToken cancellationToken = default)
    {
        ValidateAssetId(assetId);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO thumbnail_status (
                asset_id,
                small_status,
                medium_status,
                large_status,
                updated_at_utc
            )
            VALUES (
                $asset_id,
                $small_status,
                $medium_status,
                $large_status,
                $updated_at_utc
            )
            ON CONFLICT(asset_id) DO NOTHING;
            """);
        command.AddParameter("$asset_id", assetId);
        command.AddParameter("$small_status", ThumbnailStatus.Pending.ToString());
        command.AddParameter("$medium_status", ThumbnailStatus.Pending.ToString());
        command.AddParameter("$large_status", ThumbnailStatus.Pending.ToString());
        command.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ThumbnailInfo?> GetAsync(string assetId, CancellationToken cancellationToken = default)
    {
        ValidateAssetId(assetId);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT * FROM thumbnail_status WHERE asset_id = $asset_id;");
        command.AddParameter("$asset_id", assetId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadThumbnailInfo(reader) : null;
    }

    public Task UpdateSmallAsync(string assetId, string status, string? path, CancellationToken cancellationToken = default)
        => UpdateAsync(assetId, "small_status", "small_path", status, path, cancellationToken);

    public Task UpdateMediumAsync(string assetId, string status, string? path, CancellationToken cancellationToken = default)
        => UpdateAsync(assetId, "medium_status", "medium_path", status, path, cancellationToken);

    public async Task<IReadOnlyList<ThumbnailInfo>> ListMissingAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM thumbnail_status
            WHERE small_status <> $completed
               OR medium_status <> $completed
               OR small_path IS NULL
               OR medium_path IS NULL
            ORDER BY updated_at_utc ASC, asset_id
            LIMIT $limit;
            """);
        command.AddParameter("$completed", ThumbnailStatus.Completed.ToString());
        command.AddParameter("$limit", limit);

        return await ReadRowsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ThumbnailInfo>> ListAllAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        ValidateLimit(limit);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT *
            FROM thumbnail_status
            ORDER BY updated_at_utc DESC, asset_id
            LIMIT $limit;
            """);
        command.AddParameter("$limit", limit);

        return await ReadRowsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private async Task UpdateAsync(
        string assetId,
        string statusColumn,
        string pathColumn,
        string status,
        string? path,
        CancellationToken cancellationToken)
    {
        ValidateAssetId(assetId);
        ValidateThumbnailStatus(status);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var changed = await ExecuteUpdateAsync(connection, assetId, statusColumn, pathColumn, status, path, cancellationToken)
            .ConfigureAwait(false);
        if (changed > 0)
        {
            return;
        }

        await UpsertPendingAsync(assetId, cancellationToken).ConfigureAwait(false);
        changed = await ExecuteUpdateAsync(connection, assetId, statusColumn, pathColumn, status, path, cancellationToken)
            .ConfigureAwait(false);
        if (changed == 0)
        {
            throw new InvalidOperationException($"Thumbnail status row was not found: {assetId}");
        }
    }

    private static async Task<int> ExecuteUpdateAsync(
        SqliteConnection connection,
        string assetId,
        string statusColumn,
        string pathColumn,
        string status,
        string? path,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            UPDATE thumbnail_status
            SET
                {statusColumn} = $status,
                {pathColumn} = $path,
                updated_at_utc = $updated_at_utc
            WHERE asset_id = $asset_id;
            """;
        command.AddParameter("$asset_id", assetId);
        command.AddParameter("$status", status);
        command.AddParameter("$path", path);
        command.AddParameter("$updated_at_utc", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<ThumbnailInfo>> ReadRowsAsync(
        SqliteCommand command,
        CancellationToken cancellationToken)
    {
        var rows = new List<ThumbnailInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(ReadThumbnailInfo(reader));
        }

        return rows;
    }

    private static ThumbnailInfo ReadThumbnailInfo(SqliteDataReader reader)
        => new(
            AssetId: reader.GetString(reader.GetOrdinal("asset_id")),
            SmallStatus: Enum.Parse<ThumbnailStatus>(reader.GetString(reader.GetOrdinal("small_status"))),
            MediumStatus: Enum.Parse<ThumbnailStatus>(reader.GetString(reader.GetOrdinal("medium_status"))),
            LargeStatus: Enum.Parse<ThumbnailStatus>(reader.GetString(reader.GetOrdinal("large_status"))),
            UpdatedAtUtc: SqliteValue.ParseDate(reader.GetString(reader.GetOrdinal("updated_at_utc"))),
            SmallPath: SqliteValue.GetNullableString(reader, "small_path"),
            MediumPath: SqliteValue.GetNullableString(reader, "medium_path"),
            LargePath: SqliteValue.GetNullableString(reader, "large_path"));

    private static void ValidateAssetId(string assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }
    }

    private static void ValidateLimit(int limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be greater than zero.");
        }
    }

    private static void ValidateThumbnailStatus(string status)
    {
        if (!Enum.TryParse<ThumbnailStatus>(status, out _))
        {
            throw new ArgumentException($"Unknown thumbnail status: {status}", nameof(status));
        }
    }
}
