using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class SqliteConnectionFactory : IDatabaseConnectionFactory
{
    /// <summary>
    /// T137: how long a statement waits for another write of the catalog to finish before SQLite answers "database is
    /// locked". Pearl's own writes share the library lock inside the process (it is reentrant), so two of them (a folder
    /// walk and "Remove folder", the background and a person's action) meet only here: SQLite lets one write at a time
    /// and the others queue. The longest write Pearl makes (a large folder leaving the library) takes seconds; with the
    /// earlier 5 s a write queued behind it failed and the person read "database is locked".
    /// </summary>
    public static TimeSpan BusyWait { get; } = TimeSpan.FromSeconds(60);

    public SqliteConnection CreateConnection(LibraryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        PerformanceCounters.DbConnectionOpened();

        var databaseFile = Path.GetFullPath(paths.DatabaseFile);
        var root = EnsureTrailingSeparator(Path.GetFullPath(paths.Root));

        if (!databaseFile.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Database file must be inside the selected Pearl Photos library root.");
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFile,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = (int)BusyWait.TotalSeconds
        };

        return new SqliteConnection(builder.ToString());
    }

    private static string EnsureTrailingSeparator(string path)
        => path.EndsWith(Path.DirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
}
