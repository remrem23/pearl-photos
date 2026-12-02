using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Workers;

/// <summary>
/// Moves to the Windows Recycle Bin that did not finish in time: the Shell may still be working on them after Pearl
/// stopped waiting and released the library write lock. While one is open for a library, no other copy of that library
/// goes to the Windows Recycle Bin and the copies it involves can be neither kept nor removed; when it finishes, its result
/// is recorded and it closes. Kept for the life of the Pearl process.
/// </summary>
public static class PendingRecycleOperations
{
    /// <summary>Shown on the Duplicates screen while a late move is still open.</summary>
    public static string BusyMessage => Strings.DuplicateRemoval_RecycleBinBusy;

    private static readonly object Gate = new();
    private static readonly List<Entry> Entries = [];

    private sealed record Entry(string LibraryKey, IReadOnlySet<string> AssetIds, Task Completion);

    public static bool HasPending(LibraryPaths paths)
    {
        lock (Gate)
        {
            return Entries.Any(entry => entry.LibraryKey == Key(paths));
        }
    }

    public static bool Involves(LibraryPaths paths, string assetId)
    {
        lock (Gate)
        {
            return Entries.Any(entry => entry.LibraryKey == Key(paths) && entry.AssetIds.Contains(assetId));
        }
    }

    /// <summary>Completes when every open operation of this library has finished and been recorded (for tests and shutdown).</summary>
    public static Task WhenAllFinishedAsync(LibraryPaths paths)
    {
        lock (Gate)
        {
            return Task.WhenAll(Entries.Where(entry => entry.LibraryKey == Key(paths)).Select(entry => entry.Completion));
        }
    }

    /// <summary>Opens an operation; <paramref name="record"/> runs once the Shell has finished, then the operation closes.</summary>
    internal static void Track(LibraryPaths paths, IEnumerable<string> assetIds, Task<IReadOnlyList<RecycleOutcome>> late, Func<IReadOnlyList<RecycleOutcome>, Task> record)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entry = new Entry(Key(paths), assetIds.ToHashSet(StringComparer.Ordinal), completion.Task);
        lock (Gate)
        {
            Entries.Add(entry);
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await record(await late.ConfigureAwait(false)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Recording is best effort; the next folder check brings the catalog in line with the disk anyway.
            }
            finally
            {
                lock (Gate)
                {
                    Entries.Remove(entry);
                }

                completion.TrySetResult();
            }
        });
    }

    private static string Key(LibraryPaths paths) => Path.GetFullPath(paths.Root).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
}
