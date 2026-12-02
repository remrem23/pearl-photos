using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public enum ThumbnailVariant
{
    Small,
    Medium
}

public sealed record ThumbnailState(
    string AssetId,
    ThumbnailVariant Variant,
    ThumbnailStatus Status,
    string? RelativePath,
    string? Fingerprint,
    int Attempts,
    string? ErrorCategory,
    int CacheVersion);

public sealed record ThumbnailStateCounts(int Pending, int Processing, int Ready, int Failed, int Unsupported)
{
    public int Total => Pending + Processing + Ready + Failed + Unsupported;
}

/// <summary>
/// Persistent per-asset thumbnail state. Every row ends in Completed, Failed or Unsupported; rows found in
/// Running at startup were interrupted and go back to Pending. Writes are Pearl cache bookkeeping only.
/// </summary>
public sealed class ThumbnailStateStore : SqliteRepositoryBase
{
    public ThumbnailStateStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <summary>
    /// Returns rows stuck in Running (interrupted by a crash or shutdown) to Pending, and gives a new attempt to
    /// thumbnails that were marked failed after an error that was not decoding (T87). Those carry no fingerprint: a
    /// real decode failure is always stored with the fingerprint of the file that failed, so it is left alone.
    /// </summary>
    public async Task<int> RecoverInterruptedAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE thumbnail_status
            SET small_status = CASE WHEN small_status = 'Running' THEN 'Pending' ELSE small_status END,
                medium_status = CASE WHEN medium_status = 'Running' THEN 'Pending' ELSE medium_status END
            WHERE small_status = 'Running' OR medium_status = 'Running';
            UPDATE thumbnail_status
            SET small_status = 'Pending', small_attempts = 0, small_error = NULL
            WHERE small_status = 'Failed' AND small_fingerprint IS NULL AND small_error IN ('DecodeFailed', 'Unexpected');
            UPDATE thumbnail_status
            SET medium_status = 'Pending', medium_attempts = 0, medium_error = NULL
            WHERE medium_status = 'Failed' AND medium_fingerprint IS NULL AND medium_error IN ('DecodeFailed', 'Unexpected');
            """);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ThumbnailState?> GetAsync(string assetId, ThumbnailVariant variant, CancellationToken cancellationToken = default)
    {
        var prefix = Prefix(variant);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
             SELECT {prefix}_status, {prefix}_path, {prefix}_fingerprint, {prefix}_attempts, {prefix}_error, cache_version
             FROM thumbnail_status
             WHERE asset_id = $asset_id;
             """);
        command.AddParameter("$asset_id", assetId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new ThumbnailState(
            assetId,
            variant,
            Enum.TryParse<ThumbnailStatus>(reader.GetString(0), out var status) ? status : ThumbnailStatus.Pending,
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetInt32(5));
    }

    /// <summary>Marks one attempt as started. The attempt counts even if the process dies mid-way.</summary>
    public async Task MarkProcessingAsync(string assetId, ThumbnailVariant variant, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var prefix = Prefix(variant);
        var stamp = SqliteValue.ToUtcString(now);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
             INSERT INTO thumbnail_status (asset_id, small_status, medium_status, large_status, updated_at_utc)
             VALUES ($asset_id, 'Pending', 'Pending', 'Pending', $now)
             ON CONFLICT(asset_id) DO NOTHING;
             UPDATE thumbnail_status
             SET {prefix}_status = 'Running',
                 {prefix}_attempts = {prefix}_attempts + 1,
                 {prefix}_attempted_at_utc = $now,
                 updated_at_utc = $now
             WHERE asset_id = $asset_id;
             """);
        command.AddParameter("$asset_id", assetId);
        command.AddParameter("$now", stamp);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Stores the outcome of one attempt. Pending means "try again later" and is only used below the
    /// attempt limit; callers pass Failed once the limit is reached, so no row can loop forever.
    /// </summary>
    public async Task CompleteAsync(
        string assetId,
        ThumbnailVariant variant,
        ThumbnailStatus status,
        string? relativePath,
        string? fingerprint,
        string? errorCategory,
        int cacheVersion,
        long? durationMs,
        CancellationToken cancellationToken = default)
    {
        var prefix = Prefix(variant);
        var stamp = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var update = connection.CreateCommand(
                         $"""
                          UPDATE thumbnail_status
                          SET {prefix}_status = $status,
                              {prefix}_path = $path,
                              {prefix}_fingerprint = $fingerprint,
                              {prefix}_error = $error,
                              cache_version = CASE WHEN $status = 'Completed' THEN $cache_version ELSE cache_version END,
                              updated_at_utc = $now
                          WHERE asset_id = $asset_id;
                          """,
                         transaction))
        {
            update.AddParameter("$asset_id", assetId);
            update.AddParameter("$status", status.ToString());
            update.AddParameter("$path", relativePath);
            update.AddParameter("$fingerprint", fingerprint);
            update.AddParameter("$error", errorCategory);
            update.AddParameter("$cache_version", cacheVersion);
            update.AddParameter("$now", stamp);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (durationMs is > 0)
        {
            await using var duration = connection.CreateCommand(
                "UPDATE assets SET duration_ms = $duration WHERE id = $asset_id AND (duration_ms IS NULL OR duration_ms = 0);",
                transaction);
            duration.AddParameter("$asset_id", assetId);
            duration.AddParameter("$duration", durationMs);
            await duration.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Manual "Try again": clears attempts and errors so the asset is generated again.</summary>
    public async Task ResetAsync(string assetId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE thumbnail_status
            SET small_status = CASE WHEN small_status = 'Completed' THEN small_status ELSE 'Pending' END,
                medium_status = CASE WHEN medium_status = 'Completed' THEN medium_status ELSE 'Pending' END,
                small_attempts = 0, medium_attempts = 0, small_error = NULL, medium_error = NULL,
                updated_at_utc = $now
            WHERE asset_id = $asset_id;
            """);
        command.AddParameter("$asset_id", assetId);
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// T106: assets whose name ends in one of <paramref name="extensions"/> (lower case, with the dot) and whose small or
    /// medium thumbnail is made, in a folder that is there: the movies whose thumbnail is checked once for the HEVC 4:2:2
    /// decoding fault.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListMadeThumbnailsAsync(IReadOnlyCollection<string> extensions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(extensions);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT t.asset_id
            FROM thumbnail_status t
            JOIN assets a ON a.id = t.asset_id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE (t.small_status = 'Completed' OR t.medium_status = 'Completed')
              AND a.is_deleted = 0
              AND a.source_state <> 'Missing'
              AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
              AND lower(a.extension) IN ({string.Join(", ", extensions.Select((_, index) => $"$e{index}"))});
            """);
        var position = 0;
        foreach (var extension in extensions)
        {
            command.AddParameter($"$e{position++}", extension);
        }

        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>
    /// Next small thumbnails to generate in the background, newest additions first. Assets whose last
    /// attempt was recent are skipped so a failing file cannot cause a retry storm. With
    /// <paramref name="currentCacheVersion"/> above 0, thumbnails rendered by an older renderer are included
    /// too: they keep showing until the new one replaces them, but they are no longer treated as valid.
    /// With <paramref name="skipPendingDetails"/>, photos still waiting for their details are left out: the import pass
    /// reads each of them once for its details and its thumbnail (T88), so the backlog does not read them a second time
    /// or take the disk from that pass.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListBacklogAsync(
        int limit,
        DateTimeOffset retryNotBeforeUtc,
        CancellationToken cancellationToken = default,
        int currentCacheVersion = 0,
        bool skipPendingDetails = false)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            SELECT t.asset_id
            FROM thumbnail_status t
            JOIN assets a ON a.id = t.asset_id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE (t.small_status = 'Pending'
                   OR ($current_version > 0 AND t.small_status = 'Completed' AND COALESCE(t.cache_version, 0) < $current_version))
              AND (t.small_attempts = 0 OR t.small_attempted_at_utc IS NULL OR t.small_attempted_at_utc < $retry_before)
              AND a.is_deleted = 0
              AND a.source_state <> 'Missing'
              AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
              -- The movie of a Live Photo is never shown as a tile; its photo provides the thumbnail.
              AND {{LogicalAssetSql.IsVisible("a")}}
              AND ($skip_pending_details = 0 OR NOT EXISTS (
                  SELECT 1 FROM jobs j
                  WHERE j.asset_id = a.id AND j.job_type = $metadata_job AND j.status IN ('Pending', 'Retrying')))
            ORDER BY a.imported_at_utc DESC, a.id DESC
            LIMIT $limit;
            """);
        command.AddParameter("$retry_before", SqliteValue.ToUtcString(retryNotBeforeUtc));
        command.AddParameter("$current_version", currentCacheVersion);
        command.AddParameter("$skip_pending_details", skipPendingDetails ? 1 : 0);
        command.AddParameter("$metadata_job", JobTypes.ExtractMetadata);
        command.AddParameter("$limit", limit);
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>
    /// Small thumbnails made from a photo's embedded preview (their fingerprint starts with
    /// <see cref="ProvisionalFingerprintPrefix"/>), to be made again from the full photo (T88). Empty while any photo still
    /// waits for its details: this is idle work and never takes the disk from an import.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListProvisionalAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            SELECT t.asset_id
            FROM thumbnail_status t
            JOIN assets a ON a.id = t.asset_id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE t.small_status = 'Completed'
              AND t.small_fingerprint LIKE '{{ProvisionalFingerprintPrefix}}%'
              AND a.is_deleted = 0
              AND a.source_state <> 'Missing'
              AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
              AND {{LogicalAssetSql.IsVisible("a")}}
              AND NOT EXISTS (SELECT 1 FROM jobs j WHERE j.job_type = $metadata_job AND j.status IN ('Pending', 'Retrying'))
            ORDER BY a.imported_at_utc DESC, a.id DESC
            LIMIT $limit;
            """);
        command.AddParameter("$metadata_job", JobTypes.ExtractMetadata);
        command.AddParameter("$limit", limit);
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>True while the asset waits for its details, so the import pass will still read it (T88).</summary>
    public async Task<bool> IsWaitingForDetailsAsync(string assetId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT EXISTS (
                SELECT 1 FROM jobs
                WHERE asset_id = $asset_id AND job_type = $metadata_job AND status IN ('Pending', 'Retrying'));
            """);
        command.AddParameter("$asset_id", assetId);
        command.AddParameter("$metadata_job", JobTypes.ExtractMetadata);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) != 0;
    }

    /// <summary>Starts the stored fingerprint of a thumbnail made from an embedded preview (T88).</summary>
    public const string ProvisionalFingerprintPrefix = "p";

    /// <summary>
    /// Assets whose <paramref name="variant"/> thumbnail is pending and was not attempted since
    /// <paramref name="retryNotBeforeUtc"/>. Used to drain thumbnails outside the desktop (CLI, tests); the desktop
    /// backlog uses <see cref="ListBacklogAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListPendingAsync(
        ThumbnailVariant variant,
        int limit,
        DateTimeOffset retryNotBeforeUtc,
        CancellationToken cancellationToken = default)
    {
        var prefix = Prefix(variant);
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            SELECT t.asset_id
            FROM thumbnail_status t
            JOIN assets a ON a.id = t.asset_id
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            WHERE t.{{prefix}}_status = 'Pending'
              AND (t.{{prefix}}_attempts = 0 OR t.{{prefix}}_attempted_at_utc IS NULL OR t.{{prefix}}_attempted_at_utc < $retry_before)
              AND a.is_deleted = 0
              AND a.source_state <> 'Missing'
              AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
              AND {{LogicalAssetSql.IsVisible("a")}}
            ORDER BY a.imported_at_utc DESC, a.id DESC
            LIMIT $limit;
            """);
        command.AddParameter("$retry_before", SqliteValue.ToUtcString(retryNotBeforeUtc));
        command.AddParameter("$limit", limit);
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    public async Task<ThumbnailStateCounts> CountSmallAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $$"""
            SELECT t.small_status, COUNT(*)
            FROM thumbnail_status t
            JOIN assets a ON a.id = t.asset_id
            WHERE a.is_deleted = 0 AND a.source_state <> 'Missing'
              AND {{LogicalAssetSql.IsVisible("a")}}
            GROUP BY t.small_status;
            """);
        int pending = 0, processing = 0, ready = 0, failed = 0, unsupported = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var count = reader.GetInt32(1);
            switch (reader.GetString(0))
            {
                case "Pending": pending += count; break;
                case "Running": processing += count; break;
                case "Completed": ready += count; break;
                case "Failed": failed += count; break;
                case "Unsupported": unsupported += count; break;
            }
        }

        return new ThumbnailStateCounts(pending, processing, ready, failed, unsupported);
    }

    private static string Prefix(ThumbnailVariant variant)
        => variant == ThumbnailVariant.Small ? "small" : "medium";
}
