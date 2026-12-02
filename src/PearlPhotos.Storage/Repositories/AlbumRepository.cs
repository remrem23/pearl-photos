using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public sealed class AlbumRepository : SqliteRepositoryBase
{
    public AlbumRepository(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task<IReadOnlyList<AlbumSummary>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            SELECT a.id, a.name, a.created_at_utc, a.updated_at_utc, COUNT(aa.asset_id) AS asset_count
            FROM albums a
            LEFT JOIN album_assets aa ON aa.album_id = a.id AND {{LogicalAssetSql.IsVisibleId("aa.asset_id")}}
            GROUP BY a.id, a.name, a.created_at_utc, a.updated_at_utc
            ORDER BY a.name COLLATE NOCASE;
            """);

        var albums = new List<AlbumSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            albums.Add(new AlbumSummary(
                AlbumId: reader.GetString(reader.GetOrdinal("id")),
                Name: reader.GetString(reader.GetOrdinal("name")),
                AssetCount: reader.GetInt32(reader.GetOrdinal("asset_count")),
                CreatedAtUtc: DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("created_at_utc")), System.Globalization.CultureInfo.InvariantCulture),
                UpdatedAtUtc: DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("updated_at_utc")), System.Globalization.CultureInfo.InvariantCulture)));
        }

        return albums;
    }

    public async Task<AlbumSummary> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = NormalizeName(name);
        var now = DateTimeOffset.UtcNow;
        var album = new AlbumSummary(AssetId.New().Value, normalizedName, 0, now, now);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO albums (id, name, created_at_utc, updated_at_utc)
            VALUES ($id, $name, $created_at_utc, $updated_at_utc);
            """);
        command.AddParameter("$id", album.AlbumId);
        command.AddParameter("$name", album.Name);
        command.AddParameter("$created_at_utc", album.CreatedAtUtc);
        command.AddParameter("$updated_at_utc", album.UpdatedAtUtc);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return album;
    }

    public async Task<bool> NameExistsAsync(string name, CancellationToken cancellationToken = default)
    {
        var normalizedName = NormalizeName(name);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "SELECT COUNT(*) FROM albums WHERE name = $name COLLATE NOCASE;");
        command.AddParameter("$name", normalizedName);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    public async Task AddAssetAsync(string albumId, string assetId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(albumId) || string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Album and asset ids are required.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var insert = connection.CreateCommand(
            $$"""
            INSERT OR IGNORE INTO album_assets (album_id, asset_id, added_at_utc)
            VALUES ($album_id, {{LogicalAssetSql.LogicalId("$asset_id")}}, $added_at_utc);
            """))
        {
            insert.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)transaction;
            insert.AddParameter("$album_id", albumId);
            insert.AddParameter("$asset_id", assetId);
            insert.AddParameter("$added_at_utc", DateTimeOffset.UtcNow);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var update = connection.CreateCommand(
            "UPDATE albums SET updated_at_utc = $updated_at_utc WHERE id = $album_id;"))
        {
            update.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)transaction;
            update.AddParameter("$updated_at_utc", DateTimeOffset.UtcNow);
            update.AddParameter("$album_id", albumId);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds several items in one transaction (for example Undo of a removal). Like <see cref="AddAssetAsync"/>, a Live
    /// Photo movie is stored as its photo and items already in the album are left as they are. Returns how many were added.
    /// </summary>
    public async Task<int> AddAssetsAsync(string albumId, IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(albumId))
        {
            throw new ArgumentException("Album id is required.", nameof(albumId));
        }

        ArgumentNullException.ThrowIfNull(assetIds);
        var ids = assetIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return 0;
        }

        var now = DateTimeOffset.UtcNow;
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var insert = connection.CreateCommand(
            $$"""
            INSERT OR IGNORE INTO album_assets (album_id, asset_id, added_at_utc)
            VALUES ($album_id, {{LogicalAssetSql.LogicalId("$asset_id")}}, $added_at_utc);
            """);
        insert.Transaction = transaction;
        insert.AddParameter("$album_id", albumId);
        insert.AddParameter("$added_at_utc", now);
        var assetParameter = insert.Parameters.AddWithValue("$asset_id", "");
        var added = 0;
        foreach (var id in ids)
        {
            assetParameter.Value = id;
            added += await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (added > 0)
        {
            await using var update = connection.CreateCommand(
                "UPDATE albums SET updated_at_utc = $updated_at_utc WHERE id = $album_id;");
            update.Transaction = transaction;
            update.AddParameter("$updated_at_utc", now);
            update.AddParameter("$album_id", albumId);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return added;
    }

    /// <summary>
    /// Renames an album. The new name must not be empty and must not match another album's name, ignoring case
    /// ("summer" and "Summer" are the same name); changing only the case of the album's own name is allowed.
    /// </summary>
    public async Task<AlbumSummary> RenameAsync(string albumId, string newName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(albumId))
        {
            throw new ArgumentException("Album id is required.", nameof(albumId));
        }

        var normalizedName = NormalizeName(newName);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Compared here rather than with SQLite's NOCASE, which folds only ASCII letters: "Лето" and "лето" are the
        // same album name too.
        await using (var others = connection.CreateCommand("SELECT name FROM albums WHERE id <> $album_id;"))
        {
            others.Transaction = transaction;
            others.AddParameter("$album_id", albumId);
            await using var reader = await others.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(0), normalizedName, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AlbumNameTakenException(normalizedName);
                }
            }
        }

        await using (var update = connection.CreateCommand(
            "UPDATE albums SET name = $name, updated_at_utc = $updated_at_utc WHERE id = $album_id;"))
        {
            update.Transaction = transaction;
            update.AddParameter("$name", normalizedName);
            update.AddParameter("$updated_at_utc", DateTimeOffset.UtcNow);
            update.AddParameter("$album_id", albumId);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                throw new InvalidOperationException(Strings.Albums_NoLongerExists);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (await ListAsync(cancellationToken).ConfigureAwait(false)).First(album => album.AlbumId == albumId);
    }

    /// <summary>
    /// Deletes an album and its memberships. Only the catalog list goes away: the photos stay in the library and their
    /// files are not touched. Returns false when the album did not exist.
    /// </summary>
    public async Task<bool> DeleteAsync(string albumId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(albumId))
        {
            throw new ArgumentException("Album id is required.", nameof(albumId));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var memberships = connection.CreateCommand("DELETE FROM album_assets WHERE album_id = $album_id;"))
        {
            memberships.Transaction = transaction;
            memberships.AddParameter("$album_id", albumId);
            await memberships.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        int deleted;
        await using (var album = connection.CreateCommand("DELETE FROM albums WHERE id = $album_id;"))
        {
            album.Transaction = transaction;
            album.AddParameter("$album_id", albumId);
            deleted = await album.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deleted > 0;
    }

    /// <summary>
    /// Takes items out of an album in one transaction; the items themselves stay in the library. A Live Photo is one
    /// item: naming its photo or its movie removes the membership (held by the photo), and any membership left on the
    /// movie from before pairing goes with it. Returns how many items were in the album and were removed.
    /// </summary>
    public async Task<int> RemoveAssetsAsync(string albumId, IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(albumId))
        {
            throw new ArgumentException("Album id is required.", nameof(albumId));
        }

        ArgumentNullException.ThrowIfNull(assetIds);
        var ids = assetIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return 0;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var removeItem = connection.CreateCommand(
            $$"""
            DELETE FROM album_assets
            WHERE album_id = $album_id AND asset_id = {{LogicalAssetSql.LogicalId("$asset_id")}};
            """);
        removeItem.Transaction = transaction;
        removeItem.Parameters.AddWithValue("$album_id", albumId);
        var assetParameter = removeItem.Parameters.AddWithValue("$asset_id", "");
        await using var removeMotion = connection.CreateCommand(
            $$"""
            DELETE FROM album_assets
            WHERE album_id = $album_id
              AND asset_id IN (
                  SELECT lp.motion_asset_id FROM live_photos lp
                  WHERE lp.still_asset_id = {{LogicalAssetSql.LogicalId("$asset_id")}}
                    AND lp.status = 'Complete'
                    AND lp.motion_asset_id IS NOT NULL);
            """);
        removeMotion.Transaction = transaction;
        removeMotion.Parameters.AddWithValue("$album_id", albumId);
        var motionAssetParameter = removeMotion.Parameters.AddWithValue("$asset_id", "");

        var removed = 0;
        foreach (var id in ids)
        {
            assetParameter.Value = id;
            removed += await removeItem.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            motionAssetParameter.Value = id;
            await removeMotion.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (removed > 0)
        {
            await using var update = connection.CreateCommand(
                "UPDATE albums SET updated_at_utc = $updated_at_utc WHERE id = $album_id;");
            update.Transaction = transaction;
            update.AddParameter("$updated_at_utc", DateTimeOffset.UtcNow);
            update.AddParameter("$album_id", albumId);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return removed;
    }

    private static string NormalizeName(string name)
    {
        var normalized = name?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new ArgumentException("Album name cannot be empty.", nameof(name));
        }

        return normalized.Length <= 80 ? normalized : normalized[..80];
    }
}

/// <summary>Another album already uses this name (album names are compared ignoring case).</summary>
public sealed class AlbumNameTakenException : InvalidOperationException
{
    public AlbumNameTakenException(string name)
        : base(PearlText.Format(Strings.AlbumRename_NameTaken, name))
    {
        Name = name;
    }

    public string Name { get; }
}
