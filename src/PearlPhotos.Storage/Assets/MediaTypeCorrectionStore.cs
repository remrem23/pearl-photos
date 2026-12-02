using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>A video row whose content has not been confirmed by a preview yet.</summary>
public sealed record UnconfirmedVideoRow(string AssetId, string Extension, string? AbsolutePath);

/// <summary>T130: a photo row (".HEIC", ".JPG"...) whose preview or details could not be made.</summary>
public sealed record FailedPhotoRow(string AssetId, string Extension, string? AbsolutePath);

/// <summary>
/// Catalog side of correcting media types that an earlier build took from the extension alone (an image saved as
/// ".MOV" cataloged as a video). Only catalog rows change; files are never touched.
/// </summary>
public sealed class MediaTypeCorrectionStore : SqliteRepositoryBase
{
    public MediaTypeCorrectionStore(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <summary>
    /// Videos on disk without a finished preview (failed, unsupported or not made yet). A real movie gets its
    /// preview once and leaves this list; an image named ".MOV" never can, so it stays here until corrected.
    /// Live Photo movies are left out: they are paired by the identifier in their movie header and never get a
    /// preview of their own.
    /// <para>
    /// T94: the details pass checks every video it reads by its first bytes, and a video whose length it read is a movie:
    /// it is not opened here again. The Live Photo pass runs after the details, so on an import this list is left with
    /// rows of earlier builds and videos whose details could not be read. A video still waiting for its details stays
    /// in the list, so it is never taken for a Live Photo movie before the pass reaches it.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<UnconfirmedVideoRow>> LoadUnconfirmedVideosAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT a.id, a.extension, a.library_path, a.relative_path_within_folder, lf.root_path
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
            WHERE a.media_type = 'Video'
              AND a.deleted_permanently_at_utc IS NULL
              AND a.source_state <> 'Missing'
              AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
              AND (ts.small_status IS NULL OR ts.small_status <> 'Completed')
              AND a.duration_ms IS NULL
              -- T106: a movie paired only by name when its folder was added may still turn out to be an image.
              AND NOT EXISTS (SELECT 1 FROM live_photos lp WHERE lp.motion_asset_id = a.id AND lp.status = 'Complete' AND lp.pairing_method <> 'FilenameOnly');
            """);
        var rows = new List<UnconfirmedVideoRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? Text(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
            rows.Add(new UnconfirmedVideoRow(reader.GetString(0), Text(1) ?? "", ResolveAbsolutePath(Text(2), Text(3), Text(4))));
        }

        return rows;
    }

    /// <summary>
    /// T130: photos with a photo extension whose preview failed or was refused, or whose details failed: among them are
    /// Live Photo movies saved as ".HEIC" or ".JPG" by some transfer programs, which an earlier build cataloged as photos.
    /// A photo that decodes never appears here, so the check reads only the first bytes of the files that failed.
    /// </summary>
    public async Task<IReadOnlyList<FailedPhotoRow>> LoadFailedPhotosAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            """
            SELECT a.id, a.extension, a.library_path, a.relative_path_within_folder, lf.root_path
            FROM assets a
            LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
            LEFT JOIN thumbnail_status ts ON ts.asset_id = a.id
            WHERE a.media_type = 'Photo'
              AND lower(ltrim(a.extension, '.')) IN ('heic', 'heif', 'jpg', 'jpeg')
              AND a.deleted_permanently_at_utc IS NULL
              AND a.source_state <> 'Missing'
              AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
              AND (ts.small_status IN ('Failed', 'Unsupported')
                   OR EXISTS (SELECT 1 FROM jobs j WHERE j.asset_id = a.id AND j.job_type = 'ExtractMetadata' AND j.status = 'Failed'));
            """);
        var rows = new List<FailedPhotoRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? Text(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
            rows.Add(new FailedPhotoRow(reader.GetString(0), Text(1) ?? "", ResolveAbsolutePath(Text(2), Text(3), Text(4))));
        }

        return rows;
    }

    /// <summary>T130: makes the assets videos (their preview and details are made again as a movie's). Returns how many changed.</summary>
    public async Task<int> ReclassifyAsVideosAsync(IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        if (assetIds.Count == 0)
        {
            return 0;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        var changed = 0;
        try
        {
            foreach (var assetId in assetIds)
            {
                if (await ReclassifyAsVideoAsync(connection, transaction, assetId, now, queueMetadata: true, cancellationToken).ConfigureAwait(false))
                {
                    changed++;
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        return changed;
    }

    /// <summary>
    /// T130: makes one photo a video inside <paramref name="transaction"/>: a pair it was the photo of is split, its
    /// preview is made again (the old error cleared) and, with <paramref name="queueMetadata"/>, its details are read
    /// again. The Live Photo pass then pairs it with its photo by the Apple identifier. False when it was no photo.
    /// </summary>
    internal static async Task<bool> ReclassifyAsVideoAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string assetId,
        string now,
        bool queueMetadata,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            "UPDATE assets SET media_type = 'Video' WHERE id = $id AND media_type = 'Photo';",
            transaction);
        command.AddParameter("$id", assetId);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            return false;
        }

        await using var follow = connection.CreateCommand(
            """
            UPDATE live_photos
            SET status = 'Rejected', warning_code = 'NotAPhoto', warning_message = 'The photo of this pair is a movie.', updated_at_utc = $now
            WHERE still_asset_id = $id AND status = 'Complete';
            UPDATE thumbnail_status
            SET small_status = 'Pending', medium_status = 'Pending',
                small_attempts = 0, medium_attempts = 0,
                small_error = NULL, medium_error = NULL,
                small_fingerprint = NULL, medium_fingerprint = NULL,
                updated_at_utc = $now
            WHERE asset_id = $id;
            DELETE FROM live_photo_evidence WHERE asset_id = $id;
            """
            + (queueMetadata
                ? """

                  UPDATE jobs SET status = 'Pending', attempt_count = 0, last_error = NULL, updated_at_utc = $now
                  WHERE asset_id = $id AND job_type = 'ExtractMetadata' AND status = 'Failed';
                  INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, created_at_utc, updated_at_utc)
                  SELECT $job_id, 'ExtractMetadata', $id, 'Pending', 20, 0, $now, $now
                  WHERE NOT EXISTS (
                      SELECT 1 FROM jobs
                      WHERE asset_id = $id AND job_type = 'ExtractMetadata' AND status IN ('Pending', 'Running', 'Retrying')
                  );
                  """
                : ""),
            transaction);
        follow.AddParameter("$id", assetId);
        follow.AddParameter("$job_id", AssetId.New().Value);
        follow.AddParameter("$now", now);
        await follow.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Makes the assets photos: their preview is made again (the old error is cleared) and their details are read
    /// again as a photo. Returns how many rows changed.
    /// </summary>
    public async Task<int> ReclassifyAsPhotosAsync(IReadOnlyCollection<string> assetIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        if (assetIds.Count == 0)
        {
            return 0;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = SqliteValue.ToUtcString(DateTimeOffset.UtcNow);
        var changed = 0;
        try
        {
            foreach (var assetId in assetIds)
            {
                if (await ReclassifyAsPhotoAsync(connection, transaction, assetId, now, queueMetadata: true, cancellationToken).ConfigureAwait(false))
                {
                    changed++;
                }
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        return changed;
    }

    /// <summary>
    /// Makes one video a photo inside <paramref name="transaction"/> (not a Live Photo movie): its preview is made again
    /// and, with <paramref name="queueMetadata"/>, its details are read again. False when the row was not a video.
    /// </summary>
    internal static async Task<bool> ReclassifyAsPhotoAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string assetId,
        string now,
        bool queueMetadata,
        CancellationToken cancellationToken)
    {
        // T106: a ".MOV" paired with the photo of its name when the folder was added (FilenameOnly) is no Live Photo movie
        // once it turns out to be an image: that pair is split, and the image shows as the photo it is.
        await using var command = connection.CreateCommand(
            """
            UPDATE assets SET media_type = 'Photo'
            WHERE id = $id AND media_type = 'Video'
              AND NOT EXISTS (SELECT 1 FROM live_photos WHERE motion_asset_id = $id AND pairing_method <> 'FilenameOnly');
            """,
            transaction);
        command.AddParameter("$id", assetId);
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            return false;
        }

        await using (var split = connection.CreateCommand(
            """
            UPDATE live_photos
            SET status = 'Rejected', warning_code = 'NotAMovie', warning_message = 'The .MOV paired by its name is an image.', updated_at_utc = $now
            WHERE motion_asset_id = $id AND pairing_method = 'FilenameOnly' AND status = 'Complete';
            """,
            transaction))
        {
            split.AddParameter("$id", assetId);
            split.AddParameter("$now", now);
            await split.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Paths are kept so the thumbnail service can delete an outdated cache file once it has a new one.
        await using var follow = connection.CreateCommand(
            """
            UPDATE thumbnail_status
            SET small_status = 'Pending', medium_status = 'Pending',
                small_attempts = 0, medium_attempts = 0,
                small_error = NULL, medium_error = NULL,
                small_fingerprint = NULL, medium_fingerprint = NULL,
                updated_at_utc = $now
            WHERE asset_id = $id;
            DELETE FROM live_photo_evidence WHERE asset_id = $id;
            """
            + (queueMetadata
                ? """

                  INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, created_at_utc, updated_at_utc)
                  SELECT $job_id, 'ExtractMetadata', $id, 'Pending', 20, 0, $now, $now
                  WHERE NOT EXISTS (
                      SELECT 1 FROM jobs
                      WHERE asset_id = $id AND job_type = 'ExtractMetadata' AND status IN ('Pending', 'Running', 'Retrying')
                  );
                  """
                : ""),
            transaction);
        follow.AddParameter("$id", assetId);
        follow.AddParameter("$job_id", AssetId.New().Value);
        follow.AddParameter("$now", now);
        await follow.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return true;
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
}
