using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v10: a cache of the Apple Live Photo metadata read from each still and movie (so pairing does not depend
/// on ExifTool and files are read once per version), and a reset of thumbnail rows the v1 generator marked
/// Unsupported/Failed without trying (it refused every video), so the current renderer gets a real attempt.
/// Data only; no media file is touched.
/// </summary>
public sealed class Migration010LivePhotoEvidence : IDatabaseMigration
{
    public int Version => 10;

    public string Name => "Live Photo evidence and thumbnail v1 retry";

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
        CREATE TABLE IF NOT EXISTS live_photo_evidence (
            asset_id TEXT PRIMARY KEY,
            source_fingerprint TEXT NOT NULL,
            role TEXT NOT NULL,
            content_identifier TEXT NULL,
            has_motion_markers INTEGER NOT NULL DEFAULT 0,
            capture_local TEXT NULL,
            capture_offset_minutes INTEGER NULL,
            creation_date TEXT NULL,
            header_creation_utc TEXT NULL,
            duration_ms INTEGER NULL,
            make TEXT NULL,
            model TEXT NULL,
            read_error TEXT NULL,
            read_at_utc TEXT NOT NULL,
            FOREIGN KEY (asset_id) REFERENCES assets(id) ON DELETE CASCADE
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_live_photo_evidence_content_identifier ON live_photo_evidence(content_identifier);",
        """
        UPDATE thumbnail_status
        SET small_status = 'Pending', small_attempts = 0, small_error = NULL
        WHERE small_status IN ('Unsupported', 'Failed') AND small_fingerprint IS NULL;
        """,
        """
        UPDATE thumbnail_status
        SET medium_status = 'Pending', medium_attempts = 0, medium_error = NULL
        WHERE medium_status IN ('Unsupported', 'Failed') AND medium_fingerprint IS NULL;
        """
    ];
}
