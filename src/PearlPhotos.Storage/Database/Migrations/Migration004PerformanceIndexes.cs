using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public sealed class Migration004PerformanceIndexes : IDatabaseMigration
{
    public int Version => 4;

    public string Name => "Performance indexes";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        foreach (var statement in Statements)
        {
            await using var command = connection.CreateCommand(statement, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static readonly string[] Statements =
    [
        "CREATE INDEX IF NOT EXISTS idx_assets_catalog_newest ON assets(is_deleted, is_hidden, taken_at_utc DESC, imported_at_utc DESC, id DESC);",
        "CREATE INDEX IF NOT EXISTS idx_assets_catalog_imported ON assets(is_deleted, is_hidden, imported_at_utc DESC, id DESC);",
        "CREATE INDEX IF NOT EXISTS idx_assets_catalog_media ON assets(is_deleted, is_hidden, media_type, imported_at_utc DESC, id DESC);",
        "CREATE INDEX IF NOT EXISTS idx_assets_catalog_favorite ON assets(is_deleted, is_hidden, is_favorite, imported_at_utc DESC, id DESC);",
        "CREATE INDEX IF NOT EXISTS idx_assets_catalog_filename ON assets(original_filename COLLATE NOCASE, imported_at_utc DESC, id DESC);",
        "CREATE INDEX IF NOT EXISTS idx_asset_metadata_camera ON asset_metadata(camera_make COLLATE NOCASE, camera_model COLLATE NOCASE);",
        "CREATE INDEX IF NOT EXISTS idx_asset_metadata_gps ON asset_metadata(gps_lat, gps_lon);",
        "CREATE INDEX IF NOT EXISTS idx_asset_metadata_format ON asset_metadata(format COLLATE NOCASE);",
        "CREATE INDEX IF NOT EXISTS idx_import_session_items_session_status_asset ON import_session_items(session_id, status, asset_id);",
        "CREATE INDEX IF NOT EXISTS idx_import_session_items_asset_status_session ON import_session_items(asset_id, status, session_id);",
        "CREATE INDEX IF NOT EXISTS idx_thumbnail_status_small ON thumbnail_status(small_status, asset_id);",
        "CREATE INDEX IF NOT EXISTS idx_thumbnail_status_medium ON thumbnail_status(medium_status, asset_id);",
        "CREATE INDEX IF NOT EXISTS idx_jobs_status_priority_created ON jobs(status, priority DESC, created_at_utc ASC, id);",
        "CREATE INDEX IF NOT EXISTS idx_jobs_asset_type_status ON jobs(asset_id, job_type, status);",
        "CREATE INDEX IF NOT EXISTS idx_diagnostic_events_code_created ON diagnostic_events(event_code, created_at_utc DESC);",
        "CREATE INDEX IF NOT EXISTS idx_diagnostic_events_severity_created ON diagnostic_events(severity, created_at_utc DESC, id);"
    ];
}
