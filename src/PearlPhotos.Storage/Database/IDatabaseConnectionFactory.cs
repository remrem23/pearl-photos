using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IDatabaseConnectionFactory
{
    SqliteConnection CreateConnection(LibraryPaths paths);
}
