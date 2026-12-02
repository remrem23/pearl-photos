using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace PearlPhotos.Core;

/// <summary>
/// T125: which file Pearl's background work is on when one takes long. Reading a file's details or making its thumbnail
/// is registered here; one still busy after <see cref="Threshold"/> goes to the work log (when it passes the mark and when
/// it ends) and Library health shows it. Only the file's name is kept, never its folder.
/// </summary>
public static class LongWork
{
    /// <summary>A file taking longer than this is worth a line in the log and in Library health.</summary>
    public static readonly TimeSpan Threshold = TimeSpan.FromSeconds(30);

    private static readonly ConcurrentDictionary<long, Entry> Running = new();
    private static long nextId;

    /// <summary>
    /// Marks the start of <paramref name="work"/> ("details", "thumbnail") on the file named <paramref name="fileName"/>;
    /// dispose the result when it ends.
    /// </summary>
    public static IDisposable Begin(string work, string? fileName)
    {
        var id = Interlocked.Increment(ref nextId);
        var entry = new Entry(work, string.IsNullOrWhiteSpace(fileName) ? "?" : Path.GetFileName(fileName), Stopwatch.StartNew());
        Running[id] = entry;
        entry.Timer = new Timer(
            _ => PearlLog.Info("background", string.Create(CultureInfo.InvariantCulture, $"{entry.Work} of {entry.Name}: still busy after {Threshold.TotalSeconds:0} s.")),
            null,
            Threshold,
            Timeout.InfiniteTimeSpan);
        return new Handle(id);
    }

    /// <summary>The work running longest, when it has run at least <see cref="Threshold"/>; null otherwise.</summary>
    public static (string Work, string FileName, TimeSpan Elapsed)? Longest()
    {
        Entry? longest = null;
        foreach (var entry in Running.Values)
        {
            if (longest is null || entry.Clock.Elapsed > longest.Clock.Elapsed)
            {
                longest = entry;
            }
        }

        return longest is { } found && found.Clock.Elapsed >= Threshold ? (found.Work, found.Name, found.Clock.Elapsed) : null;
    }

    private sealed class Entry(string work, string name, Stopwatch clock)
    {
        public string Work { get; } = work;

        public string Name { get; } = name;

        public Stopwatch Clock { get; } = clock;

        public Timer? Timer { get; set; }
    }

    private sealed class Handle(long id) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0 || !Running.TryRemove(id, out var entry))
            {
                return;
            }

            entry.Timer?.Dispose();
            if (entry.Clock.Elapsed >= Threshold)
            {
                PearlLog.Info("background", string.Create(CultureInfo.InvariantCulture, $"{entry.Work} of {entry.Name}: done after {entry.Clock.Elapsed.TotalSeconds:0} s."));
            }
        }
    }
}
