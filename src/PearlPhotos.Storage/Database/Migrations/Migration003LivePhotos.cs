using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public sealed class Migration003LivePhotos : IDatabaseMigration
{
    public int Version => 3;

    public string Name => "Live Photo pairing";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        foreach (var statement in Statements)
        {
            await using var command = connection.CreateCommand(statement, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await AddColumnIfMissingAsync(connection, transaction, "asset_metadata", "content_identifier", "TEXT NULL", cancellationToken)
            .ConfigureAwait(false);
        await AddColumnIfMissingAsync(connection, transaction, "asset_metadata", "media_group_uuid", "TEXT NULL", cancellationToken)
            .ConfigureAwait(false);
        await AddColumnIfMissingAsync(connection, transaction, "asset_metadata", "quicktime_content_identifier", "TEXT NULL", cancellationToken)
            .ConfigureAwait(false);
        await AddColumnIfMissingAsync(connection, transaction, "asset_metadata", "live_photo_hint", "INTEGER NULL", cancellationToken)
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
        CREATE TABLE IF NOT EXISTS live_photos (
            id TEXT PRIMARY KEY,
            still_asset_id TEXT NULL,
            motion_asset_id TEXT NULL,
            content_identifier TEXT NULL,
            pairing_method TEXT NOT NULL,
            pairing_confidence_score INTEGER NOT NULL,
            status TEXT NOT NULL,
            warning_code TEXT NULL,
            warning_message TEXT NULL,
            created_at_utc TEXT NOT NULL,
            updated_at_utc TEXT NOT NULL,
            FOREIGN KEY (still_asset_id) REFERENCES assets(id),
            FOREIGN KEY (motion_asset_id) REFERENCES assets(id)
        );
        """,
        "CREATE UNIQUE INDEX IF NOT EXISTS ux_live_photos_complete_still_asset_id ON live_photos(still_asset_id) WHERE still_asset_id IS NOT NULL AND status = 'Complete';",
        "CREATE UNIQUE INDEX IF NOT EXISTS ux_live_photos_complete_motion_asset_id ON live_photos(motion_asset_id) WHERE motion_asset_id IS NOT NULL AND status = 'Complete';",
        "CREATE INDEX IF NOT EXISTS idx_live_photos_content_identifier ON live_photos(content_identifier);",
        "CREATE INDEX IF NOT EXISTS idx_live_photos_status ON live_photos(status);"
    ];
}
