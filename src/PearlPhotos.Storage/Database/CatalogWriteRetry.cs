using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// T137: "database is locked" never reaches the person. A catalog write already waits <see cref="SqliteConnectionFactory.BusyWait"/>
/// for another write; if the catalog is still busy after that (another program holds it, a write far longer than any of
/// Pearl's own), the write is made again after a pause instead of failing, a few times. A write that fails this way
/// changed nothing: Pearl's writes are transactions, and SQLite answers "busy" before it lets one start or commit.
/// </summary>
public static class CatalogWriteRetry
{
    /// <summary>Attempts in all, the first one included.</summary>
    public const int Attempts = 3;

    /// <summary>The pause before the next attempt (tests make it short).</summary>
    public static TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(2);

    public static async Task<T> RunAsync<T>(string owner, Func<Task<T>> write, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(write);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await write().ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < Attempts && StorageErrors.IsCatalogBusy(ex) && !cancellationToken.IsCancellationRequested)
            {
                PearlLog.Warning("catalog", FormattableString.Invariant($"The catalog was busy for \"{owner}\" (attempt {attempt} of {Attempts}); trying again in {Pause.TotalSeconds:0.#} s."), ex);
                await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static Task RunAsync(string owner, Func<Task> write, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(write);
        return RunAsync<bool>(owner, async () =>
        {
            await write().ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }
}
