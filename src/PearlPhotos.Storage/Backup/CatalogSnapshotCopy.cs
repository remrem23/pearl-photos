using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// The one place a catalog is copied with SQLite's backup API (backups, the manifest's checksum). A write in progress
/// does not stop a copy (the catalog is in WAL mode), but for short moments no reader can get in: when the last
/// connection closes and checkpoints, or the next one recovers the WAL. SQLite's backup then answers "busy" at once,
/// so the copy tries again here. Between tries it holds no lock on the catalog, and a failed try leaves the destination
/// to be overwritten by the next one.
/// </summary>
public static class CatalogSnapshotCopy
{
    /// <summary>Long enough for any checkpoint Pearl makes; a catalog held longer is reported as busy.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(20);

    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    public static async Task CopyAsync(SqliteConnection source, SqliteConnection destination, TimeSpan maxWait, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        var waited = Stopwatch.StartNew();
        var pause = TimeSpan.FromMilliseconds(25);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                source.BackupDatabase(destination);
                return;
            }
            catch (SqliteException ex) when (IsBusy(ex) && waited.Elapsed < maxWait)
            {
                await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
                pause = TimeSpan.FromMilliseconds(Math.Min(pause.TotalMilliseconds * 2, 500));
            }
        }
    }

    /// <summary>By the primary code: extended ones such as SQLITE_BUSY_RECOVERY (261) count too.</summary>
    public static bool IsBusy(SqliteException exception) => (exception.SqliteErrorCode & 0xFF) is SqliteBusy or SqliteLocked;
}
