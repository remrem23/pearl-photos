using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>A visible photo or video of the library with what the similar-photos search needs, and its stored fingerprint.</summary>
public sealed record SimilarSourceRow(
    string AssetId,
    string MediaType,
    string Extension,
    string OriginalFilename,
    DateTimeOffset? TakenUtc,
    DateTimeOffset DisplayUtc,
    string? CameraMake,
    string? CameraModel,
    int? Width,
    int? Height,
    string? Sha256,
    string? SmallStatus,
    string? SmallPath,
    string? ThumbnailKey,
    SimilarStoredFingerprint? Stored);

/// <summary>What is kept of a photo's fingerprint: the hashes, or why it takes no part.</summary>
public sealed record SimilarStoredFingerprint(string Algorithm, ulong? DHash, ulong? PHash, string? Excluded, string? ThumbnailKey);

/// <summary>One fingerprint (or exclusion) to save.</summary>
public sealed record SimilarFingerprintWrite(string AssetId, string Algorithm, ulong? DHash, ulong? PHash, string? Excluded, string? ThumbnailKey);

/// <summary>A month's portion as it was finished.</summary>
public sealed record SimilarMonthReview(string MonthKey, DateTimeOffset ReviewedAtUtc, int Kept, int Trashed, IReadOnlySet<string> GroupIds);

/// <summary>A frame's facts for the screen.</summary>
public sealed record SimilarFrameRow(
    string AssetId,
    DateTimeOffset? TakenUtc,
    long FileSize,
    int? Width,
    int? Height,
    string Extension,
    string? Format,
    string OriginalFilename,
    string? SourceFolder,
    string? CameraMake,
    string? CameraModel,
    bool IsFavorite,
    IReadOnlyList<string> AlbumNames,
    bool IsLivePhoto,
    string? SmallPath);

