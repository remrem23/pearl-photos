using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public sealed class Migration007IPhoneScanProvenance : IDatabaseMigration
{
    public int Version => 7;

    public string Name => "iPhone scan provenance";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        await using (var info = connection.CreateCommand("PRAGMA table_info(import_sessions);", transaction))
        await using (var reader = await info.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(reader.GetOrdinal("name")), "scan_provenance_json", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        await using var command = connection.CreateCommand(
            "ALTER TABLE import_sessions ADD COLUMN scan_provenance_json TEXT NULL;",
            transaction);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
