using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T128 (the owner: "the line at the bottom left ended, and Pearl kept the processor at 30–60 % for minutes and nothing
/// was shown"): every piece of background work says itself here, with its "N of M", and goes when it ends. The line at
/// the bottom left, the tray and Interface's panel read this list; empty means Pearl does nothing in the background.
/// The time left comes from the pace so far; the file in work is named when it takes longer than 30 s.
/// </summary>
public sealed class BackgroundActivityFeed : IBackgroundActivityFeed
{
    /// <summary>The kinds, in the order the list shows them (the person's own actions first, then the long ones).</summary>
    public static class Kinds
    {
        public const string FolderWalk = "FolderWalk";
        public const string Details = "Details";
        public const string Previews = "Previews";
        public const string PreviewsImprove = "PreviewsImprove";
        public const string Duplicates = "Duplicates";
        public const string LivePhotos = "LivePhotos";
        public const string Checks = "Checks";
        public const string Health = "Health";
        public const string SearchIndex = "SearchIndex";
        public const string CatalogCopy = "CatalogCopy";
        public const string FolderCleanup = "FolderCleanup";
        public const string Backups = "Backups";

        /// <summary>T172: a folder leaving the library ("Remove" in Settings → Library).</summary>
        public const string FolderRemoval = "FolderRemoval";

        /// <summary>T180: the copies of the groups ticked on Duplicates leaving, group after group.</summary>
        public const string DuplicatesRemoval = "DuplicatesRemoval";

        internal static readonly string[] Order = [FolderRemoval, DuplicatesRemoval, FolderWalk, Details, Previews, PreviewsImprove, Duplicates, LivePhotos, Checks, Health, SearchIndex, CatalogCopy, FolderCleanup, Backups];
    }

    /// <summary>A file in work is named once it has taken this long.</summary>
    public static readonly TimeSpan SlowItem = TimeSpan.FromSeconds(30);

    /// <summary>The time left is said once the pace is known (this long after the start, and some progress).</summary>
    public static readonly TimeSpan PaceKnownAfter = TimeSpan.FromSeconds(5);

    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Action<bool> setPaused;
    private readonly Func<bool> isPaused;
    private readonly Func<DateTimeOffset> clock;

    /// <param name="setPaused">Pauses or resumes all background work (the view model's switch).</param>
    /// <param name="isPaused">Whether it is paused now.</param>
    public BackgroundActivityFeed(Action<bool> setPaused, Func<bool> isPaused, Func<DateTimeOffset>? clock = null)
    {
        this.setPaused = setPaused;
        this.isPaused = isPaused;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public event EventHandler? Changed;

    /// <summary>The default titles of the kinds (in the language Pearl speaks).</summary>
    public static string TitleOf(string kind) => kind switch
    {
        Kinds.FolderWalk => Strings.Activity_FolderWalk,
        Kinds.Details => Strings.Activity_Details,
        Kinds.Previews => Strings.Activity_Previews,
        Kinds.PreviewsImprove => Strings.Activity_PreviewsImprove,
        Kinds.Duplicates => Strings.Activity_Duplicates,
        Kinds.LivePhotos => Strings.Activity_LivePhotos,
        Kinds.Checks => Strings.Activity_Checks,
        Kinds.Health => Strings.Activity_Health,
        Kinds.SearchIndex => Strings.Activity_SearchIndex,
        Kinds.CatalogCopy => Strings.Activity_CatalogCopy,
        Kinds.FolderCleanup => Strings.Activity_FolderCleanup,
        Kinds.Backups => Strings.Activity_Backups,
        Kinds.FolderRemoval => Strings.Activity_FolderRemoval,
        Kinds.DuplicatesRemoval => Strings.Activity_DuplicatesRemoval,
        _ => kind
    };

    /// <summary>A piece of work moved (or started). <paramref name="total"/> 0: not counted (only "in work").</summary>
    public void Report(string kind, long done, long total, string? currentItem = null, string? title = null)
    {
        var now = clock();
        var changed = false;
        lock (gate)
        {
            if (!entries.TryGetValue(kind, out var entry))
            {
                entries[kind] = new Entry(title ?? TitleOf(kind), done, total, now, done, currentItem, now);
                changed = true;
            }
            else
            {
                if (done < entry.Done || total != entry.Total && done == 0)
                {
                    // A new round (counting again from the start): the pace starts over.
                    entry.StartedAt = now;
                    entry.StartDone = done;
                }

                changed = entry.Done != done || entry.Total != total || !string.Equals(entry.Title, title ?? entry.Title, StringComparison.Ordinal)
                          || !string.Equals(entry.CurrentItem, currentItem, StringComparison.Ordinal);
                if (!string.Equals(entry.CurrentItem, currentItem, StringComparison.Ordinal))
                {
                    entry.CurrentItem = currentItem;
                    entry.CurrentSince = now;
                }

                entry.Done = done;
                entry.Total = total;
                entry.Title = title ?? entry.Title;
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The work ended: it leaves the list.</summary>
    public void Complete(string kind)
    {
        bool removed;
        lock (gate)
        {
            removed = entries.Remove(kind);
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsEmpty
    {
        get
        {
            lock (gate)
            {
                return entries.Count == 0;
            }
        }
    }

    public IReadOnlyList<BackgroundActivity> Snapshot()
    {
        var now = clock();
        var paused = isPaused();
        lock (gate)
        {
            return entries
                .OrderBy(pair => Array.IndexOf(Kinds.Order, pair.Key) is var index and >= 0 ? index : int.MaxValue)
                .Select(pair => new BackgroundActivity(
                    pair.Key,
                    pair.Value.Title,
                    pair.Value.Done,
                    pair.Value.Total,
                    paused ? null : Remaining(pair.Value, now),
                    paused,
                    pair.Value.CurrentItem is { } item && now - pair.Value.CurrentSince >= SlowItem ? item : null))
                .ToList();
        }
    }

    public void PauseAll()
    {
        setPaused(true);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ResumeAll()
    {
        setPaused(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>"Ищу дубликаты: 1 200 из 5 000" (or the title alone when the work is not counted).</summary>
    public static string Line(BackgroundActivity activity)
        => activity.Total > 0
            ? PearlText.Format(Strings.Activity_Line, activity.Title, PearlText.Format(Strings.Library_CountOfTotal, activity.Done, activity.Total))
            : activity.Title;

    private static TimeSpan? Remaining(Entry entry, DateTimeOffset now)
    {
        var elapsed = now - entry.StartedAt;
        var progressed = entry.Done - entry.StartDone;
        if (entry.Total <= 0 || elapsed < PaceKnownAfter || progressed <= 0)
        {
            return null;
        }

        var left = Math.Max(0, entry.Total - entry.Done);
        return TimeSpan.FromSeconds(Math.Ceiling(left * elapsed.TotalSeconds / progressed));
    }

    private sealed class Entry(string title, long done, long total, DateTimeOffset startedAt, long startDone, string? currentItem, DateTimeOffset currentSince)
    {
        public string Title { get; set; } = title;

        public long Done { get; set; } = done;

        public long Total { get; set; } = total;

        public DateTimeOffset StartedAt { get; set; } = startedAt;

        public long StartDone { get; set; } = startDone;

        public string? CurrentItem { get; set; } = currentItem;

        public DateTimeOffset CurrentSince { get; set; } = currentSince;
    }
}
