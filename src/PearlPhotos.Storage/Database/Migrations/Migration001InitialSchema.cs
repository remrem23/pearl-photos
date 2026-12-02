using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public sealed class Migration001InitialSchema : IDatabaseMigration
{
    public int Version => 1;

    public string Name => "Initial schema";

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
        """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            applied_at_utc TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS library_info (
            id TEXT PRIMARY KEY,
            library_id TEXT NOT NULL,
            schema_version INTEGER NOT NULL,
            app_version TEXT NULL,
            created_at_utc TEXT NOT NULL,
            last_opened_at_utc TEXT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS assets (
            id TEXT PRIMARY KEY,
            media_type TEXT NOT NULL,
            library_path TEXT NOT NULL,
            original_filename TEXT NOT NULL,
            library_filename TEXT NOT NULL,
            extension TEXT NOT NULL,
            file_size INTEGER NOT NULL,
            taken_at_utc TEXT NULL,
            imported_at_utc TEXT NOT NULL,
            modified_at_utc TEXT NULL,
            width INTEGER NULL,
            height INTEGER NULL,
            duration_ms INTEGER NULL,
            is_favorite INTEGER NOT NULL DEFAULT 0,
            is_hidden INTEGER NOT NULL DEFAULT 0,
            is_deleted INTEGER NOT NULL DEFAULT 0,
            deleted_permanently_at_utc TEXT NULL
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_assets_imported_at_utc ON assets(imported_at_utc);",
        "CREATE INDEX IF NOT EXISTS idx_assets_taken_at_utc ON assets(taken_at_utc);",
        "CREATE INDEX IF NOT EXISTS idx_assets_media_type ON assets(media_type);",
        "CREATE INDEX IF NOT EXISTS idx_assets_is_deleted ON assets(is_deleted);",
        """
        CREATE TABLE IF NOT EXISTS asset_hashes (
            asset_id TEXT NOT NULL,
            hash_type TEXT NOT NULL,
            hash_value TEXT NOT NULL,
            created_at_utc TEXT NOT NULL,
            PRIMARY KEY (asset_id, hash_type),
            FOREIGN KEY (asset_id) REFERENCES assets(id)
        );
        """,
        "CREATE UNIQUE INDEX IF NOT EXISTS idx_asset_hashes_hash_type_value ON asset_hashes(hash_type, hash_value);",
        """
        CREATE TABLE IF NOT EXISTS asset_metadata (
            asset_id TEXT PRIMARY KEY,
            camera_make TEXT NULL,
            camera_model TEXT NULL,
            lens_model TEXT NULL,
            gps_lat REAL NULL,
            gps_lon REAL NULL,
            orientation TEXT NULL,
            format TEXT NULL,
            metadata_source TEXT NULL,
            metadata_confidence TEXT NULL,
            raw_json TEXT NULL,
            FOREIGN KEY (asset_id) REFERENCES assets(id)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS import_sessions (
            id TEXT PRIMARY KEY,
            source_type TEXT NOT NULL,
            source_name TEXT NULL,
            source_path TEXT NULL,
            status TEXT NOT NULL,
            started_at_utc TEXT NOT NULL,
            finished_at_utc TEXT NULL,
            total_found INTEGER NOT NULL DEFAULT 0,
            imported_count INTEGER NOT NULL DEFAULT 0,
            skipped_duplicates INTEGER NOT NULL DEFAULT 0,
            error_count INTEGER NOT NULL DEFAULT 0
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS import_session_items (
            id TEXT PRIMARY KEY,
            session_id TEXT NOT NULL,
            asset_id TEXT NULL,
            source_name TEXT NOT NULL,
            source_path TEXT NULL,
            status TEXT NOT NULL,
            error_code TEXT NULL,
            error_message TEXT NULL,
            FOREIGN KEY (session_id) REFERENCES import_sessions(id),
            FOREIGN KEY (asset_id) REFERENCES assets(id)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS thumbnail_status (
            asset_id TEXT PRIMARY KEY,
            small_status TEXT NOT NULL DEFAULT 'Pending',
            medium_status TEXT NOT NULL DEFAULT 'Pending',
            large_status TEXT NOT NULL DEFAULT 'Pending',
            small_path TEXT NULL,
            medium_path TEXT NULL,
            large_path TEXT NULL,
            updated_at_utc TEXT NOT NULL,
            FOREIGN KEY (asset_id) REFERENCES assets(id)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS trash_items (
            id TEXT PRIMARY KEY,
            asset_id TEXT NOT NULL,
            deleted_at_utc TEXT NOT NULL,
            original_location TEXT NULL,
            reason TEXT NULL,
            FOREIGN KEY (asset_id) REFERENCES assets(id)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS jobs (
            id TEXT PRIMARY KEY,
            job_type TEXT NOT NULL,
            asset_id TEXT NULL,
            status TEXT NOT NULL,
            priority INTEGER NOT NULL DEFAULT 0,
            attempt_count INTEGER NOT NULL DEFAULT 0,
            last_error TEXT NULL,
            created_at_utc TEXT NOT NULL,
            updated_at_utc TEXT NOT NULL,
            FOREIGN KEY (asset_id) REFERENCES assets(id)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS diagnostic_events (
            id TEXT PRIMARY KEY,
            severity TEXT NOT NULL,
            module TEXT NOT NULL,
            operation_id TEXT NULL,
            asset_id TEXT NULL,
            event_code TEXT NOT NULL,
            message TEXT NOT NULL,
            created_at_utc TEXT NOT NULL,
            FOREIGN KEY (asset_id) REFERENCES assets(id)
        );
        """
    ];
}
