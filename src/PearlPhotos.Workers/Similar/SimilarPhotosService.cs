using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using PearlPhotos.Core;
using PearlPhotos.Media.Similar;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>
/// T158: the similar-photos engine (<see cref="ISimilarPhotosService"/>). A background pass makes the fingerprints of the
/// photos that have none (newest months first) from their small thumbnails, at low priority, two at a time, waiting while
/// paused, while the app is busy (an import) or while the person scrolls; it saves them in batches and finds the groups
/// again as it goes, so finished months can be gone through before the pass ends. Groups are kept in memory and found
/// again from the catalog when it changes (a minute at most) or after a decision.
/// </summary>
public sealed class SimilarPhotosService : ISimilarPhotosService
{
    /// <summary>T187: the search's progress goes out at most this often (a 100k library doesn't keep the page busy).</summary>
    internal static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(250);

    /// <summary>T187: groups are found again every this many photos, or this often, so they show while the search goes on.</summary>
    internal const int RegroupEveryPhotos = 2_000;

    internal static readonly TimeSpan RegroupEvery = TimeSpan.FromSeconds(3);

    /// <summary>About this long to look through one group (the mock's "12 groups, about 3 minutes").</summary>
    public static readonly TimeSpan PerGroup = TimeSpan.FromSeconds(15);

    private readonly Func<LibraryPaths, Func<Task>, CancellationToken, Task> writeGate;
    private readonly Func<bool> isBusy;
    private readonly SimilarThresholds thresholds;
    private readonly int workers;
    private readonly int batchSize;
    private readonly TimeSpan cacheFor;
    private readonly ConcurrentDictionary<string, LibraryState> states = new(StringComparer.OrdinalIgnoreCase);
    private readonly object passGate = new();
    private readonly ManualResetEventSlim resumed = new(initialState: true);
    private Task currentPass = Task.CompletedTask;
    private CancellationTokenSource? currentStop;
    private string? currentRoot;

    /// <param name="writeGate">Wraps each batch write (the library's write lock in the app).</param>
    /// <param name="isBusy">True while the pass must wait (an import or a copy runs).</param>
    public SimilarPhotosService(
        Func<LibraryPaths, Func<Task>, CancellationToken, Task>? writeGate = null,
        Func<bool>? isBusy = null,
        SimilarThresholds? thresholds = null,
        int workers = 1,
        int batchSize = 200,
        TimeSpan? cacheFor = null)
    {
        this.writeGate = writeGate ?? ((_, write, _) => write());
        this.isBusy = isBusy ?? (() => false);
        this.thresholds = thresholds ?? SimilarThresholds.Default;
        this.workers = Math.Clamp(workers, 1, 4);
        this.batchSize = Math.Max(1, batchSize);
        this.cacheFor = cacheFor ?? TimeSpan.FromMinutes(1);
    }

    public event EventHandler<SimilarSearchProgress>? ProgressChanged;

    /// <summary>The time zone months are counted in (Windows' clock, D50); tests set one.</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;

    public bool IsPaused => !resumed.IsSet;

    /// <summary>How often progress goes out and groups are found again while the pass runs (tests set shorter ones).</summary>
    internal TimeSpan ProgressInterval { get; init; } = ProgressEvery;

    internal TimeSpan RegroupInterval { get; init; } = RegroupEvery;

    /// <summary>The pass running now (completed when none): tests and shutdown wait for it.</summary>
    public Task CurrentPass
    {
        get
        {
            lock (passGate)
            {
                return currentPass;
            }
        }
    }

    // Reading -----------------------------------------------------------------------------------------------------------

