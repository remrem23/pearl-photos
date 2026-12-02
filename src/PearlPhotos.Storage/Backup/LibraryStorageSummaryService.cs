using Microsoft.Data.Sqlite;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface ILibraryStorageSummaryService
{
    Task<LibraryStorageSummary> GetStorageSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Library paths, folder sizes and a few counts for the Settings page. It checks nothing: Library Health is
/// <c>LibraryHealthReportService</c>, run through <c>LibraryHealthMonitor</c>.
/// </summary>
public sealed class LibraryStorageSummaryService : ILibraryStorageSummaryService
{
    private readonly IDatabaseConnectionFactory connectionFactory;

    public LibraryStorageSummaryService(IDatabaseConnectionFactory? connectionFactory = null)
    {
        this.connectionFactory = connectionFactory ?? new SqliteConnectionFactory();
    }

    public async Task<LibraryStorageSummary> GetStorageSummaryAsync(
        LibraryPaths paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var databaseExists = File.Exists(paths.DatabaseFile);

        return new LibraryStorageSummary(
            LibraryRoot: paths.Root,
            OriginalsPath: paths.Originals,
            DatabasePath: paths.Database,
            CachePath: paths.Cache,
            ThumbnailCachePath: paths.ThumbnailCache,
            SidecarsPath: paths.Sidecars,
            LogsPath: paths.Logs,
            TrashPath: paths.Trash,
            DatabaseFilePath: paths.DatabaseFile,
            ManifestFilePath: paths.ManifestFile,
            DatabaseSizeBytes: databaseExists ? new FileInfo(paths.DatabaseFile).Length : 0,
            OriginalsSizeBytes: Directory.Exists(paths.Originals) ? GetDirectorySize(paths.Originals, cancellationToken) : null,
            ThumbnailCacheSizeBytes: Directory.Exists(paths.ThumbnailCache) ? GetDirectorySize(paths.ThumbnailCache, cancellationToken) : null,
            SidecarsSizeBytes: Directory.Exists(paths.Sidecars) ? GetDirectorySize(paths.Sidecars, cancellationToken) : null,
            // T126: only folders in the library now (a removed folder's records no longer count).
            AssetCount: databaseExists ? await CountAsync(paths, $"SELECT COUNT(*) FROM assets a WHERE {LibraryFolderSql.InActiveFolder("a")};", cancellationToken).ConfigureAwait(false) : 0,
            TrashCount: databaseExists ? await CountAsync(paths, "SELECT COUNT(*) FROM trash_items;", cancellationToken).ConfigureAwait(false) : 0,
            PendingJobsCount: databaseExists ? await CountAsync(paths, "SELECT COUNT(*) FROM jobs WHERE status IN ('Pending', 'Retrying');", cancellationToken).ConfigureAwait(false) : 0,
            FailedJobsCount: databaseExists ? await CountAsync(paths, "SELECT COUNT(*) FROM jobs WHERE status = 'Failed';", cancellationToken).ConfigureAwait(false) : 0,
            MediaFilesSizeBytes: databaseExists ? await SumAsync(paths, $"SELECT COALESCE(SUM(a.file_size), 0) FROM assets a WHERE a.is_deleted = 0 AND a.deleted_permanently_at_utc IS NULL AND {LibraryFolderSql.InActiveFolder("a")};", cancellationToken).ConfigureAwait(false) : 0);
    }

    private async Task<long> SumAsync(LibraryPaths paths, string sql, CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.CreateConnection(paths);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(sql);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(value);
    }

    private async Task<int> CountAsync(LibraryPaths paths, string sql, CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.CreateConnection(paths);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand(sql);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value);
    }

    private static long GetDirectorySize(string path, CancellationToken cancellationToken)
    {
        long size = 0;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                size += new FileInfo(file).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileNotFoundException)
            {
                // The summary is informational; an unreadable file is left out of the total.
            }
        }

        return size;
    }
}
