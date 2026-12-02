using PearlPhotos.Core;

namespace PearlPhotos.Storage;

/// <summary>
/// Shares one <see cref="LibrarySession"/> per library inside a process. The desktop app has one window per process,
/// so "another Pearl Photos window" is always another process and is still refused by the session lock; code in the
/// same process that opens the library again (switching back to it, view-model tests) reuses the session.
/// </summary>
public static class LibrarySessionRegistry
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, Entry> Sessions = new(StringComparer.OrdinalIgnoreCase);

    public static LibrarySession Acquire(LibraryPaths paths, LibrarySessionService? service = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var key = Path.GetFullPath(paths.Root);
        lock (Sync)
        {
            if (Sessions.TryGetValue(key, out var entry))
            {
                entry.Count++;
                return entry.Session;
            }

            var session = (service ?? new LibrarySessionService()).Begin(paths);
            Sessions[key] = new Entry(session);
            return session;
        }
    }

    /// <summary>Releases one use; the last release records a clean close and frees the library.</summary>
    public static void Release(LibraryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var key = Path.GetFullPath(paths.Root);
        lock (Sync)
        {
            if (!Sessions.TryGetValue(key, out var entry))
            {
                return;
            }

            entry.Count--;
            if (entry.Count <= 0)
            {
                Sessions.Remove(key);
                entry.Session.CloseCleanly();
            }
        }
    }

    /// <summary>Records a clean close for the library at <paramref name="libraryRoot"/>, whatever its use count.</summary>
    public static void Close(string libraryRoot)
    {
        var key = Path.GetFullPath(libraryRoot);
        lock (Sync)
        {
            if (Sessions.Remove(key, out var entry))
            {
                entry.Session.CloseCleanly();
            }
        }
    }

    /// <summary>Records a clean close for every session of this process (application exit).</summary>
    public static void CloseAll()
    {
        lock (Sync)
        {
            foreach (var entry in Sessions.Values)
            {
                entry.Session.CloseCleanly();
            }

            Sessions.Clear();
        }
    }

    private sealed class Entry(LibrarySession session)
    {
        public LibrarySession Session { get; } = session;

        public int Count { get; set; } = 1;
    }
}