    public async Task<SimilarOverview> GetOverviewAsync(LibraryPaths paths, CancellationToken ct = default)
    {
        var state = await GetStateAsync(paths, ct).ConfigureAwait(false);
        var store = new SimilarPhotoStore(paths);
        var reviews = await store.ListMonthReviewsAsync(ct).ConfigureAwait(false);
        var dismissals = await store.ListDismissalsAsync(ct).ConfigureAwait(false);
        var differentByMonth = dismissals
            .Where(dismissal => dismissal.Kind == SimilarDismissalKind.Different)
            .Select(dismissal => dismissal.AssetIds.Select(id => state.MonthOf.GetValueOrDefault(id)).Where(month => month is not null).Min(StringComparer.Ordinal))
            .Where(month => month is not null)
            .GroupBy(month => month!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        var months = new List<SimilarMonth>();
        foreach (var month in state.Groups.GroupBy(group => group.MonthKey, StringComparer.Ordinal).OrderByDescending(group => group.Key, StringComparer.Ordinal))
        {
            var groups = month.ToList();
            reviews.TryGetValue(month.Key, out var review);
            var (year, number) = ParseMonth(month.Key);
            months.Add(new SimilarMonth(
                month.Key,
                year,
                number,
                groups.Count,
                groups.Count(group => group.Kind == SimilarGroupKind.Series),
                groups.Count(group => group.Kind == SimilarGroupKind.Copy),
                groups.Sum(group => group.AssetIds.Count),
                EstimateMinutes(groups.Count),
                review is not null,
                review?.ReviewedAtUtc,
                review?.Kept ?? 0,
                review?.Trashed ?? 0,
                differentByMonth.GetValueOrDefault(month.Key),
                review is not null && groups.Any(group => !review.GroupIds.Contains(group.GroupId))));
        }

        // A month gone through whose groups are all gone (kept apart, or its photos in the trash) still counts.
        foreach (var review in reviews.Values.Where(review => months.All(month => month.MonthKey != review.MonthKey)))
        {
            var (year, number) = ParseMonth(review.MonthKey);
            months.Add(new SimilarMonth(review.MonthKey, year, number, 0, 0, 0, 0, 0, true, review.ReviewedAtUtc, review.Kept, review.Trashed,
                differentByMonth.GetValueOrDefault(review.MonthKey), false));
        }

        months.Sort((a, b) => string.CompareOrdinal(b.MonthKey, a.MonthKey));

        // New and changed photos join by themselves: once the search has run here, looking again goes on with them.
        if (state.Pending.Count > 0 && state.EverRan && !IsPaused && CurrentPass.IsCompleted)
        {
            await StartSearchAsync(paths, CancellationToken.None).ConfigureAwait(false);
        }

        return new SimilarOverview(months, months.Count(month => month.IsReviewed), reviews.Values.Sum(review => review.Trashed), state.Progress);
    }

    public async Task<IReadOnlyList<SimilarGroup>> GetMonthGroupsAsync(LibraryPaths paths, string monthKey, CancellationToken ct = default)
    {
        var state = await GetStateAsync(paths, ct).ConfigureAwait(false);
        var groups = state.Groups.Where(group => group.MonthKey == monthKey).ToList();
        var frames = await new SimilarPhotoStore(paths).ListFramesAsync(groups.SelectMany(group => group.AssetIds).ToList(), ct).ConfigureAwait(false);
        var result = new List<SimilarGroup>();
        foreach (var group in groups)
        {
            // T162: a copy of a series' frame says which frame (its number among the series' own frames).
            var ownFrames = group.AssetIds.Where(id => group.CopyOfFrame(id) is null).ToList();
            var members = group.AssetIds.Where(frames.ContainsKey).Select(id => ToFrame(paths, frames[id]) with
            {
                CopyOfAssetId = group.CopyOfFrame(id),
                CopyOfFrameNumber = group.CopyOfFrame(id) is { } original ? ownFrames.IndexOf(original) + 1 : null,
                RawPairAssetId = state.RawPairOf.GetValueOrDefault(id)
            }).ToList();
            if (members.Count < 2)
            {
                continue;
            }

            var times = members.Select(member => member.TakenAt).OfType<DateTimeOffset>().ToList();
            var cameras = members.Select(member => member.CameraName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            result.Add(new SimilarGroup(
                group.GroupId,
                group.Kind,
                group.MonthKey,
                times.Count > 0 ? times.Min() : DateTimeOffset.MinValue,
                times.Count > 0 ? times.Max() : DateTimeOffset.MinValue,
                cameras.Count == 1 ? cameras[0] : null,
                members,
                FolderName(members[0].SourceFolder)));
        }

        return result.OrderBy(group => group.StartedAt).ThenBy(group => group.GroupId, StringComparer.Ordinal).ToList();
    }

    public async Task<SimilarSearchProgress> GetProgressAsync(LibraryPaths paths, CancellationToken ct = default)
        => (await GetStateAsync(paths, ct).ConfigureAwait(false)).Progress;

    // Decisions ----------------------------------------------------------------------------------------------------------

    public async Task MarkDifferentAsync(LibraryPaths paths, string groupId, CancellationToken ct = default)
    {
        var group = await FindGroupAsync(paths, groupId, ct).ConfigureAwait(false);
        await writeGate(paths, () => new SimilarPhotoStore(paths).AddDismissalAsync(SimilarDismissalKind.Different, group.AssetIds, null, ct), ct).ConfigureAwait(false);
        Invalidate(paths);
    }

    public async Task RemoveFrameFromGroupAsync(LibraryPaths paths, string groupId, string assetId, CancellationToken ct = default)
    {
        var group = await FindGroupAsync(paths, groupId, ct).ConfigureAwait(false);
        if (!group.AssetIds.Contains(assetId, StringComparer.Ordinal))
        {
            throw new ArgumentException("The frame is not in this group.", nameof(assetId));
        }

        await writeGate(paths, () => new SimilarPhotoStore(paths).AddDismissalAsync(SimilarDismissalKind.FrameRemoved, group.AssetIds, assetId, ct), ct).ConfigureAwait(false);
        Invalidate(paths);
    }

    public Task<IReadOnlyList<SimilarDismissal>> ListDismissalsAsync(LibraryPaths paths, CancellationToken ct = default)
        => new SimilarPhotoStore(paths).ListDismissalsAsync(ct);

    public async Task RestoreDismissalAsync(LibraryPaths paths, string dismissalId, CancellationToken ct = default)
    {
        await writeGate(paths, () => new SimilarPhotoStore(paths).RemoveDismissalAsync(dismissalId, ct), ct).ConfigureAwait(false);
        Invalidate(paths);
    }

    public async Task MarkMonthReviewedAsync(LibraryPaths paths, string monthKey, int kept, int trashed, CancellationToken ct = default)
    {
        var state = await GetStateAsync(paths, ct).ConfigureAwait(false);
        var groupIds = state.Groups.Where(group => group.MonthKey == monthKey).Select(group => group.GroupId).ToList();
        await writeGate(paths, () => new SimilarPhotoStore(paths).MarkMonthReviewedAsync(monthKey, kept, trashed, groupIds, ct), ct).ConfigureAwait(false);
    }

    public async Task UnmarkMonthReviewedAsync(LibraryPaths paths, string monthKey, CancellationToken ct = default)
        => await writeGate(paths, () => new SimilarPhotoStore(paths).UnmarkMonthReviewedAsync(monthKey, ct), ct).ConfigureAwait(false);

    /// <summary>T163: "Dacha 2026" from "D:\\Photo\\Dacha 2026" (or an import's source name as it is).</summary>
    internal static string? FolderName(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        var trimmed = folder.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private async Task<SimilarFoundGroup> FindGroupAsync(LibraryPaths paths, string groupId, CancellationToken ct)
        => (await GetStateAsync(paths, ct).ConfigureAwait(false)).Groups.FirstOrDefault(group => group.GroupId == groupId)
           ?? throw new KeyNotFoundException($"No similar-photos group {groupId}.");

    // The search -----------------------------------------------------------------------------------------------------------

    public Task StartSearchAsync(LibraryPaths paths, CancellationToken ct = default)
    {
        lock (passGate)
        {
            if (!currentPass.IsCompleted && string.Equals(currentRoot, paths.Root, StringComparison.OrdinalIgnoreCase))
            {
                return Task.CompletedTask;
            }

            currentStop?.Cancel();
            var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            currentStop = stop;
            currentRoot = paths.Root;
            var previous = currentPass;
            currentPass = Task.Run(async () =>
            {
                await previous.ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
                await RunPassAsync(paths, stop.Token).ConfigureAwait(false);
            }, CancellationToken.None);
            return Task.CompletedTask;
        }
    }

    /// <summary>Stops the pass (the library closes); what was saved stays.</summary>
    public Task StopSearchAsync()
    {
        lock (passGate)
        {
            currentStop?.Cancel();
            return currentPass;
        }
    }

    public void PauseSearch()
    {
        resumed.Reset();
        Publish();
    }

    public void ResumeSearch()
    {
        resumed.Set();
        Publish();
    }

    private void Publish()
    {
        if (currentRoot is { } root && states.TryGetValue(root, out var state))
        {
            state.Progress = state.Progress with { State = StateNow(state) };
            ProgressChanged?.Invoke(this, state.Progress);
        }
    }

    /// <summary>The pass: fingerprints for the photos that need one, newest first, then the groups again.</summary>
    internal async Task RunPassAsync(LibraryPaths paths, CancellationToken ct)
    {
        try
        {
            var store = new SimilarPhotoStore(paths);
            var state = await GetStateAsync(paths, ct, force: true).ConfigureAwait(false);
            var todo = state.Pending;
            state.Running = true;
            Publish();
            var started = Stopwatch.StartNew();
            var done = 0;
            var queue = new ConcurrentQueue<SimilarSourceRow>(todo);
            var results = new ConcurrentQueue<SimilarFingerprintWrite>();
            var sinceGroups = 0;
            var regrouped = Stopwatch.StartNew();
            var published = Stopwatch.StartNew();
            while (!queue.IsEmpty)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWhileHeldAsync(ct).ConfigureAwait(false);
                var batch = new List<SimilarSourceRow>(batchSize);
                while (batch.Count < batchSize && queue.TryDequeue(out var row))
                {
                    batch.Add(row);
                }

                var slices = batch.Chunk(Math.Max(1, (batch.Count + workers - 1) / workers)).ToList();
                var threads = slices.Select(slice => Task.Factory.StartNew(
                    () => Fingerprint(paths, slice, results, ct),
                    ct,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default)).ToArray();
                await Task.WhenAll(threads).ConfigureAwait(false);

                var writes = new List<SimilarFingerprintWrite>();
                while (results.TryDequeue(out var write))
                {
                    writes.Add(write);
                }

                await writeGate(paths, () => store.SaveFingerprintsAsync(writes, ct), ct).ConfigureAwait(false);
                done += batch.Count;
                sinceGroups += batch.Count;
                state.Apply(writes);
                var rate = done / Math.Max(0.001, started.Elapsed.TotalSeconds);
                state.Remaining = TimeSpan.FromSeconds((todo.Count - done) / Math.Max(0.001, rate));
                // The groups again every few thousand photos or seconds: finished months become ready and groups show while
                // the pass goes on.
                if (sinceGroups >= RegroupEveryPhotos || regrouped.Elapsed >= RegroupInterval || queue.IsEmpty)
                {
                    sinceGroups = 0;
                    regrouped.Restart();
                    await RegroupAsync(paths, state, ct).ConfigureAwait(false);
                }
                else
                {
                    state.Progress = state.MakeProgress(StateNow(state));
                }

                if (published.Elapsed >= ProgressInterval || queue.IsEmpty)
                {
                    published.Restart();
                    ProgressChanged?.Invoke(this, state.Progress);
                }
            }

            state.Running = false;
            state.Remaining = TimeSpan.Zero;
            await RegroupAsync(paths, state, ct).ConfigureAwait(false);
            PearlLog.Info("similar", $"Similar photos: {done} fingerprints in {started.Elapsed.TotalSeconds:0.0} s; {state.Groups.Count} groups.");
            ProgressChanged?.Invoke(this, state.Progress);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (states.TryGetValue(paths.Root, out var stopped))
            {
                stopped.Running = false;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("similar", "The similar-photos search stopped.", ex);
            if (states.TryGetValue(paths.Root, out var failed))
            {
                failed.Running = false;
            }
        }
    }

    private async Task WaitWhileHeldAsync(CancellationToken ct)
    {
        while (!resumed.IsSet || isBusy())
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        await InteractionGovernor.WaitForQuietAsync(ct, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
    }

    /// <summary>One worker: low priority, one thumbnail after another.</summary>
    private static void Fingerprint(LibraryPaths paths, IReadOnlyList<SimilarSourceRow> rows, ConcurrentQueue<SimilarFingerprintWrite> results, CancellationToken ct)
    {
        var thread = Thread.CurrentThread;
        var priority = thread.Priority;
        thread.Priority = ThreadPriority.BelowNormal;
        try
        {
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                results.Enqueue(FingerprintOne(paths, row));
            }
        }
        finally
        {
            thread.Priority = priority;
        }
    }

    internal static SimilarFingerprintWrite FingerprintOne(LibraryPaths paths, SimilarSourceRow row)
    {
        try
        {
            var file = Path.GetFullPath(Path.Combine(paths.Root, row.SmallPath!));
            if (!file.StartsWith(Path.GetFullPath(paths.Cache), StringComparison.OrdinalIgnoreCase))
            {
                return new SimilarFingerprintWrite(row.AssetId, PhotoFingerprints.Algorithm, null, null, "unreadable", row.ThumbnailKey);
            }

            var print = PhotoFingerprints.FromFile(file);
            return new SimilarFingerprintWrite(row.AssetId, PhotoFingerprints.Algorithm, print.DHash, print.PHash, null, row.ThumbnailKey);
        }
        catch (Exception ex) when (ex is ImageMagick.MagickException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // An unreadable thumbnail: tried again when the thumbnail is made again.
            return new SimilarFingerprintWrite(row.AssetId, PhotoFingerprints.Algorithm, null, null, "unreadable", row.ThumbnailKey);
        }
    }

    // State ------------------------------------------------------------------------------------------------------------

    private void Invalidate(LibraryPaths paths)
    {
        if (states.TryGetValue(paths.Root, out var state))
        {
            state.LoadedAt = DateTimeOffset.MinValue;
        }
    }

    private async Task<LibraryState> GetStateAsync(LibraryPaths paths, CancellationToken ct, bool force = false)
    {
        var state = states.GetOrAdd(paths.Root, _ => new LibraryState(this));
        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (force || state.Running is false && DateTimeOffset.UtcNow - state.LoadedAt > cacheFor)
            {
                await state.LoadAsync(paths, ct).ConfigureAwait(false);
                await RegroupCoreAsync(paths, state, ct).ConfigureAwait(false);
            }
            else if (state.LoadedAt == DateTimeOffset.MinValue)
            {
                await RegroupCoreAsync(paths, state, ct).ConfigureAwait(false);
            }

            return state;
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private async Task RegroupAsync(LibraryPaths paths, LibraryState state, CancellationToken ct)
    {
        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await RegroupCoreAsync(paths, state, ct).ConfigureAwait(false);
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private async Task RegroupCoreAsync(LibraryPaths paths, LibraryState state, CancellationToken ct)
    {
        var apart = await new SimilarPhotoStore(paths).ListKeptApartAsync(ct).ConfigureAwait(false);
        var candidates = state.Candidates();
        state.Groups = SimilarGrouper.Find(candidates, (a, b) => apart.Contains(SimilarPhotoStore.PairKey(a, b)), thresholds);
        state.LoadedAt = DateTimeOffset.UtcNow;
        state.Progress = state.MakeProgress(StateNow(state));
    }

    private SimilarSearchState StateNow(LibraryState state)
        => state.Running ? (IsPaused ? SimilarSearchState.Paused : SimilarSearchState.Running)
            : state.Rows.Count == 0 ? SimilarSearchState.Done
            : state.Pending.Count > 0 ? (state.EverRan ? SimilarSearchState.Paused : SimilarSearchState.NotStarted)
            : state.Waiting > 0 ? SimilarSearchState.WaitingForThumbnails
            : SimilarSearchState.Done;

    internal string MonthKey(DateTimeOffset when)
        => TimeZoneInfo.ConvertTime(when, TimeZone).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    internal static int EstimateMinutes(int groups)
        => groups == 0 ? 0 : Math.Max(1, (int)Math.Round(groups * PerGroup.TotalMinutes, MidpointRounding.AwayFromZero));

    private static (int Year, int Month) ParseMonth(string key)
        => (int.Parse(key[..4], CultureInfo.InvariantCulture), int.Parse(key[5..7], CultureInfo.InvariantCulture));

    private SimilarFrame ToFrame(LibraryPaths paths, SimilarFrameRow row)
    {
        var format = row.Format is { Length: > 0 } known ? known.ToUpperInvariant() : row.Extension.TrimStart('.').ToUpperInvariant();
        format = format is "JPG" ? "JPEG" : format is "HEIF" ? "HEIC" : format is "TIF" ? "TIFF" : format;
        return new SimilarFrame(
            row.AssetId,
            row.TakenUtc is { } taken ? TimeZoneInfo.ConvertTime(taken, TimeZone) : null,
            row.FileSize,
            row.Width,
            row.Height,
            format,
            row.OriginalFilename,
            row.SourceFolder,
            CameraName.Format(row.CameraMake, row.CameraModel),
            row.IsFavorite,
            row.AlbumNames,
            row.IsLivePhoto,
            row.SmallPath is { } small ? Path.GetFullPath(Path.Combine(paths.Root, small)) : null);
    }

    /// <summary>What the service knows of one library: its photos, their fingerprints, the groups.</summary>
    private sealed class LibraryState(SimilarPhotosService owner)
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset LoadedAt { get; set; } = DateTimeOffset.MinValue;

        public IReadOnlyList<SimilarSourceRow> Rows { get; private set; } = [];

        public Dictionary<string, (ulong D, ulong P)> Prints { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Excluded { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> MonthOf { get; } = new(StringComparer.Ordinal);

        /// <summary>T163: a JPEG's RAW pair by the JPEG's id.</summary>
        public IReadOnlyDictionary<string, string> RawPairOf { get; private set; } = new Dictionary<string, string>();

        public IReadOnlyList<SimilarSourceRow> Pending { get; private set; } = [];

        public int Waiting { get; private set; }

        public IReadOnlyList<SimilarFoundGroup> Groups { get; set; } = [];

        public SimilarSearchProgress Progress { get; set; } = new(SimilarSearchState.NotStarted, 0, 0, 0, null, []);

        public bool Running { get; set; }

        public bool EverRan { get; private set; }

        public TimeSpan? Remaining { get; set; }

        private readonly HashSet<string> pendingIds = new(StringComparer.Ordinal);
        private readonly HashSet<string> waitingIds = new(StringComparer.Ordinal);

        public async Task LoadAsync(LibraryPaths paths, CancellationToken ct)
        {
            EverRan |= Running;
            Rows = await new SimilarPhotoStore(paths).ListSourcesAsync(ct).ConfigureAwait(false);
            Prints.Clear();
            Excluded.Clear();
            MonthOf.Clear();
            pendingIds.Clear();
            waitingIds.Clear();
            RawPairOf = SimilarExclusions.FindRawPairs(Rows);
            var raws = RawPairOf.Values.ToHashSet(StringComparer.Ordinal);
            var pending = new List<SimilarSourceRow>();
            foreach (var row in Rows)
            {
                MonthOf[row.AssetId] = owner.MonthKey(row.TakenUtc ?? row.DisplayUtc);
                if (SimilarExclusions.Reason(row, raws) is not null)
                {
                    Excluded.Add(row.AssetId);
                    continue;
                }

                var current = row.Stored is { } stored
                              && stored.Algorithm == PhotoFingerprints.Algorithm
                              && string.Equals(stored.ThumbnailKey, row.ThumbnailKey, StringComparison.Ordinal);
                if (current)
                {
                    if (row.Stored!.Excluded is null && row.Stored.DHash is { } d && row.Stored.PHash is { } p)
                    {
                        Prints[row.AssetId] = (d, p);
                    }
                    else
                    {
                        Excluded.Add(row.AssetId);
                    }

                    continue;
                }

                if (string.Equals(row.SmallStatus, nameof(ThumbnailStatus.Completed), StringComparison.Ordinal) && !string.IsNullOrEmpty(row.SmallPath))
                {
                    pending.Add(row);
                    pendingIds.Add(row.AssetId);
                }
                else if (row.SmallStatus is null || row.SmallStatus is nameof(ThumbnailStatus.Pending) or nameof(ThumbnailStatus.Running))
                {
                    // Its thumbnail comes later: it joins then (the original is never read for it).
                    waitingIds.Add(row.AssetId);
                }
                else
                {
                    // No thumbnail can be made (failed, unsupported): left out.
                    Excluded.Add(row.AssetId);
                }
            }

            // Newest months first: they are the first portions the person opens.
            Pending = pending.OrderByDescending(row => row.TakenUtc ?? row.DisplayUtc).ToList();
            Waiting = waitingIds.Count;
            if (Running)
            {
                EverRan = true;
            }
        }

        public void Apply(IReadOnlyList<SimilarFingerprintWrite> writes)
        {
            foreach (var write in writes)
            {
                pendingIds.Remove(write.AssetId);
                if (write.Excluded is null && write.DHash is { } d && write.PHash is { } p)
                {
                    Prints[write.AssetId] = (d, p);
                }
                else
                {
                    Excluded.Add(write.AssetId);
                }
            }

            EverRan = true;
        }

        public List<SimilarCandidate> Candidates()
        {
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<SimilarCandidate>(Prints.Count);
            foreach (var row in Rows.OrderBy(row => row.TakenUtc ?? row.DisplayUtc).ThenBy(row => row.AssetId, StringComparer.Ordinal))
            {
                if (!Prints.TryGetValue(row.AssetId, out var print))
                {
                    continue;
                }

                // Byte for byte the same file: the earliest stands for all (Duplicates shows the rest).
                if (row.Sha256 is { Length: > 0 } sha && !seenFiles.Add(sha))
                {
                    continue;
                }

                list.Add(new SimilarCandidate(
                    row.AssetId,
                    row.TakenUtc,
                    MonthOf[row.AssetId],
                    CameraName.Format(row.CameraMake, row.CameraModel),
                    row.Width,
                    row.Height,
                    new PerceptualFingerprint(print.D, print.P),
                    row.Sha256));
            }

            return list;
        }

        public SimilarSearchProgress MakeProgress(SimilarSearchState state)
        {
            var notReady = pendingIds.Concat(waitingIds)
                .Select(id => MonthOf.GetValueOrDefault(id))
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            var ready = Groups.Select(group => group.MonthKey)
                .Distinct(StringComparer.Ordinal)
                .Where(month => !notReady.Contains(month))
                .OrderByDescending(month => month, StringComparer.Ordinal)
                .ToList();
            var total = Rows.Count;
            var doneCount = total - pendingIds.Count - waitingIds.Count;
            return new SimilarSearchProgress(state, doneCount, total, waitingIds.Count, Running ? Remaining : (pendingIds.Count == 0 ? TimeSpan.Zero : null), ready, Groups.Count);
        }
    }
}
