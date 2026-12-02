using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v21 (T127): iPhone imports may go into a folder inside a library folder (D:\Photo\iPhone while D:\Photo is in
/// the library). <c>library_folders.import_subfolder</c> is that folder, relative to the library folder; imported files
/// belong to the library folder with that path, so its walk knows them. Additive column only.
/// </summary>
public sealed class Migration021ImportSubfolder : IDatabaseMigration
{
    public int Version => 21;

    public string Name => "Import subfolder";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        await using (var info = connection.CreateCommand("PRAGMA table_info(library_folders);", transaction))
        await using (var reader = await info.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(reader.GetOrdinal("name")), "import_subfolder", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        await using var alter = connection.CreateCommand("ALTER TABLE library_folders ADD COLUMN import_subfolder TEXT NULL;", transaction);
        await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
