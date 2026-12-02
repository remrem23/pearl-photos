using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v26 (T205, D59): People. Additive: new tables only; no existing row or column changes (a backup of the catalog is
/// made before, as for every migration). Two kinds of data, kept apart:
/// <list type="bullet">
/// <item>What Pearl found, made again at will (rescan, rebuild): <c>face_scans</c> (which photo was looked at, with which
/// models, and its file then), <c>faces</c> (each face: its box and five points on the upright photo, the detector's
/// confidence, its size, its SFace fingerprint, and the person Pearl or the person put it with), <c>people_questions</c>
/// (the Review page).</item>
/// <item>What the person decided, never lost by a rebuild or a rescan: <c>people</c> (name, cover, favorite and its order,
/// hidden, date of birth, merged into another), <c>face_answers</c> ("yes", "no": a face by its photo and box, so it is
/// found again on the photo after a rescan), <c>people_pairs</c> ("different people").</item>
/// </list>
/// <c>people_settings</c>: People on or off (off by default), when the first look through the library ended (D60: the
/// Review tab asks only after it), and the person's answers since the last rebuild (D60: 100 offer a rebuild). Faces belong to the photo's record: a file moved or renamed
/// keeps them, a photo deleted for good takes its faces and answers along (<see cref="AssetRecordRemoval"/>). No foreign
/// keys (as Similar photos): every query joins the catalog. Names are in the catalog, so in its backups.
/// </summary>
public sealed class Migration026People : IDatabaseMigration
{
    public int Version => 26;

    public string Name => "People";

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
        CREATE TABLE IF NOT EXISTS people_settings (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            enabled INTEGER NOT NULL DEFAULT 0,
            enabled_at_utc TEXT NULL,
            rebuilt_at_utc TEXT NULL,
            first_pass_done_at_utc TEXT NULL,
            answers_since_rebuild INTEGER NOT NULL DEFAULT 0
        );
        """,
        "INSERT OR IGNORE INTO people_settings (id, enabled) VALUES (1, 0);",
        """
        CREATE TABLE IF NOT EXISTS face_scans (
            asset_id TEXT PRIMARY KEY,
            model TEXT NOT NULL,
            content_key TEXT NOT NULL,
            faces INTEGER NOT NULL,
            error TEXT NULL,
            scanned_at_utc TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS faces (
            id TEXT PRIMARY KEY,
            asset_id TEXT NOT NULL,
            box_x REAL NOT NULL,
            box_y REAL NOT NULL,
            box_w REAL NOT NULL,
            box_h REAL NOT NULL,
            points TEXT NOT NULL,
            score REAL NOT NULL,
            size_px REAL NOT NULL,
            fingerprint BLOB NOT NULL,
            model TEXT NOT NULL,
            person_id TEXT NULL,
            assignment TEXT NOT NULL DEFAULT 'None',
            group_no INTEGER NULL,
            created_at_utc TEXT NOT NULL
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_faces_asset ON faces(asset_id);",
        "CREATE INDEX IF NOT EXISTS idx_faces_person ON faces(person_id, asset_id);",
        """
        CREATE TABLE IF NOT EXISTS people (
            id TEXT PRIMARY KEY,
            name TEXT NULL,
            cover_face_id TEXT NULL,
            is_favorite INTEGER NOT NULL DEFAULT 0,
            favorite_order INTEGER NULL,
            is_hidden INTEGER NOT NULL DEFAULT 0,
            birth_date TEXT NULL,
            merged_into TEXT NULL,
            made_by TEXT NOT NULL DEFAULT 'Pearl',
            created_at_utc TEXT NOT NULL,
            updated_at_utc TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS face_answers (
            id TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            asset_id TEXT NOT NULL,
            face_id TEXT NULL,
            box_x REAL NOT NULL,
            box_y REAL NOT NULL,
            box_w REAL NOT NULL,
            box_h REAL NOT NULL,
            person_id TEXT NOT NULL,
            source TEXT NOT NULL DEFAULT 'Answer',
            created_at_utc TEXT NOT NULL
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_face_answers_face ON face_answers(face_id);",
        "CREATE INDEX IF NOT EXISTS idx_face_answers_asset ON face_answers(asset_id);",
        "CREATE INDEX IF NOT EXISTS idx_face_answers_person ON face_answers(person_id);",
        """
        CREATE TABLE IF NOT EXISTS people_pairs (
            person_a TEXT NOT NULL,
            person_b TEXT NOT NULL,
            kind TEXT NOT NULL,
            created_at_utc TEXT NOT NULL,
            PRIMARY KEY (person_a, person_b)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS people_questions (
            id TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            face_id TEXT NULL,
            person_id TEXT NOT NULL,
            other_person_id TEXT NULL,
            similarity REAL NOT NULL,
            weight REAL NOT NULL
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_people_questions_weight ON people_questions(weight DESC);"
    ];
}
