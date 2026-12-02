using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Library roots become indexed-in-place sources with availability and reconciliation state;
/// assets remember the source fingerprint and whether the source file is present; thumbnail rows gain
/// attempt/error/version bookkeeping so every thumbnail reaches a terminal state.
/// </summary>
public sealed class Migration009LibraryRootsAndThumbnailState : IDatabaseMigration
{
    public int Version => 9;

    public string Name => "Library roots and thumbnail state";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        var columns = new (string Table, string Column, string Definition)[]
        {
            ("library_folders", "root_path_key", "TEXT NULL"),
            ("library_folders", "is_recursive", "INTEGER NOT NULL DEFAULT 1"),
            ("library_folders", "availability", "TEXT NOT NULL DEFAULT 'Unknown'"),
            ("library_folders", "last_reconciled_at_utc", "TEXT NULL"),
            ("library_folders", "file_count", "INTEGER NOT NULL DEFAULT 0"),
            ("library_folders", "last_error", "TEXT NULL"),
            ("assets", "relative_path_key", "TEXT NULL"),
            ("assets", "source_size", "INTEGER NULL"),
            ("assets", "source_mtime_ticks", "INTEGER NULL"),
            ("assets", "source_state", "TEXT NOT NULL DEFAULT 'Present'"),
            ("assets", "missing_since_utc", "TEXT NULL"),
            ("thumbnail_status", "small_attempts", "INTEGER NOT NULL DEFAULT 0"),
            ("thumbnail_status", "medium_attempts", "INTEGER NOT NULL DEFAULT 0"),
            ("thumbnail_status", "small_error", "TEXT NULL"),
            ("thumbnail_status", "medium_error", "TEXT NULL"),
            ("thumbnail_status", "small_attempted_at_utc", "TEXT NULL"),
            ("thumbnail_status", "medium_attempted_at_utc", "TEXT NULL"),
            ("thumbnail_status", "small_fingerprint", "TEXT NULL"),
            ("thumbnail_status", "medium_fingerprint", "TEXT NULL"),
            ("thumbnail_status", "cache_version", "INTEGER NOT NULL DEFAULT 1")
        };

        foreach (var (table, column, definition) in columns)
        {
            await AddColumnIfMissingAsync(connection, transaction, table, column, definition, cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var statement in Statements)
        {
            await using var command = connection.CreateCommand(statement, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task AddColumnIfMissingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string tableName,
        string columnName,
        string columnDefinition,
        CancellationToken cancellationToken)
    {
        await using (var tableCommand = connection.CreateCommand($"PRAGMA table_info({tableName});", transaction))
        await using (var reader = await tableCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(reader.GetOrdinal("name")), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        await using var alterCommand = connection.CreateCommand(
            $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};",
            transaction);
        await alterCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static readonly string[] Statements =
    [
        // Windows paths compare case-insensitively; the key is the upper-cased root without trailing separators.
        """
        UPDATE library_folders
        SET root_path_key = upper(rtrim(root_path, '\/'))
        WHERE root_path_key IS NULL;
        """,
        "CREATE INDEX IF NOT EXISTS idx_library_folders_root_path_key ON library_folders(root_path_key);",
        """
        UPDATE assets
        SET relative_path_key = upper(replace(relative_path_within_folder, '\', '/'))
        WHERE relative_path_key IS NULL AND relative_path_within_folder IS NOT NULL;
        """,
        "CREATE INDEX IF NOT EXISTS idx_assets_folder_path_key ON assets(storage_folder_id, relative_path_key);",
        "CREATE INDEX IF NOT EXISTS idx_assets_source_state ON assets(source_state, is_deleted);",
        // Thumbnails that were mid-generation when an older build stopped are queued again, never left running.
        "UPDATE thumbnail_status SET small_status = 'Pending' WHERE small_status = 'Running';",
        "UPDATE thumbnail_status SET medium_status = 'Pending' WHERE medium_status = 'Running';",
        // Thumbnails are produced by the thumbnail service now; old queued thumbnail jobs are superseded.
        """
        UPDATE jobs
        SET status = 'Completed',
            last_error = 'Superseded by the thumbnail service.',
            updated_at_utc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
        WHERE job_type IN ('GenerateSmallThumbnail', 'GenerateMediumThumbnail')
          AND status IN ('Pending', 'Running', 'Retrying');
        """,
        "CREATE INDEX IF NOT EXISTS idx_thumbnail_status_small_attempts ON thumbnail_status(small_status, small_attempted_at_utc);"
    ];
}
