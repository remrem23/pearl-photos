using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v14: groundwork for finding exact duplicates across the whole library.
/// <list type="bullet">
/// <item><c>asset_hashes.source_size</c> / <c>source_mtime_ticks</c>: the file's size and modification time when a
/// background hash was computed. NULL marks a hash written by a managed import (see <see cref="DuplicateHashSql"/> for
/// when a hash counts as current).</item>
/// <item><c>idx_assets_file_size</c>: finds files whose size matches another file (duplicate candidates).</item>
/// <item><c>idx_asset_hashes_type_value_asset</c>: groups assets by hash without reading the table.</item>
/// <item><c>duplicate_dismissals</c>: for a later "keep all" decision on a duplicate group; empty until then.</item>
/// </list>
/// Additive only; no media file is touched and no existing row changes.
/// </summary>
public sealed class Migration014DuplicateHashes : IDatabaseMigration
{
    public int Version => 14;

    public string Name => "Duplicate hash fingerprints";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = connection.CreateCommand("PRAGMA table_info(asset_hashes);", transaction))
        await using (var reader = await info.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                existing.Add(reader.GetString(reader.GetOrdinal("name")));
            }
        }

        foreach (var column in new[] { "source_size", "source_mtime_ticks" })
        {
            if (!existing.Contains(column))
            {
                await using var alter = connection.CreateCommand($"ALTER TABLE asset_hashes ADD COLUMN {column} INTEGER NULL;", transaction);
                await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var statement in Statements)
        {
            await using var command = connection.CreateCommand(statement, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static readonly string[] Statements =
    [
        "CREATE INDEX IF NOT EXISTS idx_assets_file_size ON assets(file_size);",
        "CREATE INDEX IF NOT EXISTS idx_asset_hashes_type_value_asset ON asset_hashes(hash_type, hash_value, asset_id);",
        """
        CREATE TABLE IF NOT EXISTS duplicate_dismissals (
            hash_value TEXT PRIMARY KEY,
            member_count INTEGER NOT NULL,
            dismissed_at_utc TEXT NOT NULL
        );
        """
    ];
}
