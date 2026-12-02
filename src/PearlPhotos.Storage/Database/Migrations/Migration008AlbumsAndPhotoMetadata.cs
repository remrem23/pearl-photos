using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public sealed class Migration008AlbumsAndPhotoMetadata : IDatabaseMigration
{
    public int Version => 8;

    public string Name => "Albums and photo metadata details";

    public async Task ApplyAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        foreach (var statement in Statements)
        {
            await using var command = connection.CreateCommand(statement, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await AddColumnIfMissingAsync(connection, transaction, "asset_metadata", "iso", "TEXT NULL", cancellationToken)
            .ConfigureAwait(false);
        await AddColumnIfMissingAsync(connection, transaction, "asset_metadata", "aperture", "TEXT NULL", cancellationToken)
            .ConfigureAwait(false);
        await AddColumnIfMissingAsync(connection, transaction, "asset_metadata", "shutter_speed", "TEXT NULL", cancellationToken)
            .ConfigureAwait(false);
        await AddColumnIfMissingAsync(connection, transaction, "asset_metadata", "focal_length", "TEXT NULL", cancellationToken)
            .ConfigureAwait(false);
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
        CREATE TABLE IF NOT EXISTS albums (
            id TEXT PRIMARY KEY,
            name TEXT NOT NULL COLLATE NOCASE,
            created_at_utc TEXT NOT NULL,
            updated_at_utc TEXT NOT NULL
        );
        """,
        "CREATE UNIQUE INDEX IF NOT EXISTS ux_albums_name ON albums(name COLLATE NOCASE);",
        """
        CREATE TABLE IF NOT EXISTS album_assets (
            album_id TEXT NOT NULL,
            asset_id TEXT NOT NULL,
            added_at_utc TEXT NOT NULL,
            PRIMARY KEY (album_id, asset_id),
            FOREIGN KEY (album_id) REFERENCES albums(id) ON DELETE CASCADE,
            FOREIGN KEY (asset_id) REFERENCES assets(id) ON DELETE CASCADE
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_album_assets_asset_id ON album_assets(asset_id);"
    ];
}
