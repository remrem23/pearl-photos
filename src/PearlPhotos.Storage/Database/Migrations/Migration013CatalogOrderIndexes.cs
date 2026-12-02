using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v13: indexes on the exact sort expression of the photo grid (<see cref="LogicalAssetSql.DisplayDate"/>),
/// so a page, a date jump or the viewer's next/previous walks an index instead of sorting the whole library on every
/// query. Measured on a 50k catalog: first page 349 → 0.2 ms, a page in the middle 725 → 24 ms. Indexes only; no
/// data changes.
/// </summary>
public sealed class Migration013CatalogOrderIndexes : IDatabaseMigration
{
    public int Version => 13;

    public string Name => "Catalog display-order indexes";

    public static string DisplayOrderIndexSql
        => $"CREATE INDEX IF NOT EXISTS idx_assets_display_order ON assets(is_deleted, is_hidden, {LogicalAssetSql.DisplayDateColumn} DESC, imported_at_utc DESC, id DESC);";

    public static string ImportedOrderIndexSql
        => $"CREATE INDEX IF NOT EXISTS idx_assets_imported_display_order ON assets(is_deleted, is_hidden, imported_at_utc DESC, {LogicalAssetSql.DisplayDateColumn} DESC, id DESC);";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        foreach (var sql in new[] { DisplayOrderIndexSql, ImportedOrderIndexSql })
        {
            await using var command = connection.CreateCommand(sql, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
