using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v19 (T08): a search index, so "дача" finds "Дача" and "ДАЧА" and a search reads an index instead of every
/// row of the library. Additive: two new tables and triggers; no existing row or column changes.
/// <list type="bullet">
/// <item><c>asset_search</c>: one row per asset with its searchable text (file names, camera, lens, format), ё written
/// as е. Triggers keep it when an asset is renamed or removed and when its metadata is written; new assets come in
/// batches (<see cref="CatalogSearch.CatchUpAsync(PearlPhotos.Core.LibraryPaths, Func{Func{Task}, CancellationToken, Task}?, CancellationToken)"/>).
/// Its own <c>row_id</c> is an INTEGER PRIMARY KEY, which a VACUUM never renumbers.</item>
/// <item><c>asset_search_fts</c>: an FTS5 trigram index over that text (case-insensitive for all of Unicode). A
/// search of 3 or more letters reads it; a shorter one reads the narrow <c>asset_search</c> table (see
/// <see cref="CatalogSearch"/>).</item>
/// </list>
/// Measured on a 106k catalog: the migration ~2 s; a search 16–70 ms instead of ~340 ms.
/// </summary>
public sealed class Migration019SearchIndex : IDatabaseMigration
{
    public int Version => 19;

    public string Name => "Search index";

    /// <summary>The searchable text of the asset <c>a</c> with its metadata <c>am</c> (LEFT JOIN), ё folded to е.</summary>
    internal const string BodySql =
        """
        replace(replace(
            a.original_filename || char(10) || a.library_filename
            || char(10) || ifnull(am.camera_make, '') || char(10) || ifnull(am.camera_model, '')
            || char(10) || ifnull(am.lens_model, '') || char(10) || ifnull(am.format, ''),
            'ё', 'е'), 'Ё', 'Е')
        """;

    /// <summary>Writes the search text of one asset (<paramref name="assetIdSql"/>); unchanged text writes nothing.</summary>
    private static string UpsertSql(string assetIdSql)
        => $"""
            INSERT INTO asset_search (asset_id, body)
            SELECT a.id, {BodySql}
            FROM assets a
            LEFT JOIN asset_metadata am ON am.asset_id = a.id
            WHERE a.id = {assetIdSql}
            ON CONFLICT(asset_id) DO UPDATE SET body = excluded.body WHERE asset_search.body IS NOT excluded.body;
            """;

    internal static IReadOnlyList<string> Statements { get; } =
    [
        """
        CREATE TABLE IF NOT EXISTS asset_search (
            row_id INTEGER PRIMARY KEY,
            asset_id TEXT NOT NULL UNIQUE,
            body TEXT NOT NULL
        );
        """,
        """
        CREATE VIRTUAL TABLE IF NOT EXISTS asset_search_fts USING fts5(
            body,
            content = 'asset_search',
            content_rowid = 'row_id',
            tokenize = 'trigram case_sensitive 0'
        );
        """,
        $"""
        INSERT INTO asset_search (asset_id, body)
        SELECT a.id, {BodySql}
        FROM assets a
        LEFT JOIN asset_metadata am ON am.asset_id = a.id
        WHERE 1 = 1
        ON CONFLICT(asset_id) DO UPDATE SET body = excluded.body;
        """,
        "INSERT INTO asset_search_fts (asset_search_fts) VALUES ('rebuild');",
        // The index follows asset_search (the external-content pattern of the SQLite FTS5 documentation).
        """
        CREATE TRIGGER IF NOT EXISTS asset_search_fts_ai AFTER INSERT ON asset_search BEGIN
            INSERT INTO asset_search_fts (rowid, body) VALUES (new.row_id, new.body);
        END;
        """,
        """
        CREATE TRIGGER IF NOT EXISTS asset_search_fts_ad AFTER DELETE ON asset_search BEGIN
            INSERT INTO asset_search_fts (asset_search_fts, rowid, body) VALUES ('delete', old.row_id, old.body);
        END;
        """,
        """
        CREATE TRIGGER IF NOT EXISTS asset_search_fts_au AFTER UPDATE ON asset_search BEGIN
            INSERT INTO asset_search_fts (asset_search_fts, rowid, body) VALUES ('delete', old.row_id, old.body);
            INSERT INTO asset_search_fts (rowid, body) VALUES (new.row_id, new.body);
        END;
        """,
        // asset_search follows renamed and removed assets and their metadata. New assets have no trigger: a trigger per
        // new row made the first walk of 106k files 24 s slower; they are written in batches instead
        // (CatalogSearch.CatchUpAsync, at the end of a walk and before a search), ~4x cheaper.
        $"""
        CREATE TRIGGER IF NOT EXISTS asset_search_assets_au AFTER UPDATE OF id, original_filename, library_filename ON assets BEGIN
            DELETE FROM asset_search WHERE asset_id = old.id AND old.id IS NOT new.id;
            {UpsertSql("new.id")}
        END;
        """,
        """
        CREATE TRIGGER IF NOT EXISTS asset_search_assets_ad AFTER DELETE ON assets BEGIN
            DELETE FROM asset_search WHERE asset_id = old.id;
        END;
        """,
        $"""
        CREATE TRIGGER IF NOT EXISTS asset_search_metadata_ai AFTER INSERT ON asset_metadata BEGIN
            {UpsertSql("new.asset_id")}
        END;
        """,
        $"""
        CREATE TRIGGER IF NOT EXISTS asset_search_metadata_au AFTER UPDATE OF asset_id, camera_make, camera_model, lens_model, format ON asset_metadata BEGIN
            {UpsertSql("old.asset_id")}
            {UpsertSql("new.asset_id")}
        END;
        """,
        $"""
        CREATE TRIGGER IF NOT EXISTS asset_search_metadata_ad AFTER DELETE ON asset_metadata BEGIN
            {UpsertSql("old.asset_id")}
        END;
        """
    ];

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        foreach (var sql in Statements)
        {
            await using var command = connection.CreateCommand(sql, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