/// <summary>
/// T158: the catalog side of "Similar photos" (schema v23). Reads the library's visible photos, keeps their fingerprints,
/// the person's "these are different" and "remove this frame" (as pairs kept apart) and the months gone through. Never
/// touches a file.
/// </summary>
public sealed class SimilarPhotoStore : SqliteRepositoryBase
{
    public SimilarPhotoStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <summary>Every visible photo and video (as Duplicates take them: not in Trash, present, a Live Photo's movie left out).</summary>
    public async Task<IReadOnlyList<SimilarSourceRow>> ListSourcesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT a.id, a.media_type, a.extension, a.original_filename, a.taken_at_utc, {LogicalAssetSql.DisplayDate("a")} AS display_date,
                   am.camera_make, am.camera_model, a.width, a.height,
                   (SELECT h.hash_value FROM asset_hashes h WHERE h.asset_id = a.id AND {DuplicateHashSql.IsCurrent("h", "a")} LIMIT 1) AS sha256,
                   ts.small_status, ts.small_path, COALESCE(ts.small_fingerprint, ts.small_path) AS thumbnail_key,
                   sf.algorithm, sf.dhash, sf.phash, sf.excluded, sf.thumbnail_key AS stored_key
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN asset_metadata am ON am.asset_id = a.id
            LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
            LEFT JOIN similar_fingerprints sf ON sf.asset_id = a.id
            WHERE {DuplicateHashSql.IsGroupMember("a", "lf")};
            """);
        var rows = new List<SimilarSourceRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var stored = reader.IsDBNull(14)
                ? null
                : new SimilarStoredFingerprint(
                    reader.GetString(14),
                    reader.IsDBNull(15) ? null : unchecked((ulong)reader.GetInt64(15)),
                    reader.IsDBNull(16) ? null : unchecked((ulong)reader.GetInt64(16)),
                    reader.IsDBNull(17) ? null : reader.GetString(17),
                    reader.IsDBNull(18) ? null : reader.GetString(18));
            rows.Add(new SimilarSourceRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : SqliteValue.ParseDate(reader.GetString(4)),
                SqliteValue.ParseDate(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetInt32(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.IsDBNull(13) ? null : reader.GetString(13),
                stored));
        }

        return rows;
    }

    public async Task SaveFingerprintsAsync(IReadOnlyCollection<SimilarFingerprintWrite> rows, CancellationToken cancellationToken = default)
    {
        if (rows.Count == 0)
        {
            return;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO similar_fingerprints (asset_id, algorithm, dhash, phash, excluded, thumbnail_key, computed_at_utc)
            VALUES ($id, $algorithm, $dhash, $phash, $excluded, $key, $now)
            ON CONFLICT(asset_id) DO UPDATE SET
                algorithm = excluded.algorithm, dhash = excluded.dhash, phash = excluded.phash, excluded = excluded.excluded,
                thumbnail_key = excluded.thumbnail_key, computed_at_utc = excluded.computed_at_utc;
            """,
            transaction);
        var id = command.AddParameter("$id", "");
        var algorithm = command.AddParameter("$algorithm", "");
        var dhash = command.AddParameter("$dhash", null);
        var phash = command.AddParameter("$phash", null);
        var excluded = command.AddParameter("$excluded", null);
        var key = command.AddParameter("$key", null);
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        foreach (var row in rows)
        {
            id.Value = row.AssetId;
            algorithm.Value = row.Algorithm;
            dhash.Value = row.DHash is { } d ? unchecked((long)d) : DBNull.Value;
            phash.Value = row.PHash is { } p ? unchecked((long)p) : DBNull.Value;
            excluded.Value = (object?)row.Excluded ?? DBNull.Value;
            key.Value = (object?)row.ThumbnailKey ?? DBNull.Value;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    // Kept apart --------------------------------------------------------------------------------------------------------

    public async Task<string> AddDismissalAsync(SimilarDismissalKind kind, IReadOnlyList<string> assetIds, string? removedAssetId, CancellationToken cancellationToken = default)
    {
        var dismissalId = AssetId.New().Value;
        var pairs = kind == SimilarDismissalKind.FrameRemoved && removedAssetId is not null
            ? assetIds.Where(other => other != removedAssetId).Select(other => Pair(removedAssetId, other))
            : assetIds.SelectMany((a, index) => assetIds.Skip(index + 1).Select(b => Pair(a, b)));
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var insert = connection.CreateCommand(
                         "INSERT INTO similar_dismissals (id, kind, asset_ids, removed_asset_id, created_at_utc) VALUES ($id, $kind, $ids, $removed, $now);",
                         transaction))
        {
            insert.AddParameter("$id", dismissalId);
            insert.AddParameter("$kind", kind.ToString());
            insert.AddParameter("$ids", string.Join(',', assetIds));
            insert.AddParameter("$removed", removedAssetId);
            insert.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var pair = connection.CreateCommand(
                         "INSERT OR IGNORE INTO similar_kept_apart (asset_a, asset_b, dismissal_id) VALUES ($a, $b, $id);",
                         transaction))
        {
            var a = pair.AddParameter("$a", "");
            var b = pair.AddParameter("$b", "");
            pair.AddParameter("$id", dismissalId);
            foreach (var (first, second) in pairs.Distinct())
            {
                a.Value = first;
                b.Value = second;
                await pair.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return dismissalId;
    }

    public async Task<IReadOnlyList<SimilarDismissal>> ListDismissalsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "SELECT id, kind, asset_ids, removed_asset_id, created_at_utc FROM similar_dismissals ORDER BY created_at_utc DESC, id;");
        var list = new List<SimilarDismissal>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new SimilarDismissal(
                reader.GetString(0),
                Enum.TryParse<SimilarDismissalKind>(reader.GetString(1), out var kind) ? kind : SimilarDismissalKind.Different,
                reader.GetString(2).Split(',', StringSplitOptions.RemoveEmptyEntries),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                SqliteValue.ParseDate(reader.GetString(4))));
        }

        return list;
    }

    public async Task RemoveDismissalAsync(string dismissalId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var sql in new[] { "DELETE FROM similar_kept_apart WHERE dismissal_id = $id;", "DELETE FROM similar_dismissals WHERE id = $id;" })
        {
            await using var command = connection.CreateCommand(sql, transaction);
            command.AddParameter("$id", dismissalId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The pairs that never meet in a group again, each as "smaller id|larger id".</summary>
    public async Task<IReadOnlySet<string>> ListKeptApartAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT DISTINCT asset_a, asset_b FROM similar_kept_apart;");
        var set = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            set.Add(PairKey(reader.GetString(0), reader.GetString(1)));
        }

        return set;
    }

    public static string PairKey(string a, string b)
        => string.CompareOrdinal(a, b) <= 0 ? $"{a}|{b}" : $"{b}|{a}";

    private static (string, string) Pair(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);

    // Months gone through -------------------------------------------------------------------------------------------------

    public async Task MarkMonthReviewedAsync(string monthKey, int kept, int trashed, IEnumerable<string> groupIds, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO similar_months (month_key, reviewed_at_utc, kept, trashed, group_ids) VALUES ($month, $now, $kept, $trashed, $groups)
            ON CONFLICT(month_key) DO UPDATE SET reviewed_at_utc = excluded.reviewed_at_utc, kept = similar_months.kept + excluded.kept,
                trashed = similar_months.trashed + excluded.trashed, group_ids = excluded.group_ids;
            """);
        command.AddParameter("$month", monthKey);
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        command.AddParameter("$kept", Math.Max(0, kept));
        command.AddParameter("$trashed", Math.Max(0, trashed));
        command.AddParameter("$groups", string.Join(',', groupIds));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>T163: the month is not gone through any more; its counts go with its mark.</summary>
    public async Task UnmarkMonthReviewedAsync(string monthKey, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("DELETE FROM similar_months WHERE month_key = $month;");
        command.AddParameter("$month", monthKey);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, SimilarMonthReview>> ListMonthReviewsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT month_key, reviewed_at_utc, kept, trashed, group_ids FROM similar_months;");
        var map = new Dictionary<string, SimilarMonthReview>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            map[reader.GetString(0)] = new SimilarMonthReview(
                reader.GetString(0),
                SqliteValue.ParseDate(reader.GetString(1)),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetString(4).Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal));
        }

        return map;
    }

    // Frames for the screen -------------------------------------------------------------------------------------------

    public async Task<IReadOnlyDictionary<string, SimilarFrameRow>> ListFramesAsync(IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
    {
        var map = new Dictionary<string, SimilarFrameRow>(StringComparer.Ordinal);
        if (assetIds.Count == 0)
        {
            return map;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var chunk in assetIds.Distinct(StringComparer.Ordinal).Chunk(400))
        {
            var names = chunk.Select((_, index) => $"$id{index.ToString(CultureInfo.InvariantCulture)}").ToList();
            await using var command = connection.CreateCommand(
                $"""
                SELECT a.id, a.taken_at_utc, a.file_size, a.width, a.height, a.extension, am.format, a.original_filename,
                       CASE WHEN lf.kind IS NOT NULL AND lf.kind <> 'InternalOriginals' THEN lf.root_path END AS folder_root,
                       a.relative_path_within_folder,
                       (SELECT COALESCE(s.source_name, s.source_path, s.source_type)
                        FROM import_session_items isi JOIN import_sessions s ON s.id = isi.session_id
                        WHERE isi.asset_id = a.id AND isi.status = 'Imported' ORDER BY isi.id LIMIT 1) AS import_source,
                       am.camera_make, am.camera_model, a.is_favorite,
                       (SELECT group_concat(al.name, char(31)) FROM album_assets aa JOIN albums al ON al.id = aa.album_id WHERE aa.asset_id = a.id) AS albums,
                       EXISTS (SELECT 1 FROM live_photos lp WHERE lp.still_asset_id = a.id AND lp.status = 'Complete') AS is_live,
                       CASE WHEN ts.small_status = 'Completed' THEN ts.small_path END AS small_path
                FROM assets a
                LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
                LEFT JOIN asset_metadata am ON am.asset_id = a.id
                LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
                WHERE a.id IN ({string.Join(", ", names)});
                """);
            for (var index = 0; index < chunk.Length; index++)
            {
                command.AddParameter(names[index], chunk[index]);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string? folder = null;
                if (!reader.IsDBNull(8))
                {
                    var relative = reader.IsDBNull(9) ? "" : Path.GetDirectoryName(reader.GetString(9)) ?? "";
                    folder = relative.Length == 0 ? reader.GetString(8) : Path.Combine(reader.GetString(8), relative);
                }
                else if (!reader.IsDBNull(10))
                {
                    folder = reader.GetString(10);
                }

                map[reader.GetString(0)] = new SimilarFrameRow(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : SqliteValue.ParseDate(reader.GetString(1)),
                    reader.GetInt64(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.GetString(7),
                    folder,
                    reader.IsDBNull(11) ? null : reader.GetString(11),
                    reader.IsDBNull(12) ? null : reader.GetString(12),
                    reader.GetInt32(13) != 0,
                    reader.IsDBNull(14) ? [] : reader.GetString(14).Split('\u001f', StringSplitOptions.RemoveEmptyEntries),
                    reader.GetInt32(15) != 0,
                    reader.IsDBNull(16) ? null : reader.GetString(16));
            }
        }

        return map;
    }
}
