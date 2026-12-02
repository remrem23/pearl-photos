using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v11: retires the per-asset thumbnail jobs. Thumbnails are made by the thumbnail service from
/// <c>thumbnail_status</c>; nothing runs <c>GenerateSmallThumbnail</c>/<c>GenerateMediumThumbnail</c> any more, so
/// rows still waiting in the queue were fake pending work, and rows an older build closed as "superseded" were fake
/// completed work. Both become <c>Cancelled</c> with a clear reason, after making sure every such asset has a
/// thumbnail_status row, so no thumbnail is lost. Jobs of other types and legacy thumbnail jobs that really ran keep
/// their state. Data only; no media file is touched.
/// </summary>
public sealed class Migration011RetireThumbnailJobs : IDatabaseMigration
{
    public const string RetiredReason = "Retired: thumbnails are made by the thumbnail service.";

    public int Version => 11;

    public string Name => "Retire legacy thumbnail jobs";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand(
            """
            INSERT INTO thumbnail_status (asset_id, small_status, medium_status, large_status, updated_at_utc)
            SELECT DISTINCT j.asset_id, 'Pending', 'Pending', 'Pending', strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            FROM jobs j
            JOIN assets a ON a.id = j.asset_id
            WHERE j.job_type IN ('GenerateSmallThumbnail', 'GenerateMediumThumbnail')
              AND j.status IN ('Pending', 'Running', 'Retrying', 'Failed')
            ON CONFLICT(asset_id) DO NOTHING;

            UPDATE jobs
            SET status = 'Cancelled',
                last_error = $reason,
                updated_at_utc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE job_type IN ('GenerateSmallThumbnail', 'GenerateMediumThumbnail')
              AND (status IN ('Pending', 'Running', 'Retrying', 'Failed')
                   OR (status = 'Completed' AND last_error = 'Superseded by the thumbnail service.'));
            """,
            transaction);
        command.AddParameter("$reason", RetiredReason);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
