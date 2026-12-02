using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public abstract class SqliteRepositoryBase
{
    private readonly LibraryPaths paths;
    private readonly IDatabaseConnectionFactory connectionFactory;

    protected SqliteRepositoryBase(LibraryPaths paths, IDatabaseConnectionFactory? connectionFactory = null)
    {
        this.paths = paths;
        this.connectionFactory = connectionFactory ?? new SqliteConnectionFactory();
    }

    /// <summary>T154: a shorter wait for another holder than <see cref="SqliteConnectionFactory.BusyWait"/> (null: that one).</summary>
    protected TimeSpan? BusyWait { get; init; }

    protected LibraryPaths Paths => paths;

    protected async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection(paths);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await connection.EnableForeignKeysAsync(cancellationToken, BusyWait).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            // Cancelled or failed between open and first use: close the file handle now instead of leaving it
            // to the finalizer (an open handle keeps the library database locked on Windows).
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
