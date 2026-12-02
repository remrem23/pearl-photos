using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v15: <c>health_checks</c> keeps the result of the latest Library Health check of each depth (Quick, Deep),
/// so the status survives a restart ("Checked today 14:02" instead of "Never"). Additive only; no existing row changes.
/// </summary>
public sealed class Migration015HealthChecks : IDatabaseMigration
{
    public int Version => 15;

    public string Name => "Library health results";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand(
            """
            CREATE TABLE IF NOT EXISTS health_checks (
                depth TEXT PRIMARY KEY,
                checked_at_utc TEXT NOT NULL,
                overall TEXT NOT NULL,
                elapsed_ms INTEGER NOT NULL,
                report_json TEXT NOT NULL
            );
            """,
            transaction);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
