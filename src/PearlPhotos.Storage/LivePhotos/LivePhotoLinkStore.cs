using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>A still or movie that may be one half of a Live Photo, with the evidence cached for it.</summary>
public sealed record LivePhotoCandidateRow(
    string AssetId,
    string MediaType,
    string FileName,
    string Extension,
    string? AbsolutePath,
    bool IsDeleted,
    bool IsHidden,
    bool IsFavorite,
    bool IsMissing,
    LivePhotoEvidenceRow? Evidence);

/// <summary>Apple Live Photo metadata read from one file, keyed by the file's size and modification time.</summary>
public sealed record LivePhotoEvidenceRow(
    string AssetId,
    string SourceFingerprint,
    string Role,
    string? ContentIdentifier,
    bool HasMotionMarkers,
    DateTime? CaptureLocal,
    int? CaptureOffsetMinutes,
    DateTimeOffset? CreationDate,
    DateTime? HeaderCreationUtc,
    long? DurationMs,
    string? Make,
    string? Model,
    string? ReadError);

public sealed record LivePhotoPairRow(string Id, string? StillAssetId, string? MotionAssetId, string Status, string PairingMethod);

public sealed record LivePhotoLinkDecision(string StillAssetId, string MotionAssetId, string Method, int Score, string? ContentIdentifier);

public sealed record LivePhotoStatusChange(string PairId, string Status, string? WarningCode, string? WarningMessage);

public sealed record LivePhotoLinkApplyResult(
    int PairsCompleted,
    int PairsAlreadyComplete,
    int PairsDemoted,
    int FavoritesMoved,
    int AlbumMembershipsMoved,
    int MotionsRestoredFromTrash,
    int MotionsMovedToTrash);

