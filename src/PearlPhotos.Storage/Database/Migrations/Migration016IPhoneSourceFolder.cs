using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v16: each scanned iPhone item keeps the folder it was in ("Internal Storage/202501__"). An iPhone numbers its
/// objects anew on every connection (T73a: after a replug the old number often names another file), so an import after
/// a reconnect finds the file again by folder, name and size instead of trusting the number (T75). Additive column only.
/// </summary>
public sealed class Migration016IPhoneSourceFolder : IDatabaseMigration
{
    public int Version => 16;

    public string Name => "iPhone item folder";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        await using (var info = connection.CreateCommand("PRAGMA table_info(import_session_items);", transaction))
        await using (var reader = await info.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(reader.GetOrdinal("name")), "source_folder", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        await using var alter = connection.CreateCommand("ALTER TABLE import_session_items ADD COLUMN source_folder TEXT NULL;", transaction);
        await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
