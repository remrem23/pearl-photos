using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v25 (T200, D54): the version of the data the map of Places shows. One row, <c>places_version.version</c>, goes
/// up whenever something that puts a photo on the map or takes it off changes: a place read or read again
/// (asset_metadata), a photo added, sent to the trash, put back, missing, removed by the person or deleted (assets), a
/// Live Photo paired or unpaired, a DVD's part, a library folder turned off or unreachable. The map asks for the number
/// (one row) and reads its points again only when it moved: no full recount. Additive: a table, triggers, and one more
/// reading of the videos' details (<see cref="ReReadVideoPlaces"/>); no existing row or column changes (a backup of the
/// catalog is made before, as for every migration).
/// </summary>
public sealed class Migration025PlacesVersion : IDatabaseMigration
{
    public int Version => 25;

    public string Name => "Places version";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        foreach (var sql in Statements)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private const string Bump = "UPDATE places_version SET version = version + 1 WHERE id = 1;";

    /// <summary>
    /// Before T200 a QuickTime video's place was never read: the videos (and Live Photo movies) of a library that has
    /// them are read once more (their header only) so they take their place on the map, by Pearl's background work, with
    /// no action of the person's. Run again it adds nothing (one pending job per video).
    /// </summary>
    public const string ReReadVideoPlaces =
        """
        INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, created_at_utc, updated_at_utc)
        SELECT lower(hex(randomblob(16))), 'ExtractMetadata', a.id, 'Pending', 20, 0,
               strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
        FROM assets a
        LEFT JOIN asset_metadata am ON am.asset_id = a.id
        WHERE a.deleted_permanently_at_utc IS NULL AND a.source_state = 'Present'
          AND lower(a.extension) IN ('.mov', '.mp4', '.m4v', '.3gp', '.qt', 'mov', 'mp4', 'm4v', '3gp', 'qt')
          AND (am.gps_lat IS NULL OR am.gps_lon IS NULL)
          AND NOT EXISTS (SELECT 1 FROM jobs j WHERE j.asset_id = a.id AND j.job_type = 'ExtractMetadata' AND j.status IN ('Pending', 'Running', 'Retrying'));
        """;

    internal static readonly string[] Statements =
    [
        "CREATE TABLE IF NOT EXISTS places_version (id INTEGER PRIMARY KEY CHECK (id = 1), version INTEGER NOT NULL);",
        "INSERT OR IGNORE INTO places_version (id, version) VALUES (1, 1);",
        $"CREATE TRIGGER IF NOT EXISTS trg_places_metadata_insert AFTER INSERT ON asset_metadata BEGIN {Bump} END;",
        $"CREATE TRIGGER IF NOT EXISTS trg_places_metadata_delete AFTER DELETE ON asset_metadata BEGIN {Bump} END;",
        $"""
        CREATE TRIGGER IF NOT EXISTS trg_places_metadata_gps AFTER UPDATE OF gps_lat, gps_lon ON asset_metadata
        WHEN OLD.gps_lat IS NOT NEW.gps_lat OR OLD.gps_lon IS NOT NEW.gps_lon BEGIN {Bump} END;
        """,
        $"CREATE TRIGGER IF NOT EXISTS trg_places_assets_insert AFTER INSERT ON assets BEGIN {Bump} END;",
        $"CREATE TRIGGER IF NOT EXISTS trg_places_assets_delete AFTER DELETE ON assets BEGIN {Bump} END;",
        $"""
        CREATE TRIGGER IF NOT EXISTS trg_places_assets_state AFTER UPDATE OF is_deleted, is_hidden, deleted_permanently_at_utc, source_state,
            removed_by_person, storage_folder_id, media_type, taken_at_utc ON assets
        WHEN OLD.is_deleted IS NOT NEW.is_deleted OR OLD.is_hidden IS NOT NEW.is_hidden
          OR OLD.deleted_permanently_at_utc IS NOT NEW.deleted_permanently_at_utc OR OLD.source_state IS NOT NEW.source_state
          OR OLD.removed_by_person IS NOT NEW.removed_by_person OR OLD.storage_folder_id IS NOT NEW.storage_folder_id
          OR OLD.media_type IS NOT NEW.media_type OR OLD.taken_at_utc IS NOT NEW.taken_at_utc
        BEGIN {Bump} END;
        """,
        $"CREATE TRIGGER IF NOT EXISTS trg_places_live_insert AFTER INSERT ON live_photos BEGIN {Bump} END;",
        $"CREATE TRIGGER IF NOT EXISTS trg_places_live_update AFTER UPDATE ON live_photos BEGIN {Bump} END;",
        $"CREATE TRIGGER IF NOT EXISTS trg_places_live_delete AFTER DELETE ON live_photos BEGIN {Bump} END;",
        $"CREATE TRIGGER IF NOT EXISTS trg_places_dvd_insert AFTER INSERT ON dvd_movie_parts BEGIN {Bump} END;",
        $"CREATE TRIGGER IF NOT EXISTS trg_places_dvd_delete AFTER DELETE ON dvd_movie_parts BEGIN {Bump} END;",
        $"""
        CREATE TRIGGER IF NOT EXISTS trg_places_folders AFTER UPDATE OF is_active, availability, kind ON library_folders
        WHEN OLD.is_active IS NOT NEW.is_active OR OLD.availability IS NOT NEW.availability OR OLD.kind IS NOT NEW.kind
        BEGIN {Bump} END;
        """,
        $"CREATE TRIGGER IF NOT EXISTS trg_places_folders_delete AFTER DELETE ON library_folders BEGIN {Bump} END;",
        ReReadVideoPlaces
    ];
}