/// <summary>
/// Catalog side of Live Photo linking. The still asset is the logical Live Photo (favorite, albums, trash,
/// dates); the motion asset stays as a hidden component record. Only database rows change, never files.
/// </summary>
public sealed class LivePhotoLinkStore : SqliteRepositoryBase
{
    public LivePhotoLinkStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    public async Task<IReadOnlyList<LivePhotoCandidateRow>> LoadCandidatesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT a.id, a.media_type, a.original_filename, a.extension, a.library_path, a.relative_path_within_folder,
                   lf.root_path, a.is_deleted, a.is_hidden, a.is_favorite, a.source_state,
                   e.source_fingerprint, e.role, e.content_identifier, e.has_motion_markers, e.capture_local,
                   e.capture_offset_minutes, e.creation_date, e.header_creation_utc, e.duration_ms, e.make, e.model, e.read_error
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN live_photo_evidence e ON e.asset_id = a.id
            WHERE a.deleted_permanently_at_utc IS NULL
              AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
              AND lower(a.extension) IN ('jpg', '.jpg', 'jpeg', '.jpeg', 'heic', '.heic', 'heif', '.heif', 'mov', '.mov');
            """);
        var rows = new List<LivePhotoCandidateRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? Text(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
            var assetId = reader.GetString(0);
            var extension = Text(3) ?? "";
            LivePhotoEvidenceRow? evidence = null;
            if (Text(11) is { } fingerprint)
            {
                evidence = new LivePhotoEvidenceRow(
                    assetId,
                    fingerprint,
                    Text(12) ?? "",
                    Text(13),
                    reader.GetInt64(14) != 0,
                    ParseDate(Text(15)),
                    reader.IsDBNull(16) ? null : reader.GetInt32(16),
                    DateTimeOffset.TryParse(Text(17), CultureInfo.InvariantCulture, DateTimeStyles.None, out var creation) ? creation : null,
                    ParseDate(Text(18)),
                    reader.IsDBNull(19) ? null : reader.GetInt64(19),
                    Text(20),
                    Text(21),
                    Text(22));
            }

            rows.Add(new LivePhotoCandidateRow(
                assetId,
                Text(1) ?? "",
                Text(2) ?? "",
                extension.StartsWith('.') ? extension : "." + extension,
                ResolveAbsolutePath(Text(4), Text(5), Text(6)),
                reader.GetInt64(7) != 0,
                reader.GetInt64(8) != 0,
                reader.GetInt64(9) != 0,
                string.Equals(Text(10), "Missing", StringComparison.Ordinal),
                evidence));
        }

        return rows;
    }

    public async Task SaveEvidenceAsync(IReadOnlyCollection<LivePhotoEvidenceRow> evidence, CancellationToken cancellationToken = default)
    {
        if (evidence.Count == 0)
        {
            return;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO live_photo_evidence (
                asset_id, source_fingerprint, role, content_identifier, has_motion_markers, capture_local,
                capture_offset_minutes, creation_date, header_creation_utc, duration_ms, make, model, read_error, read_at_utc)
            VALUES ($asset_id, $fingerprint, $role, $content_identifier, $markers, $capture_local,
                    $offset, $creation_date, $header_utc, $duration, $make, $model, $error, $now)
            ON CONFLICT(asset_id) DO UPDATE SET
                source_fingerprint = excluded.source_fingerprint, role = excluded.role,
                content_identifier = excluded.content_identifier, has_motion_markers = excluded.has_motion_markers,
                capture_local = excluded.capture_local, capture_offset_minutes = excluded.capture_offset_minutes,
                creation_date = excluded.creation_date, header_creation_utc = excluded.header_creation_utc,
                duration_ms = excluded.duration_ms, make = excluded.make, model = excluded.model,
                read_error = excluded.read_error, read_at_utc = excluded.read_at_utc;
            """,
            transaction);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        foreach (var row in evidence)
        {
            command.Parameters.Clear();
            command.AddParameter("$asset_id", row.AssetId);
            command.AddParameter("$fingerprint", row.SourceFingerprint);
            command.AddParameter("$role", row.Role);
            command.AddParameter("$content_identifier", row.ContentIdentifier);
            command.AddParameter("$markers", row.HasMotionMarkers ? 1 : 0);
            command.AddParameter("$capture_local", row.CaptureLocal?.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture));
            command.AddParameter("$offset", row.CaptureOffsetMinutes);
            command.AddParameter("$creation_date", row.CreationDate?.ToString("O", CultureInfo.InvariantCulture));
            command.AddParameter("$header_utc", row.HeaderCreationUtc?.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture));
            command.AddParameter("$duration", row.DurationMs);
            command.AddParameter("$make", row.Make);
            command.AddParameter("$model", row.Model);
            command.AddParameter("$error", row.ReadError);
            command.AddParameter("$now", now);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Queues a whole-library Live Photo pass unless one is already waiting.</summary>
    public async Task RequestLinkAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, created_at_utc, updated_at_utc)
            SELECT $id, $job_type, NULL, 'Pending', 5, 0, $now, $now
            WHERE NOT EXISTS (SELECT 1 FROM jobs WHERE job_type = $job_type AND status IN ('Pending', 'Retrying'));
            """);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        command.AddParameter("$id", AssetId.New().Value);
        command.AddParameter("$job_type", JobTypes.PairLivePhoto);
        command.AddParameter("$now", now);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountPendingLinkRequestsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT COUNT(*) FROM jobs WHERE job_type = $job_type AND status IN ('Pending', 'Retrying');");
        command.AddParameter("$job_type", JobTypes.PairLivePhoto);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Marks queued pairing jobs done after a whole-library pass created at or after <paramref name="passStartedUtc"/>.</summary>
    public async Task CompleteLinkRequestsAsync(DateTimeOffset passStartedUtc, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            UPDATE jobs SET status = 'Completed', last_error = NULL, updated_at_utc = $now
            WHERE job_type = $job_type AND status IN ('Pending', 'Retrying') AND created_at_utc <= $started;
            """);
        command.AddParameter("$job_type", JobTypes.PairLivePhoto);
        command.AddParameter("$now", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
        command.AddParameter("$started", SqliteValue.ToUtcString(passStartedUtc));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LivePhotoPairRow>> LoadPairsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand("SELECT id, still_asset_id, motion_asset_id, status, pairing_method FROM live_photos;");
        var rows = new List<LivePhotoPairRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new LivePhotoPairRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4)));
        }

        return rows;
    }

    /// <summary>
    /// Applies status changes, then completes pairs and moves the user-visible state of each motion asset onto its
    /// still: favorite, album membership, trash and hidden state follow the still. One transaction.
    /// </summary>
    public async Task<LivePhotoLinkApplyResult> ApplyAsync(
        IReadOnlyCollection<LivePhotoStatusChange> statusChanges,
        IReadOnlyCollection<LivePhotoLinkDecision> decisions,
        CancellationToken cancellationToken = default)
    {
        var completed = 0;
        var alreadyComplete = 0;
        var favoritesMoved = 0;
        var albumsMoved = 0;
        var restored = 0;
        var trashed = 0;
        if (statusChanges.Count == 0 && decisions.Count == 0)
        {
            return new LivePhotoLinkApplyResult(0, 0, 0, 0, 0, 0, 0);
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);

        async Task<int> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = connection.CreateCommand(sql, transaction);
            foreach (var (name, value) in parameters)
            {
                command.AddParameter(name, value);
            }

            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        async Task<object?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = connection.CreateCommand(sql, transaction);
            foreach (var (name, value) in parameters)
            {
                command.AddParameter(name, value);
            }

            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var change in statusChanges)
        {
            await ExecuteAsync(
                    "UPDATE live_photos SET status = $status, warning_code = $code, warning_message = $message, updated_at_utc = $now WHERE id = $id;",
                    ("$status", change.Status), ("$code", change.WarningCode), ("$message", change.WarningMessage), ("$now", now), ("$id", change.PairId))
                .ConfigureAwait(false);
        }

        foreach (var decision in decisions)
        {
            var existing = await ScalarAsync(
                    "SELECT id FROM live_photos WHERE still_asset_id = $still AND motion_asset_id = $motion AND status = 'Complete' LIMIT 1;",
                    ("$still", decision.StillAssetId), ("$motion", decision.MotionAssetId))
                .ConfigureAwait(false);
            if (existing is string existingId)
            {
                // T106: a pair made by name when its folder was added, now confirmed by the evidence: it keeps its row and
                // takes the evidence's method (the movie was hidden all along, so nothing on screen changes).
                var confirmed = await ExecuteAsync(
                        """
                        UPDATE live_photos
                        SET pairing_method = $method, pairing_confidence_score = $score,
                            content_identifier = COALESCE($content_identifier, content_identifier),
                            warning_code = NULL, warning_message = NULL, updated_at_utc = $now
                        WHERE id = $id AND pairing_method = 'FilenameOnly';
                        """,
                        ("$method", decision.Method), ("$score", decision.Score), ("$content_identifier", decision.ContentIdentifier), ("$now", now), ("$id", existingId))
                    .ConfigureAwait(false);
                if (confirmed > 0)
                {
                    completed++;
                }
                else
                {
                    alreadyComplete++;
                }
            }
            else
            {
                // Any other complete pair holding either resource is superseded by this evidence-based decision.
                await ExecuteAsync(
                        """
                        UPDATE live_photos
                        SET status = 'Rejected', warning_code = 'Superseded', warning_message = 'Replaced by a pair confirmed by Apple metadata.', updated_at_utc = $now
                        WHERE status = 'Complete' AND (still_asset_id IN ($still, $motion) OR motion_asset_id IN ($still, $motion));
                        """,
                        ("$still", decision.StillAssetId), ("$motion", decision.MotionAssetId), ("$now", now))
                    .ConfigureAwait(false);
                var reusable = await ScalarAsync(
                        "SELECT id FROM live_photos WHERE still_asset_id = $still AND motion_asset_id = $motion LIMIT 1;",
                        ("$still", decision.StillAssetId), ("$motion", decision.MotionAssetId))
                    .ConfigureAwait(false);
                if (reusable is string pairId)
                {
                    await ExecuteAsync(
                            """
                            UPDATE live_photos
                            SET status = 'Complete', pairing_method = $method, pairing_confidence_score = $score,
                                content_identifier = COALESCE($content_identifier, content_identifier),
                                warning_code = NULL, warning_message = NULL, updated_at_utc = $now
                            WHERE id = $id;
                            """,
                            ("$method", decision.Method), ("$score", decision.Score), ("$content_identifier", decision.ContentIdentifier), ("$now", now), ("$id", pairId))
                        .ConfigureAwait(false);
                }
                else
                {
                    await ExecuteAsync(
                            """
                            INSERT INTO live_photos (id, still_asset_id, motion_asset_id, content_identifier, pairing_method,
                                                     pairing_confidence_score, status, created_at_utc, updated_at_utc)
                            VALUES ($id, $still, $motion, $content_identifier, $method, $score, 'Complete', $now, $now);
                            """,
                            ("$id", AssetId.New().Value), ("$still", decision.StillAssetId), ("$motion", decision.MotionAssetId),
                            ("$content_identifier", decision.ContentIdentifier), ("$method", decision.Method), ("$score", decision.Score), ("$now", now))
                        .ConfigureAwait(false);
                }

                completed++;
            }

            // The still is the logical Live Photo: the motion's user-visible state moves onto it.
            favoritesMoved += await ExecuteAsync(
                    """
                    UPDATE assets SET is_favorite = 1
                    WHERE id = $still AND is_favorite = 0 AND EXISTS (SELECT 1 FROM assets WHERE id = $motion AND is_favorite = 1);
                    """,
                    ("$still", decision.StillAssetId), ("$motion", decision.MotionAssetId))
                .ConfigureAwait(false);
            await ExecuteAsync("UPDATE assets SET is_favorite = 0 WHERE id = $motion AND is_favorite = 1;", ("$motion", decision.MotionAssetId)).ConfigureAwait(false);
            albumsMoved += await ExecuteAsync(
                    """
                    INSERT OR IGNORE INTO album_assets (album_id, asset_id, added_at_utc)
                    SELECT album_id, $still, added_at_utc FROM album_assets WHERE asset_id = $motion;
                    """,
                    ("$still", decision.StillAssetId), ("$motion", decision.MotionAssetId))
                .ConfigureAwait(false);
            await ExecuteAsync("DELETE FROM album_assets WHERE asset_id = $motion;", ("$motion", decision.MotionAssetId)).ConfigureAwait(false);

            var stillDeleted = Convert.ToInt64(await ScalarAsync("SELECT is_deleted FROM assets WHERE id = $id;", ("$id", decision.StillAssetId)).ConfigureAwait(false) ?? 0L) != 0;
            var motionDeleted = Convert.ToInt64(await ScalarAsync("SELECT is_deleted FROM assets WHERE id = $id;", ("$id", decision.MotionAssetId)).ConfigureAwait(false) ?? 0L) != 0;
            if (!stillDeleted && motionDeleted)
            {
                // The movie was trashed on its own while it looked like a broken video: it belongs to a photo the
                // user kept, so it comes back with it rather than being lost on the next "empty Trash".
                restored += await ExecuteAsync("UPDATE assets SET is_deleted = 0 WHERE id = $motion;", ("$motion", decision.MotionAssetId)).ConfigureAwait(false);
                await ExecuteAsync("DELETE FROM trash_items WHERE asset_id = $motion;", ("$motion", decision.MotionAssetId)).ConfigureAwait(false);
            }
            else if (stillDeleted && !motionDeleted)
            {
                trashed += await ExecuteAsync("UPDATE assets SET is_deleted = 1 WHERE id = $motion;", ("$motion", decision.MotionAssetId)).ConfigureAwait(false);
                await ExecuteAsync(
                        """
                        INSERT INTO trash_items (id, asset_id, deleted_at_utc, original_location, reason)
                        SELECT $id, a.id, COALESCE((SELECT deleted_at_utc FROM trash_items WHERE asset_id = $still), $now), a.library_path, 'Live Photo motion follows its photo'
                        FROM assets a
                        WHERE a.id = $motion AND NOT EXISTS (SELECT 1 FROM trash_items WHERE asset_id = $motion);
                        """,
                        ("$id", AssetId.New().Value), ("$still", decision.StillAssetId), ("$motion", decision.MotionAssetId), ("$now", now))
                    .ConfigureAwait(false);
            }

            await ExecuteAsync(
                    "UPDATE assets SET is_hidden = (SELECT is_hidden FROM assets WHERE id = $still) WHERE id = $motion;",
                    ("$still", decision.StillAssetId), ("$motion", decision.MotionAssetId))
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new LivePhotoLinkApplyResult(completed, alreadyComplete, statusChanges.Count, favoritesMoved, albumsMoved, restored, trashed);
    }

    private string? ResolveAbsolutePath(string? libraryPath, string? relative, string? rootPath)
    {
        try
        {
            if (relative is not null && rootPath is not null)
            {
                var root = AssetOriginalPathResolver.ResolveStorageRoot(Paths, rootPath);
                return Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            }

            return libraryPath is null ? null : AssetOriginalPathResolver.ResolveInsideDirectory(Paths.Root, libraryPath);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static DateTime? ParseDate(string? value)
        => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
}
