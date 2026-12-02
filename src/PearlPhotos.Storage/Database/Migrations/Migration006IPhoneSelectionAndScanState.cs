using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public sealed class Migration006IPhoneSelectionAndScanState : IDatabaseMigration
{
    public int Version => 6;

    public string Name => "iPhone candidate selection and truthful scan state";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        var itemColumns = new (string Name, string Definition)[]
        {
            ("is_selected", "INTEGER NOT NULL DEFAULT 0"),
            ("selected_at_utc", "TEXT NULL"),
            ("planning_status", "TEXT NULL"),
            ("media_type", "TEXT NULL"),
            ("file_size", "INTEGER NULL"),
            ("captured_at_utc", "TEXT NULL"),
            ("modified_at_utc", "TEXT NULL"),
            ("access_status", "TEXT NULL")
        };

        foreach (var column in itemColumns)
        {
            await AddColumnIfMissingAsync(connection, transaction, "import_session_items", column.Name, column.Definition, cancellationToken)
                .ConfigureAwait(false);
        }

        var sessionColumns = new (string Name, string Definition)[]
        {
            ("scan_status", "TEXT NULL"),
            ("scan_termination_reason", "TEXT NULL"),
            ("scan_backend", "TEXT NULL"),
            ("is_actionable", "INTEGER NOT NULL DEFAULT 0"),
            ("partial_import_acknowledged", "INTEGER NOT NULL DEFAULT 0")
        };

        foreach (var column in sessionColumns)
        {
            await AddColumnIfMissingAsync(connection, transaction, "import_sessions", column.Name, column.Definition, cancellationToken)
                .ConfigureAwait(false);
        }

        await ExecuteAsync(connection, transaction,
            "CREATE INDEX IF NOT EXISTS idx_import_items_selection ON import_session_items(session_id, is_selected, status);",
            cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction,
            "CREATE INDEX IF NOT EXISTS idx_import_sessions_actionable ON import_sessions(source_type, is_actionable, started_at_utc DESC);",
            cancellationToken).ConfigureAwait(false);

        // Existing sessions remain historical and every existing item starts unselected.
        await ExecuteAsync(connection, transaction, "UPDATE import_session_items SET is_selected = 0, selected_at_utc = NULL;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "UPDATE import_sessions SET is_actionable = 0, partial_import_acknowledged = 0;", cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task AddColumnIfMissingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string column,
        string definition,
        CancellationToken cancellationToken)
    {
        await using (var command = connection.CreateCommand($"PRAGMA table_info({table});", transaction))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(reader.GetOrdinal("name")), column, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        await ExecuteAsync(connection, transaction, $"ALTER TABLE {table} ADD COLUMN {column} {definition};", cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(sql, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
