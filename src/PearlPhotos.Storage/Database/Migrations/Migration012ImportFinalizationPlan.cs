using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v12: the finalization plan of a managed-import item (asset id, destination, staged SHA-256 and size) is
/// written before the verified file is moved into its destination. After a crash between the move and the catalog
/// commit, recovery finds the file by its plan and completes the item instead of copying it a second time.
/// Additive columns only; no media file is touched.
/// </summary>
public sealed class Migration012ImportFinalizationPlan : IDatabaseMigration
{
    public int Version => 12;

    public string Name => "Import finalization plan";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        var columns = new (string Name, string Definition)[]
        {
            ("planned_asset_id", "TEXT NULL"),
            ("planned_library_path", "TEXT NULL"),
            ("planned_storage_folder_id", "TEXT NULL"),
            ("planned_relative_path", "TEXT NULL"),
            ("planned_library_filename", "TEXT NULL"),
            ("staged_sha256", "TEXT NULL"),
            ("staged_size", "INTEGER NULL"),
            ("planned_at_utc", "TEXT NULL")
        };

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = connection.CreateCommand("PRAGMA table_info(import_session_items);", transaction))
        await using (var reader = await info.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                existing.Add(reader.GetString(reader.GetOrdinal("name")));
            }
        }

        foreach (var (name, definition) in columns)
        {
            if (existing.Contains(name))
            {
                continue;
            }

            await using var alter = connection.CreateCommand($"ALTER TABLE import_session_items ADD COLUMN {name} {definition};", transaction);
            await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var index = connection.CreateCommand(
            "CREATE INDEX IF NOT EXISTS idx_import_session_items_planned ON import_session_items(planned_asset_id) WHERE planned_asset_id IS NOT NULL;",
            transaction);
        await index.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
