using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v20 (T114, D36/D37): full backups of the photos and videos.
/// <list type="bullet">
/// <item><c>backup_destinations</c>: the places copies go (a folder on another drive, a network folder), whether each
/// is on, and when everything last matched.</item>
/// <item><c>backup_folder_names</c>: the folder name each library folder has inside a place (stable once chosen, so a
/// copy keeps its shape when a folder is renamed in Pearl).</item>
/// <item><c>backup_files</c>: each file copied to a place: where, its size, date and SHA-256 as copied, and since when
/// the original is gone (the copy stays until the person removes it, D37).</item>
/// </list>
/// New tables only; nothing existing changes.
/// </summary>
public sealed class Migration020PhotoBackups : IDatabaseMigration
{
    public int Version => 20;

    public string Name => "Photo backups";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        foreach (var sql in Statements)
        {
            await using var command = connection.CreateCommand(sql, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // A developer's library made while v20 was being written may lack the last column.
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = connection.CreateCommand("PRAGMA table_info(backup_destinations);", transaction))
        await using (var reader = await info.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                columns.Add(reader.GetString(reader.GetOrdinal("name")));
            }
        }

        if (!columns.Contains("pass_started_at_utc"))
        {
            await using var alter = connection.CreateCommand("ALTER TABLE backup_destinations ADD COLUMN pass_started_at_utc TEXT NULL;", transaction);
            await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static readonly string[] Statements =
    [
        """
        CREATE TABLE IF NOT EXISTS backup_destinations (
            id TEXT PRIMARY KEY,
            root_path TEXT NOT NULL,
            volume_label TEXT NULL,
            is_enabled INTEGER NOT NULL DEFAULT 1,
            previous_versions_name TEXT NOT NULL,
            created_at_utc TEXT NOT NULL,
            last_full_match_at_utc TEXT NULL,
            last_error TEXT NULL,
            last_error_at_utc TEXT NULL,
            pass_started_at_utc TEXT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS backup_folder_names (
            destination_id TEXT NOT NULL REFERENCES backup_destinations(id) ON DELETE CASCADE,
            folder_id TEXT NOT NULL,
            name TEXT NOT NULL,
            PRIMARY KEY (destination_id, folder_id)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS backup_files (
            destination_id TEXT NOT NULL REFERENCES backup_destinations(id) ON DELETE CASCADE,
            source_key TEXT NOT NULL,
            copy_path TEXT NOT NULL,
            size INTEGER NOT NULL,
            mtime_ticks INTEGER NOT NULL,
            sha256 TEXT NOT NULL,
            copied_at_utc TEXT NOT NULL,
            source_gone_since_utc TEXT NULL,
            PRIMARY KEY (destination_id, source_key)
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_backup_files_gone ON backup_files(destination_id, source_gone_since_utc);"
    ];
}
