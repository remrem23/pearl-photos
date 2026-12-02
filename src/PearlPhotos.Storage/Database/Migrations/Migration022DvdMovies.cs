using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v22 (T100 stage C, D27): a DVD's recording as one video. Additive: two new tables; no existing row or column
/// changes (a backup of the catalog is made before, as for every migration).
/// <list type="bullet">
/// <item><c>dvd_movies</c>: one row per title set (VIDEO_TS\VTS_NN_*) with its movie asset: the asset of its first title
/// VOB present (VTS_NN_1.VOB normally), the tile of the whole recording. Length, picture (4:3 or 16:9, PAL or NTSC) and
/// whether every part is there come from the disc's IFO (or BUP), or from the file names when there is none.
/// <c>user_date_utc</c>: the date the person gave it (D29: a disc says nothing of when the tape was filmed).</item>
/// <item><c>dvd_movie_parts</c>: the other title VOBs of the set, each an asset that is hidden behind its movie (as a Live
/// Photo's movie behind its photo), so the grid shows one tile and never a part.</item>
/// </list>
/// </summary>
public sealed class Migration022DvdMovies : IDatabaseMigration
{
    public int Version => 22;

    public string Name => "DVD movies";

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

    internal static readonly string[] Statements =
    [
        """
        CREATE TABLE IF NOT EXISTS dvd_movies (
            asset_id TEXT PRIMARY KEY,
            folder_path TEXT NOT NULL,
            title_set INTEGER NOT NULL,
            titles INTEGER NOT NULL DEFAULT 1,
            duration_ms INTEGER NULL,
            widescreen INTEGER NOT NULL DEFAULT 0,
            standard TEXT NULL,
            is_complete INTEGER NOT NULL DEFAULT 1,
            parts_missing INTEGER NOT NULL DEFAULT 0,
            source TEXT NOT NULL,
            user_date_utc TEXT NULL,
            updated_at_utc TEXT NOT NULL,
            FOREIGN KEY (asset_id) REFERENCES assets(id)
        );
        """,
        "CREATE UNIQUE INDEX IF NOT EXISTS idx_dvd_movies_folder_set ON dvd_movies(folder_path, title_set);",
        """
        CREATE TABLE IF NOT EXISTS dvd_movie_parts (
            part_asset_id TEXT PRIMARY KEY,
            movie_asset_id TEXT NOT NULL,
            sort_order INTEGER NOT NULL,
            FOREIGN KEY (part_asset_id) REFERENCES assets(id),
            FOREIGN KEY (movie_asset_id) REFERENCES assets(id)
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_dvd_movie_parts_movie ON dvd_movie_parts(movie_asset_id);",
        // A library that already holds a disc's VOBs (each a video of its own before) asks for one whole-library pass,
        // which makes them movies when Pearl next runs its background work: no action of the person's.
        """
        INSERT INTO jobs (id, job_type, asset_id, status, priority, attempt_count, created_at_utc, updated_at_utc)
        SELECT lower(hex(randomblob(16))), 'PairLivePhoto', NULL, 'Pending', 5, 0,
               strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
        WHERE EXISTS (SELECT 1 FROM assets WHERE deleted_permanently_at_utc IS NULL AND upper(original_filename) GLOB 'VTS_[0-9][0-9]_[1-9].VOB')
          AND NOT EXISTS (SELECT 1 FROM jobs WHERE job_type = 'PairLivePhoto' AND status IN ('Pending', 'Retrying'));
        """,
    ];
}
