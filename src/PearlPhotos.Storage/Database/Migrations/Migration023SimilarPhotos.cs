using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v23 (T158, D47–D48): "Similar photos". Additive: four new tables; no existing row or column changes (a backup
/// of the catalog is made before, as for every migration). No foreign keys to <c>assets</c>: a photo deleted for good
/// leaves a row nobody reads (every query joins the catalog), and never stands in the way of the deletion.
/// <list type="bullet">
/// <item><c>similar_fingerprints</c>: a photo's dHash and pHash (64 bits each, from its small thumbnail), the algorithm
/// that made them (a new one makes them again) and which thumbnail they come from; or why it takes no part
/// (<c>excluded</c>: video, screenshot, panorama, RAW beside its JPEG, unreadable).</item>
/// <item><c>similar_dismissals</c> and <c>similar_kept_apart</c>: "these are different" and "remove this frame from the
/// group", kept as pairs of photos that never meet in a group again, whatever the search finds later; each can be given
/// back.</item>
/// <item><c>similar_months</c>: a month's portion was gone through: when, how many kept and sent to Pearl's trash, and its
/// groups then (new groups since make it worth opening again).</item>
/// </list>
/// </summary>
public sealed class Migration023SimilarPhotos : IDatabaseMigration
{
    public int Version => 23;

    public string Name => "Similar photos";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        foreach (var sql in Statements)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal static readonly string[] Statements =
    [
        """
        CREATE TABLE IF NOT EXISTS similar_fingerprints (
            asset_id TEXT PRIMARY KEY,
            algorithm TEXT NOT NULL,
            dhash INTEGER NULL,
            phash INTEGER NULL,
            excluded TEXT NULL,
            thumbnail_key TEXT NULL,
            computed_at_utc TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS similar_dismissals (
            id TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            asset_ids TEXT NOT NULL,
            removed_asset_id TEXT NULL,
            created_at_utc TEXT NOT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS similar_kept_apart (
            asset_a TEXT NOT NULL,
            asset_b TEXT NOT NULL,
            dismissal_id TEXT NOT NULL,
            PRIMARY KEY (asset_a, asset_b, dismissal_id)
        );
        """,
        "CREATE INDEX IF NOT EXISTS idx_similar_kept_apart_dismissal ON similar_kept_apart(dismissal_id);",
        """
        CREATE TABLE IF NOT EXISTS similar_months (
            month_key TEXT PRIMARY KEY,
            reviewed_at_utc TEXT NOT NULL,
            kept INTEGER NOT NULL DEFAULT 0,
            trashed INTEGER NOT NULL DEFAULT 0,
            group_ids TEXT NOT NULL DEFAULT ''
        );
        """
    ];
}
