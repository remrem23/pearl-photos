using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public sealed class Migration005LibraryFolders : IDatabaseMigration
{
    public int Version => 5;

    public string Name => "Library folders";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        foreach (var statement in Statements)
        {
            await using var command = connection.CreateCommand(statement, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await AddColumnIfMissingAsync(connection, transaction, "assets", "storage_folder_id", "TEXT NULL", cancellationToken)
            .ConfigureAwait(false);
        await AddColumnIfMissingAsync(connection, transaction, "assets", "relative_path_within_folder", "TEXT NULL", cancellationToken)
            .ConfigureAwait(false);

        foreach (var statement in BackfillStatements)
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
        """
        CREATE TABLE IF NOT EXISTS library_folders (
            id TEXT PRIMARY KEY,
            display_name TEXT NOT NULL,
            root_path TEXT NOT NULL,
            kind TEXT NOT NULL,
            is_active INTEGER NOT NULL DEFAULT 1,
            is_default_import_destination INTEGER NOT NULL DEFAULT 0,
            created_at_utc TEXT NOT NULL,
            updated_at_utc TEXT NOT NULL
        );
        """,
        "CREATE UNIQUE INDEX IF NOT EXISTS ux_library_folders_root_path ON library_folders(root_path);",
        "CREATE INDEX IF NOT EXISTS idx_library_folders_active ON library_folders(is_active, kind);",
        "CREATE INDEX IF NOT EXISTS idx_library_folders_default_destination ON library_folders(is_default_import_destination);"
    ];

    private static readonly string[] BackfillStatements =
    [
        """
        INSERT INTO library_folders (
            id,
            display_name,
            root_path,
            kind,
            is_active,
            is_default_import_destination,
            created_at_utc,
            updated_at_utc
        )
        SELECT
            'internal-originals',
            'Internal Originals',
            'Originals',
            'InternalOriginals',
            1,
            0,
            strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
            strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
        WHERE NOT EXISTS (SELECT 1 FROM library_folders WHERE id = 'internal-originals');
        """,
        """
        UPDATE assets
        SET storage_folder_id = 'internal-originals'
        WHERE storage_folder_id IS NULL OR storage_folder_id = '';
        """,
        """
        UPDATE assets
        SET relative_path_within_folder =
            CASE
                WHEN library_path LIKE 'Originals/%' THEN substr(library_path, length('Originals/') + 1)
                ELSE library_path
            END
        WHERE relative_path_within_folder IS NULL OR relative_path_within_folder = '';
        """,
        "CREATE INDEX IF NOT EXISTS idx_assets_storage_folder ON assets(storage_folder_id, is_deleted, is_hidden, imported_at_utc DESC);",
        "CREATE INDEX IF NOT EXISTS idx_assets_relative_path_within_folder ON assets(storage_folder_id, relative_path_within_folder);"
    ];
}
