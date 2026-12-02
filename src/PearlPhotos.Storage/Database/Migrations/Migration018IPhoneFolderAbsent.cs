using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v18: a saved iPhone folder that a whole listing doesn't have any more (T77: the month was deleted on the iPhone).
/// Its files and its row stay, so it needs no reading and isn't new when it comes back; it just isn't shown.
/// <c>missing_since_utc</c> stays what a short listing left out. Additive column only.
/// </summary>
public sealed class Migration018IPhoneFolderAbsent : IDatabaseMigration
{
    public int Version => 18;

    public string Name => "iPhone folder absent";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        await using (var info = connection.CreateCommand("PRAGMA table_info(iphone_folders);", transaction))
        await using (var reader = await info.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(reader.GetOrdinal("name")), "absent_since_utc", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        await using var alter = connection.CreateCommand("ALTER TABLE iphone_folders ADD COLUMN absent_since_utc TEXT NULL;", transaction);
        await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
