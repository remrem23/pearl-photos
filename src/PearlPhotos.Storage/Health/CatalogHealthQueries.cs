using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed record RootHealthRow(
    string Id,
    string DisplayName,
    string RootPath,
    LibraryFolderKind Kind,
    LibraryFolderAvailability StoredAvailability,
    int PresentAssets,
    int MissingAssets,
    int FileCount,
    DateTimeOffset? LastReconciledAtUtc);

public sealed record ManagedOriginalRow(string AssetId, string LibraryPath, string? RootPath, string? RelativePath, string? Sha256, long FileSize);

public sealed record ThumbnailFileRow(string AssetId, string? SmallPath, string? MediumPath);

public sealed record JobHealthCounts(int Running, int Failed, int PendingMetadata, int RetiredStillOpen, int MissingMetadata, int StaleRunning = 0);

public sealed record LivePhotoHealthCounts(
    int Complete,
    int CompleteWithMissingStillRow,
    int CompleteWithMissingMotionRow,
    int CompleteWithStillFileMissing,
    int CompleteWithMotionFileMissing,
    int StillOnly,
    int MotionOnly,
    int ComponentInSeveralPairs,
    int TrashStateMismatch);

public sealed record TrashHealthCounts(int Items, int RecordsWithoutAsset, int DeletedAssetsWithoutRecord, int PermanentlyDeletedStillListed);

/// <summary>
/// Background work right now: grid thumbnails (photos in the grid; the movie of a Live Photo has none of its own) and
/// photo details (every present item), plus what failed. <c>Ready + Waiting + Failed</c> is the number of thumbnails the
/// library needs; files Pearl cannot make a thumbnail for (unsupported) are not counted.
/// </summary>
/// <param name="InUnavailableFolders">
/// T185: items left out only because their folder can't be reached now (a drive taken away): not damaged files, so not
/// in <see cref="ThumbnailsFailed"/> or <see cref="JobsFailed"/>; said apart, "N items in a folder that is not available".
/// </param>
public sealed record BackgroundWorkCounts(
    int ThumbnailsReady,
    int ThumbnailsWaiting,
    int ThumbnailsFailed,
    int DetailsTotal,
    int DetailsWaiting,
    int JobsFailed,
    int InUnavailableFolders = 0)
{
    public static BackgroundWorkCounts None { get; } = new(0, 0, 0, 0, 0, 0);

    public int ThumbnailsTotal => ThumbnailsReady + ThumbnailsWaiting + ThumbnailsFailed;

    /// <summary>Thumbnails no longer waiting: made, or left out after an error. The one count shown everywhere (T53).</summary>
    public int ThumbnailsProcessed => ThumbnailsReady + ThumbnailsFailed;

    public int DetailsRead => Math.Max(0, DetailsTotal - DetailsWaiting);

    public bool IsWorking => ThumbnailsWaiting > 0 || DetailsWaiting > 0;

    public int Failed => ThumbnailsFailed + JobsFailed;
}

