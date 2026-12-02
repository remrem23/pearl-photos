using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// T121: <see cref="LibraryCounts"/> in one pass over the catalog. The owner saw 62,608 added, 45,120 in All photos and
/// 39,496 photos + 5,285 videos on Home: the 17,488 Live Photo movies inside their photos are files but not tiles, and
/// Home left out the 339 RAW photos. Here every number comes from the same rows with the same rules as All photos.
/// </summary>
public sealed class LibraryCountsQuery : SqliteRepositoryBase
{
    public LibraryCountsQuery(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
        : base(paths, connectionFactory)
    {
    }

    /// <param name="folderId">T126: the counts of one library folder (its row in Library folders); null for the library.</param>
    public async Task<LibraryCounts> GetAsync(CancellationToken cancellationToken = default, string? folderId = null)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(
            $"""
            SELECT
                COALESCE(SUM(CASE WHEN visible THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN visible AND media_type IN ('Photo', 'LivePhotoStill', 'Raw') THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN visible AND media_type IN ('Video', 'LivePhotoMotion') THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN visible AND media_type = 'Raw' THEN 1 ELSE 0 END), 0),
                COUNT(*)
            FROM (
                SELECT a.media_type, {LogicalAssetSql.IsVisible("a")} AS visible
                FROM assets a
                LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
                WHERE a.is_deleted = 0 AND a.is_hidden = 0 AND a.deleted_permanently_at_utc IS NULL
                  AND a.source_state <> 'Missing' AND (a.storage_folder_id IS NULL OR lf.is_active = 1)
                  AND ($folder IS NULL OR a.storage_folder_id = $folder)
            );
            SELECT COUNT(*)
            FROM live_photos lp
            JOIN assets s ON s.id = lp.still_asset_id
            LEFT JOIN library_folders lf ON lf.id = s.storage_folder_id
            WHERE lp.status = 'Complete' AND lp.motion_asset_id IS NOT NULL
              AND s.is_deleted = 0 AND s.is_hidden = 0 AND s.source_state <> 'Missing' AND (s.storage_folder_id IS NULL OR lf.is_active = 1)
              AND ($folder IS NULL OR s.storage_folder_id = $folder);
            SELECT COUNT(*) FROM jobs j
            WHERE j.job_type = $metadata AND j.status IN ('Pending', 'Retrying', 'Running')
              AND ($folder IS NULL OR EXISTS (SELECT 1 FROM assets fa WHERE fa.id = j.asset_id AND fa.storage_folder_id = $folder));
            """);
        command.AddParameter("$metadata", JobTypes.ExtractMetadata);
        command.AddParameter("$folder", folderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var (items, photos, videos, raw, files) = (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4));
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var livePhotos = reader.GetInt32(0);
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var detailsWaiting = reader.GetInt32(0);
        return new LibraryCounts(items, photos, videos, items - photos - videos, livePhotos, raw, files, detailsWaiting);
    }
}
