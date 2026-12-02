using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public sealed class DatabaseMigrationRunner
{
    private readonly IReadOnlyList<IDatabaseMigration> migrations;

    public DatabaseMigrationRunner(IReadOnlyList<IDatabaseMigration> migrations)
    {
        this.migrations = migrations.OrderBy(migration => migration.Version).ToArray();
    }

    public int LatestVersion => migrations.Count == 0 ? 0 : migrations[^1].Version;

    public IReadOnlyList<IDatabaseMigration> Migrations => migrations;

    public async Task ApplyMigrationsAsync(SqliteConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        await EnsureMigrationTableAsync(connection, cancellationToken).ConfigureAwait(false);

        foreach (var migration in migrations)
        {
            if (await IsMigrationAppliedAsync(connection, migration.Version, null, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (await IsMigrationAppliedAsync(connection, migration.Version, (SqliteTransaction)transaction, cancellationToken).ConfigureAwait(false))
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                await migration.ApplyAsync(connection, (SqliteTransaction)transaction, cancellationToken).ConfigureAwait(false);

                await using var insert = connection.CreateCommand(
                    """
                    INSERT INTO schema_migrations (version, name, applied_at_utc)
                    VALUES ($version, $name, $applied_at_utc);
                    """,
                    (SqliteTransaction)transaction);
                insert.AddParameter("$version", migration.Version);
                insert.AddParameter("$name", migration.Name);
                insert.AddParameter("$applied_at_utc", SqliteValue.ToUtcString(DateTimeOffset.UtcNow));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw;
            }
        }
    }

    public async Task<IReadOnlyList<IDatabaseMigration>> GetPendingMigrationsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureMigrationTableAsync(connection, cancellationToken).ConfigureAwait(false);
        var appliedVersions = await GetAppliedVersionsAsync(connection, cancellationToken).ConfigureAwait(false);
        return migrations
            .Where(migration => !appliedVersions.Contains(migration.Version))
            .ToArray();
    }

    public async Task<int> GetCurrentVersionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await EnsureMigrationTableAsync(connection, cancellationToken).ConfigureAwait(false);
        var appliedVersions = await GetAppliedVersionsAsync(connection, cancellationToken).ConfigureAwait(false);
        return appliedVersions.Count == 0 ? 0 : appliedVersions.Max();
    }

    private static async Task EnsureMigrationTableAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                applied_at_utc TEXT NOT NULL
            );
            """);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<HashSet<int>> GetAppliedVersionsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var versions = new HashSet<int>();
        await using var command = connection.CreateCommand("SELECT version FROM schema_migrations ORDER BY version;");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private static async Task<bool> IsMigrationAppliedAsync(
        SqliteConnection connection,
        int version,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand(
            "SELECT 1 FROM schema_migrations WHERE version = $version LIMIT 1;",
            transaction);
        command.AddParameter("$version", version);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is not null;
    }
}