/// <summary>Read-only catalog queries behind Library Health, plus the few catalog-only safe repairs.</summary>
public sealed class CatalogHealthQueries : SqliteRepositoryBase
{
    public CatalogHealthQueries(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task<IReadOnlyList<RootHealthRow>> ListRootsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        // T198: a record the person removed through Pearl (PersonRemoval) is neither present nor missing.
        await using var command = connection.CreateCommand(
            $"""
            SELECT lf.id, lf.display_name, lf.root_path, lf.kind, lf.availability, lf.file_count, lf.last_reconciled_at_utc,
                   (SELECT COUNT(*) FROM assets a WHERE a.storage_folder_id = lf.id AND a.source_state <> 'Missing' AND a.deleted_permanently_at_utc IS NULL),
                   (SELECT COUNT(*) FROM assets a WHERE a.storage_folder_id = lf.id AND a.source_state = 'Missing' AND a.deleted_permanently_at_utc IS NULL AND {PersonRemoval.MayBeMissing("a")})
            FROM library_folders lf
            WHERE lf.is_active = 1
            ORDER BY lf.display_name;
            """);
        var rows = new List<RootHealthRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new RootHealthRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                Enum.TryParse<LibraryFolderKind>(reader.GetString(3), out var kind) ? kind : LibraryFolderKind.UserMedia,
                Enum.TryParse<LibraryFolderAvailability>(reader.GetString(4), out var availability) ? availability : LibraryFolderAvailability.Unknown,
                reader.GetInt32(7),
                reader.GetInt32(8),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : SqliteValue.ParseDate(reader.GetString(6))));
        }

        return rows;
    }

    /// <summary>
    /// Originals Pearl itself manages (copied into Originals); files in library folders are the user's. T198: not those in
    /// Pearl Trash (the person removed them; a Trash item without its file is told of under Trash, never as missing).
    /// </summary>
    public async Task<IReadOnlyList<ManagedOriginalRow>> ListManagedOriginalsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT a.id, a.library_path, lf.root_path, a.relative_path_within_folder,
                   (SELECT h.hash_value FROM asset_hashes h WHERE h.asset_id = a.id AND h.hash_type = 'SHA256' LIMIT 1),
                   a.file_size
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE (lf.kind IS NULL OR lf.kind = 'InternalOriginals') AND a.deleted_permanently_at_utc IS NULL AND a.is_deleted = 0;
            """);
        var rows = new List<ManagedOriginalRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new ManagedOriginalRow(
                reader.GetString(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt64(5)));
        }

        return rows;
    }

    /// <summary>Where the files of items without photo details are (at most <paramref name="limit"/>), to see which exist.</summary>
    public async Task<IReadOnlyList<ManagedOriginalRow>> ListMissingMetadataFilesAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT a.id, a.library_path, lf.root_path, a.relative_path_within_folder, NULL, a.file_size
            FROM ({MissingMetadataSql("a.id")} LIMIT $limit) m
            JOIN assets a ON a.id = m.id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id;
            """);
        command.AddParameter("$limit", limit);
        var rows = new List<ManagedOriginalRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new ManagedOriginalRow(
                reader.GetString(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                null,
                reader.GetInt64(5)));
        }

        return rows;
    }

    public async Task<int> CountThumbnailsInStateAsync(string state, CancellationToken cancellationToken = default)
        => await ScalarAsync("SELECT COUNT(*) FROM thumbnail_status WHERE small_status = $state OR medium_status = $state;", cancellationToken, ("$state", state)).ConfigureAwait(false);

    /// <summary>Completed thumbnails (a random sample when <paramref name="sample"/> is set).</summary>
    public async Task<IReadOnlyList<ThumbnailFileRow>> ListCompletedThumbnailsAsync(int? sample, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT asset_id,
                   CASE WHEN small_status = 'Completed' THEN small_path END,
                   CASE WHEN medium_status = 'Completed' THEN medium_path END
            FROM thumbnail_status
            WHERE small_status = 'Completed' OR medium_status = 'Completed'
            {(sample is null ? "" : "ORDER BY RANDOM() LIMIT $sample")};
            """);
        if (sample is { } limit)
        {
            command.AddParameter("$sample", limit);
        }

        var rows = new List<ThumbnailFileRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new ThumbnailFileRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return rows;
    }

    public async Task<HashSet<string>> ListReferencedThumbnailPathsAsync(CancellationToken cancellationToken = default)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in await ListCompletedThumbnailsAsync(null, cancellationToken).ConfigureAwait(false))
        {
            if (row.SmallPath is not null)
            {
                paths.Add(row.SmallPath.Replace('\\', '/'));
            }

            if (row.MediumPath is not null)
            {
                paths.Add(row.MediumPath.Replace('\\', '/'));
            }
        }

        // Rows still in progress may point at files that are being replaced; keep those too.
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT small_path, medium_path FROM thumbnail_status WHERE small_status <> 'Completed' OR medium_status <> 'Completed';");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            for (var index = 0; index < 2; index++)
            {
                if (!reader.IsDBNull(index))
                {
                    paths.Add(reader.GetString(index).Replace('\\', '/'));
                }
            }
        }

        return paths;
    }

    /// <summary>Sends thumbnails back to the queue (missing or damaged file, or a dead "Running" state).</summary>
    public async Task<int> RequeueThumbnailsAsync(IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
    {
        if (assetIds.Count == 0)
        {
            return 0;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE thumbnail_status
            SET small_status = 'Pending', medium_status = 'Pending', small_attempts = 0, medium_attempts = 0,
                small_error = NULL, medium_error = NULL, updated_at_utc = $now
            WHERE asset_id = $id;
            """,
            transaction);
        var changed = 0;
        foreach (var id in assetIds)
        {
            command.Parameters.Clear();
            command.AddParameter("$id", id);
            command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
            changed += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed;
    }

    /// <summary>A job running longer than this without an update is treated as interrupted by a health repair.</summary>
    public static readonly TimeSpan StaleRunningJobAge = TimeSpan.FromMinutes(10);

    private const string LegacyThumbnailJobTypes = "('GenerateSmallThumbnail', 'GenerateMediumThumbnail')";

    /// <summary>
    /// T125: the files whose details could not be read or stored, newest first: the file's name and the job's last error.
    /// </summary>
    public async Task<IReadOnlyList<(string FileName, string Reason)>> ListFailedDetailsAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT COALESCE(a.original_filename, j.asset_id, '?'), COALESCE(j.last_error, '')
            FROM jobs j
            LEFT JOIN assets a ON a.id = j.asset_id
            WHERE j.job_type = 'ExtractMetadata' AND j.status = 'Failed'
              AND (a.id IS NULL OR (a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL))
            ORDER BY j.updated_at_utc DESC
            LIMIT $limit;
            """);
        command.AddParameter("$limit", limit);
        var rows = new List<(string, string)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }

    public async Task<JobHealthCounts> CountJobsAsync(CancellationToken cancellationToken = default)
        => new(
            await ScalarAsync($"SELECT COUNT(*) FROM jobs WHERE status = 'Running' AND job_type NOT IN {LegacyThumbnailJobTypes};", cancellationToken).ConfigureAwait(false),
            await ScalarAsync("SELECT COUNT(*) FROM jobs WHERE status = 'Failed';", cancellationToken).ConfigureAwait(false),
            await ScalarAsync("SELECT COUNT(*) FROM jobs WHERE job_type = 'ExtractMetadata' AND status IN ('Pending', 'Retrying');", cancellationToken).ConfigureAwait(false),
            await ScalarAsync($"SELECT COUNT(*) FROM jobs WHERE job_type IN {LegacyThumbnailJobTypes} AND status IN ('Pending', 'Running', 'Retrying', 'Failed');", cancellationToken).ConfigureAwait(false),
            await ScalarAsync(MissingMetadataSql("COUNT(*)"), cancellationToken).ConfigureAwait(false),
            await ScalarAsync(
                $"SELECT COUNT(*) FROM jobs WHERE status = 'Running' AND job_type NOT IN {LegacyThumbnailJobTypes} AND updated_at_utc < $stale_before;",
                cancellationToken,
                ("$stale_before", SqliteValue.ToUtcString(DateTimeOffset.UtcNow - StaleRunningJobAge))).ConfigureAwait(false));

    /// <summary>
    /// Jobs left "Running" by a process that no longer exists go back to Pending (attempts are kept, so retries stay
    /// bounded). With <paramref name="olderThan"/> only jobs without an update for that long are reset, so work the app
    /// is doing right now is left alone. Legacy thumbnail jobs are never requeued: any still open are retired again.
    /// </summary>
    public async Task<int> ResetRunningJobsAsync(TimeSpan? olderThan = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        await using (var retire = connection.CreateCommand(
            $"""
            UPDATE jobs SET status = 'Cancelled', last_error = $reason, updated_at_utc = $now
            WHERE job_type IN {LegacyThumbnailJobTypes} AND status IN ('Pending', 'Running', 'Retrying', 'Failed');
            """,
            transaction))
        {
            retire.AddParameter("$reason", Migration011RetireThumbnailJobs.RetiredReason);
            retire.AddParameter("$now", SqliteValue.ToUtcString(now));
            await retire.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var reset = connection.CreateCommand(
            $"""
            UPDATE jobs SET status = 'Pending', updated_at_utc = $now
            WHERE status = 'Running' AND job_type NOT IN {LegacyThumbnailJobTypes} AND updated_at_utc < $stale_before;
            """,
            transaction);
        reset.AddParameter("$now", SqliteValue.ToUtcString(now));
        reset.AddParameter("$stale_before", SqliteValue.ToUtcString(olderThan is { } age ? now - age : DateTimeOffset.MaxValue));
        var changed = await reset.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return changed;
    }

    /// <summary>Queues metadata for present assets that have none and no job, at most <paramref name="limit"/> per call.</summary>
    public async Task<int> QueueMissingMetadataAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, last_error, created_at_utc, updated_at_utc)
            SELECT lower(hex(randomblob(16))), 'ExtractMetadata', a.id, 'Pending', 0, 0, NULL, $now, $now
            FROM ({MissingMetadataSql("a.id")} LIMIT $limit) a;
            """);
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        command.AddParameter("$limit", limit);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<LivePhotoHealthCounts> CountLivePhotoIssuesAsync(CancellationToken cancellationToken = default)
        => new(
            await ScalarAsync("SELECT COUNT(*) FROM live_photos WHERE status = 'Complete';", cancellationToken).ConfigureAwait(false),
            await ScalarAsync("SELECT COUNT(*) FROM live_photos lp WHERE lp.status = 'Complete' AND NOT EXISTS (SELECT 1 FROM assets a WHERE a.id = lp.still_asset_id);", cancellationToken).ConfigureAwait(false),
            await ScalarAsync("SELECT COUNT(*) FROM live_photos lp WHERE lp.status = 'Complete' AND NOT EXISTS (SELECT 1 FROM assets a WHERE a.id = lp.motion_asset_id);", cancellationToken).ConfigureAwait(false),
            await ScalarAsync($"SELECT COUNT(*) FROM live_photos lp JOIN assets a ON a.id = lp.still_asset_id WHERE lp.status = 'Complete' AND a.source_state = 'Missing' AND {PersonRemoval.MayBeMissing("a")};", cancellationToken).ConfigureAwait(false),
            await ScalarAsync($"SELECT COUNT(*) FROM live_photos lp JOIN assets a ON a.id = lp.motion_asset_id WHERE lp.status = 'Complete' AND a.source_state = 'Missing' AND {PersonRemoval.MayBeMissing("a")};", cancellationToken).ConfigureAwait(false),
            await ScalarAsync("SELECT COUNT(*) FROM live_photos WHERE status = 'IncompleteStillOnly';", cancellationToken).ConfigureAwait(false),
            await ScalarAsync("SELECT COUNT(*) FROM live_photos WHERE status = 'IncompleteMotionOnly';", cancellationToken).ConfigureAwait(false),
            await ScalarAsync(
                """
                SELECT COUNT(*) FROM (
                    SELECT component FROM (
                        SELECT still_asset_id AS component FROM live_photos WHERE status = 'Complete' AND still_asset_id IS NOT NULL
                        UNION ALL
                        SELECT motion_asset_id FROM live_photos WHERE status = 'Complete' AND motion_asset_id IS NOT NULL)
                    GROUP BY component HAVING COUNT(*) > 1);
                """,
                cancellationToken).ConfigureAwait(false),
            await ScalarAsync(
                """
                SELECT COUNT(*) FROM live_photos lp
                JOIN assets s ON s.id = lp.still_asset_id
                JOIN assets m ON m.id = lp.motion_asset_id
                WHERE lp.status = 'Complete' AND s.is_deleted <> m.is_deleted;
                """,
                cancellationToken).ConfigureAwait(false));

    public async Task<TrashHealthCounts> CountTrashIssuesAsync(CancellationToken cancellationToken = default)
        => new(
            await ScalarAsync("SELECT COUNT(*) FROM trash_items;", cancellationToken).ConfigureAwait(false),
            await ScalarAsync("SELECT COUNT(*) FROM trash_items t WHERE NOT EXISTS (SELECT 1 FROM assets a WHERE a.id = t.asset_id);", cancellationToken).ConfigureAwait(false),
            await ScalarAsync("SELECT COUNT(*) FROM assets a WHERE a.is_deleted = 1 AND a.deleted_permanently_at_utc IS NULL AND NOT EXISTS (SELECT 1 FROM trash_items t WHERE t.asset_id = a.id);", cancellationToken).ConfigureAwait(false),
            await ScalarAsync("SELECT COUNT(*) FROM trash_items t JOIN assets a ON a.id = t.asset_id WHERE a.deleted_permanently_at_utc IS NOT NULL;", cancellationToken).ConfigureAwait(false));

    /// <summary>Removes Trash rows that point at no asset at all (catalog rows only; no file is involved).</summary>
    public async Task<int> RemoveOrphanTrashRecordsAsync(CancellationToken cancellationToken = default)
        => await ExecuteAsync("DELETE FROM trash_items WHERE NOT EXISTS (SELECT 1 FROM assets a WHERE a.id = trash_items.asset_id);", cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<(string AssetId, string? LibraryPath, string? RootPath, string? RelativePath)>> ListTrashedAssetsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT a.id, a.library_path, lf.root_path, a.relative_path_within_folder
            FROM trash_items t JOIN assets a ON a.id = t.asset_id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.deleted_permanently_at_utc IS NULL;
            """);
        var rows = new List<(string, string?, string?, string?)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return rows;
    }

    /// <summary>The newest diagnostic event with this code (time and message), or null.</summary>
    public async Task<(DateTimeOffset At, string Message)?> GetLatestEventAsync(string eventCode, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            "SELECT created_at_utc, message FROM diagnostic_events WHERE event_code = $code ORDER BY created_at_utc DESC LIMIT 1;");
        command.AddParameter("$code", eventCode);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (SqliteValue.ParseDate(reader.GetString(0)), reader.GetString(1))
            : null;
    }

    public async Task<BackgroundWorkCounts> CountBackgroundWorkAsync(CancellationToken cancellationToken = default)
    {
        int ready = 0, waiting = 0, failed = 0;
        // T185: what failed in a folder that can't be reached now is counted apart (not a damaged file).
        const string Away = "EXISTS (SELECT 1 FROM library_folders lf_away WHERE lf_away.id = {0}.storage_folder_id AND lf_away.availability = 'Unavailable')";
        var assetAway = string.Format(System.Globalization.CultureInfo.InvariantCulture, Away, "a");
        await using (var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        await using (var command = connection.CreateCommand(
            $"""
            SELECT t.small_status, COUNT(*)
            FROM thumbnail_status t
            JOIN assets a ON a.id = t.asset_id
            WHERE a.is_deleted = 0 AND a.source_state <> 'Missing' AND a.deleted_permanently_at_utc IS NULL
              AND {LogicalAssetSql.IsVisible("a")} AND {LibraryFolderSql.InActiveFolder("a")}
              AND NOT (t.small_status = 'Failed' AND {assetAway})
            GROUP BY t.small_status;
            """))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var count = reader.GetInt32(1);
                switch (reader.GetString(0))
                {
                    case "Completed": ready += count; break;
                    case "Pending" or "Running": waiting += count; break;
                    case "Failed": failed += count; break;
                }
            }
        }

        return new BackgroundWorkCounts(
            ready,
            waiting,
            failed,
            // T126: only folders in the library now.
            await ScalarAsync($"SELECT COUNT(*) FROM assets a WHERE a.is_deleted = 0 AND a.source_state <> 'Missing' AND a.deleted_permanently_at_utc IS NULL AND {LibraryFolderSql.InActiveFolder("a")};", cancellationToken).ConfigureAwait(false),
            await ScalarAsync(
                $"""
                SELECT COUNT(*) FROM jobs j JOIN assets a ON a.id = j.asset_id
                WHERE j.job_type = 'ExtractMetadata' AND j.status IN ('Pending', 'Retrying', 'Running')
                  AND a.is_deleted = 0 AND a.source_state <> 'Missing' AND a.deleted_permanently_at_utc IS NULL
                  AND {LibraryFolderSql.InActiveFolder("a")};
                """,
                cancellationToken).ConfigureAwait(false),
            await ScalarAsync(
                $"""
                SELECT COUNT(*) FROM jobs j WHERE j.status = 'Failed' AND j.job_type NOT IN {LegacyThumbnailJobTypes}
                  AND NOT EXISTS (SELECT 1 FROM assets a WHERE a.id = j.asset_id AND {assetAway});
                """,
                cancellationToken).ConfigureAwait(false),
            await ScalarAsync(
                $"""
                SELECT COUNT(*) FROM assets a
                WHERE a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL AND {LibraryFolderSql.InActiveFolder("a")} AND {assetAway}
                  AND ((a.source_state <> 'Missing' AND {LogicalAssetSql.IsVisible("a")}
                        AND EXISTS (SELECT 1 FROM thumbnail_status t WHERE t.asset_id = a.id AND t.small_status = 'Failed'))
                       OR EXISTS (SELECT 1 FROM jobs j WHERE j.asset_id = a.id AND j.status = 'Failed' AND j.job_type NOT IN {LegacyThumbnailJobTypes}));
                """,
                cancellationToken).ConfigureAwait(false));
    }

    public async Task<int> CountAsync(string table, CancellationToken cancellationToken = default)
        => table is "assets" or "albums" or "album_assets" or "live_photos" or "import_sessions" or "library_folders"
            ? await ScalarAsync($"SELECT COUNT(*) FROM {table};", cancellationToken).ConfigureAwait(false)
            : throw new ArgumentOutOfRangeException(nameof(table));

    public async Task<string?> Sha256OfAsync(string assetId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT hash_value FROM asset_hashes WHERE asset_id = $id AND hash_type = 'SHA256' LIMIT 1;");
        command.AddParameter("$id", assetId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    public async Task<int> ScalarAsync(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(sql);
        foreach (var (name, value) in parameters)
        {
            command.AddParameter(name, value);
        }

        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(sql);
        if (sql.Contains("$now", StringComparison.Ordinal))
        {
            command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        }

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string MissingMetadataSql(string select)
        => $"""
            SELECT {select} FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL AND a.source_state <> 'Missing'
              AND (lf.id IS NULL OR (lf.is_active = 1 AND lf.availability <> 'Unavailable'))
              AND NOT EXISTS (SELECT 1 FROM asset_metadata m WHERE m.asset_id = a.id)
              AND NOT EXISTS (SELECT 1 FROM jobs j WHERE j.asset_id = a.id AND j.job_type = 'ExtractMetadata')
            """;
}
