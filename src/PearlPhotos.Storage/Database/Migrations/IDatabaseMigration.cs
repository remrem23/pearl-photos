using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

public interface IDatabaseMigration
{
    int Version { get; }

    string Name { get; }

    Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default);
}
