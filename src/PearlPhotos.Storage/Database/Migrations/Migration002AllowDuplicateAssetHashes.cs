using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public sealed class Migration002AllowDuplicateAssetHashes : IDatabaseMigration
{
    public int Version => 2;

    public string Name => "Allow duplicate asset content hashes";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        foreach (var statement in Statements)
        {
            await using var command = connection.CreateCommand(statement, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static readonly string[] Statements =
    [
        "DROP INDEX IF EXISTS idx_asset_hashes_hash_type_value;",
        "CREATE INDEX IF NOT EXISTS idx_asset_hashes_hash_type_value ON asset_hashes(hash_type, hash_value);"
    ];
}
