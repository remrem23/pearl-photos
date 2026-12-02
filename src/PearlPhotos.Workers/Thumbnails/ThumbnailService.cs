using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>Lower value runs first.</summary>
public enum ThumbnailPriority
{
    Visible = 0,
    Nearby = 1,
    Page = 2,
    Backlog = 3
}

/// <param name="FromCache">The thumbnail file was already there and was not written now (T98): a tile that shows it
/// keeps its decoded picture instead of reading the same file again.</param>
public sealed record ThumbnailUpdate(
    string AssetId,
    ThumbnailVariant Variant,
    ThumbnailStatus Status,
    string? AbsolutePath,
    string? ErrorCategory,
    long? DurationMs = null,
    bool FromCache = false);

public sealed record ThumbnailServiceStats(
    int Queued,
    int QueuedVisible,
    int QueuedBacklog,
    int Processing,
    long Generated,
    long CacheHits,
    long Failed,
    long Unsupported,
    long Requeued);

public sealed record ThumbnailServiceOptions
{
    public int WorkerCount { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

    public int MaxVideoWorkers { get; init; } = 1;

    public int MaxAttempts { get; init; } = 3;

    public TimeSpan ImageTimeout { get; init; } = TimeSpan.FromSeconds(45);

    public TimeSpan VideoTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Wait this long before retrying a transient failure from the background backlog.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How many backlog items may sit in memory at once; the rest stay in the database.</summary>
    public int BacklogWindow { get; init; } = 96;

    /// <summary>Hard cap on queued entries of any priority.</summary>
    public int MaxQueued { get; init; } = 4000;

    public bool EnableBacklog { get; init; } = true;

    /// <summary>
    /// The desktop's import pass reads each new photo once for its details and its small thumbnail (T88): the backlog
    /// leaves photos still waiting for their details to it, and in idle time makes thumbnails that came from an embedded
    /// preview again from the full photo.
    /// </summary>
    public bool ImportPassFeedsThumbnails { get; init; }

    /// <summary>How many files the import pass may hand over at once; each stays in memory until its thumbnail is made.</summary>
    public int SourceRenderSlots { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
}

/// <summary>
/// Generates and caches thumbnails with bounded concurrency and a priority queue:
/// visible tiles first, then tiles near the viewport, then the rest of the page, then the library backlog.
/// One asset + size is generated at most once at a time; every caller of the same key shares one task.
/// Every attempt ends in Completed, Unsupported, Failed, or (below the attempt limit) Pending for a later retry.
/// Originals are only read.
/// </summary>
public sealed class ThumbnailService : IAsyncDisposable
{
    private readonly LibraryPaths paths;
    private readonly ThumbnailRenderer renderer;
    private readonly ThumbnailServiceOptions options;
    private readonly ThumbnailStateStore store;
    private readonly AssetRepository assetRepository;
    private readonly object gate = new();
    private readonly Dictionary<(string AssetId, ThumbnailVariant Variant), Entry> entries = new();
    private readonly PriorityQueue<Entry, (int Priority, long Sequence)> queue = new();
    private readonly SemaphoreSlim workAvailable = new(0);
    private readonly SemaphoreSlim videoSlots;
    private readonly SemaphoreSlim sourceSlots;
    private readonly HashSet<Task> sourceRenders = [];
    private readonly Dictionary<string, Task> overdueRenders = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource shutdown = new();
    private readonly List<Task> workers = [];
    private HashSet<(string, ThumbnailVariant)> prioritizedKeys = [];
    private long sequence;
    private int processing;
    private long queuedSourceBytes;

    /// <summary>Most bytes queued thumbnails may hold for the import pass (T96).</summary>
    public const long MaxQueuedSourceBytes = 256L * 1024 * 1024;
    private int backlogQueued;
    private long generated;
    private long cacheHits;
    private long failed;
    private long unsupported;
    private long requeued;
    private int backlogRefillRunning;
    private Task? backlogLoop;
    private Task? fourTwoTwoRecheck;
    private Task refillTask = Task.CompletedTask;
    private bool started;
    private bool disposed;

    public ThumbnailService(LibraryPaths paths, ThumbnailRenderer? renderer = null, ThumbnailServiceOptions? options = null)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.renderer = renderer ?? new ThumbnailRenderer();
        this.options = options ?? new ThumbnailServiceOptions();
        store = new ThumbnailStateStore(paths);
        assetRepository = new AssetRepository(paths);
        videoSlots = new SemaphoreSlim(Math.Max(1, this.options.MaxVideoWorkers));
        sourceSlots = new SemaphoreSlim(Math.Max(1, this.options.SourceRenderSlots));
    }

    /// <summary>Raised on a worker thread whenever a thumbnail reaches a new state.</summary>
    public event EventHandler<ThumbnailUpdate>? ThumbnailUpdated;

    private volatile bool backlogPaused;

    /// <summary>
    /// T123: "Pause background work" from the tray. Backlog thumbnails (the library's own, made in the background) wait;
    /// the ones asked for on screen are still made.
    /// </summary>
    public bool IsBacklogPaused
    {
        get => backlogPaused;
        set
        {
            backlogPaused = value;
            if (!value)
            {
                workAvailable.Release();
                backlogWake.Release();
            }
        }
    }

    public LibraryPaths Paths => paths;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (started)
            {
                return;
            }

            started = true;
        }

        // Anything left "Running" by a previous process was interrupted: queue it again.
        await store.RecoverInterruptedAsync(cancellationToken).ConfigureAwait(false);

        for (var index = 0; index < options.WorkerCount; index++)
        {
            workers.Add(Task.Run(() => WorkerLoopAsync(shutdown.Token)));
        }

        if (options.EnableBacklog)
        {
            backlogLoop = Task.Run(() => BacklogLoopAsync(shutdown.Token));
            fourTwoTwoRecheck = Task.Run(() => RecheckFourTwoTwoAsync(shutdown.Token));
        }
    }

    /// <summary>T106: once per library, thumbnails of HEVC 4:2:2 movies made before the fix go back to the queue.</summary>
    private async Task RecheckFourTwoTwoAsync(CancellationToken cancellationToken)
    {
        try
        {
            // The backlog (every 5 s) takes the movies sent back like any thumbnail waiting to be made.
            await HevcFourTwoTwoRecheck.RunAsync(paths, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // Tried again at the next opening: the mark is written only after a whole check.
        }
    }

    /// <summary>
    /// Requests a thumbnail. Returns the shared task for that asset and size; raising the priority of an
    /// already queued request moves it forward instead of adding a duplicate job.
    /// </summary>
    public Task<ThumbnailUpdate> RequestAsync(string assetId, ThumbnailVariant variant, ThumbnailPriority priority)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetId);
        lock (gate)
        {
            return Enqueue(assetId, variant, priority).Completion.Task;
        }
    }

    /// <summary>
    /// Tells the service what the user is looking at. Visible and nearby small thumbnails move to the front;
    /// assets that scrolled away fall back to backlog priority so a fast scroll never finishes old regions first.
    /// </summary>
    public void Prioritize(IReadOnlyCollection<string> visibleAssetIds, IReadOnlyCollection<string> nearbyAssetIds)
    {
        lock (gate)
        {
            var next = new HashSet<(string, ThumbnailVariant)>();
            foreach (var id in visibleAssetIds)
            {
                Enqueue(id, ThumbnailVariant.Small, ThumbnailPriority.Visible);
                next.Add((id, ThumbnailVariant.Small));
            }

            foreach (var id in nearbyAssetIds)
            {
                if (next.Add((id, ThumbnailVariant.Small)))
                {
                    Enqueue(id, ThumbnailVariant.Small, ThumbnailPriority.Nearby);
                }
            }

            foreach (var key in prioritizedKeys)
            {
                if (!next.Contains(key) && entries.TryGetValue(key, out var entry) && entry.State == EntryState.Queued
                    && entry.Priority < ThumbnailPriority.Page)
                {
                    Requeue(entry, ThumbnailPriority.Backlog);
                }
            }

            prioritizedKeys = next;
        }
    }

    /// <summary>
    /// The import pass read this original for its details (T88): when a slot is free, its small thumbnail is made from
    /// the same bytes, so the file is opened once. The pass never waits for thumbnails, so the photos' dates never wait
    /// for them (T87): when every slot is busy, and for a file the pass did not hold in memory (a video, a very large
    /// file), the thumbnail is queued instead, in the pass's order, and made by path soon after, while the file is still
    /// in Windows' file cache and already checked by antivirus. Does nothing when the thumbnail is already being made (a
    /// tile on screen asked first). Before, a run of videos (one video decoder) held up the pass and every date with it.
    /// For a movie, <paramref name="sourceBytes"/> are its key frames (T96, <see cref="QuickTimeKeyFrames"/>), not the file.
    /// A queued thumbnail keeps the bytes it was given while all queued ones together hold at most
    /// <see cref="MaxQueuedSourceBytes"/> (T96): a movie's key frames then never have to be read again by Windows'
    /// decoder, which reads 20–30 MB of the file for one frame.
    /// </summary>
    public Task OfferSourceAsync(string assetId, byte[]? sourceBytes, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetId);
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceBytes is null || !sourceSlots.Wait(0))
        {
            lock (gate)
            {
                if (!disposed && started)
                {
                    var queued = Enqueue(assetId, ThumbnailVariant.Small, ThumbnailPriority.Page);
                    queued.FromImportPass = true;
                    if (sourceBytes is not null && queued.State == EntryState.Queued && queued.SourceBytes is null
                        && queuedSourceBytes + sourceBytes.Length <= MaxQueuedSourceBytes)
                    {
                        queued.SourceBytes = sourceBytes;
                        queuedSourceBytes += sourceBytes.Length;
                    }
                }
            }

            return Task.CompletedTask;
        }

        lock (gate)
        {
            var entry = disposed || !started ? null : Claim(assetId, ThumbnailVariant.Small);
            if (entry is null)
            {
                sourceSlots.Release();
                return Task.CompletedTask;
            }

            Task? render = null;
            render = Task.Run(async () =>
            {
                try
                {
                    await RunEntryAsync(entry, sourceBytes, shutdown.Token).ConfigureAwait(false);
                }
                finally
                {
                    sourceSlots.Release();
                    lock (gate)
                    {
                        sourceRenders.Remove(render!);
                    }
                }
            }, CancellationToken.None);
            sourceRenders.Add(render);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Under the lock: takes the entry for a thumbnail the pass is about to make. A queued request (a tile on screen, the
    /// backlog) is taken over and answered by that render; one already running is left alone (null).
    /// </summary>
    private Entry? Claim(string assetId, ThumbnailVariant variant)
    {
        var key = (assetId, variant);
        if (entries.TryGetValue(key, out var existing))
        {
            if (existing.State != EntryState.Queued)
            {
                return null;
            }

            existing.State = EntryState.Running;
            if (existing.Priority == ThumbnailPriority.Backlog)
            {
                backlogQueued--;
            }

            // The pass hands over its bytes again; any it left with the queued entry are let go.
            queuedSourceBytes -= existing.SourceBytes?.Length ?? 0;
            existing.SourceBytes = null;
            processing++;
            return existing;
        }

        var entry = new Entry(assetId, variant, ThumbnailPriority.Page) { State = EntryState.Running, FromImportPass = true };
        entries[key] = entry;
        processing++;
        return entry;
    }

    /// <summary>Wakes the backlog feeder, for example after a folder was indexed.</summary>
    public void NotifyCatalogChanged()
    {
        backlogEmpty = false;
        backlogWake.Release();
        StartRefill();
    }

    /// <summary>Closes thumbnail jobs queued by imports; this service does that work from thumbnail_status.</summary>

    public async Task RetryAsync(string assetId, CancellationToken cancellationToken = default)
    {
        await store.ResetAsync(assetId, cancellationToken).ConfigureAwait(false);
        _ = RequestAsync(assetId, ThumbnailVariant.Small, ThumbnailPriority.Visible);
    }

    public ThumbnailServiceStats GetStats()
    {
        lock (gate)
        {
            var queued = entries.Values.Where(entry => entry.State == EntryState.Queued).ToList();
            return new ThumbnailServiceStats(
                queued.Count,
                queued.Count(entry => entry.Priority == ThumbnailPriority.Visible),
                queued.Count(entry => entry.Priority == ThumbnailPriority.Backlog),
                processing,
                Interlocked.Read(ref generated),
                Interlocked.Read(ref cacheHits),
                Interlocked.Read(ref failed),
                Interlocked.Read(ref unsupported),
                Interlocked.Read(ref requeued));
        }
    }

    /// <summary>Waits until nothing is queued or processing (tests, CLI batch runs).</summary>
    public async Task WaitForIdleAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (entries.Count == 0 && processing == 0 && Volatile.Read(ref backlogRefillRunning) == 0)
                {
                    return;
                }
            }

            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException("Thumbnail service did not become idle in time.");
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
        }

        shutdown.Cancel();
        workAvailable.Release(Math.Max(1, workers.Count));
        try
        {
            Task pendingRefill;
            Task[] renders;
            lock (gate)
            {
                pendingRefill = refillTask;
                renders = [.. sourceRenders];
            }

            // Nothing may touch the database after dispose returns: wait for workers, renders for the import pass and any
            // backlog query.
            await Task.WhenAll(workers.Concat(backlogLoop is null ? [] : [backlogLoop]).Concat(fourTwoTwoRecheck is null ? [] : [fourTwoTwoRecheck]).Concat(renders).Append(pendingRefill)).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }

        if (started)
        {
            // T106: thumbnails cut off by closing go back to the queue now, so the catalog never says one is being made
            // while Pearl is closed (T89: 8 photos "Running" after the window was closed mid-way through making them).
            try
            {
                await store.RecoverInterruptedAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.Data.Common.DbException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Done at the next opening instead.
            }
        }

        lock (gate)
        {
            foreach (var entry in entries.Values)
            {
                entry.Completion.TrySetCanceled();
            }

            entries.Clear();
            queue.Clear();
        }

        shutdown.Dispose();
    }

    private Entry Enqueue(string assetId, ThumbnailVariant variant, ThumbnailPriority priority)
    {
        var key = (assetId, variant);
        if (entries.TryGetValue(key, out var existing))
        {
            if (existing.State == EntryState.Queued && priority < existing.Priority)
            {
                Requeue(existing, priority);
            }

            return existing;
        }

        if (priority == ThumbnailPriority.Backlog && entries.Count >= options.MaxQueued)
        {
            // Stay bounded: a full queue drops new backlog work; the database still holds it as Pending.
            var dropped = new Entry(assetId, variant, priority);
            dropped.Completion.TrySetCanceled();
            return dropped;
        }

        var entry = new Entry(assetId, variant, priority);
        entries[key] = entry;
        if (priority == ThumbnailPriority.Backlog)
        {
            backlogQueued++;
        }

        queue.Enqueue(entry, (Priority: (int)priority, Sequence: Interlocked.Increment(ref sequence)));
        workAvailable.Release();
        return entry;
    }

    private void Requeue(Entry entry, ThumbnailPriority priority)
    {
        if (entry.Priority == ThumbnailPriority.Backlog && priority != ThumbnailPriority.Backlog)
        {
            backlogQueued--;
        }
        else if (entry.Priority != ThumbnailPriority.Backlog && priority == ThumbnailPriority.Backlog)
        {
            backlogQueued++;
        }

        entry.Priority = priority;
        entry.Version++;
        // The old heap node stays behind and is skipped when dequeued (lazy deletion).
        queue.Enqueue(entry, (Priority: (int)priority, Sequence: Interlocked.Increment(ref sequence)));
        workAvailable.Release();
    }

    /// <summary>Priority of the next entry that would run, or null when nothing is queued.</summary>
    private ThumbnailPriority? PeekPriority()
    {
        lock (gate)
        {
            while (queue.TryPeek(out var entry, out var key))
            {
                if (entry.State == EntryState.Queued && key.Priority == (int)entry.Priority)
                {
                    return entry.Priority;
                }

                queue.Dequeue();
            }

            return null;
        }
    }

    private Entry? TryDequeue()
    {
        lock (gate)
        {
            while (queue.TryDequeue(out var entry, out var key))
            {
                if (entry.State != EntryState.Queued || key.Priority != (int)entry.Priority)
                {
                    continue;
                }

                entry.State = EntryState.Running;
                if (entry.Priority == ThumbnailPriority.Backlog)
                {
                    backlogQueued--;
                }

                processing++;
                return entry;
            }

            return null;
        }
    }

    private async Task WorkerLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await workAvailable.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (InteractionGovernor.IsInteracting && PeekPriority() is >= ThumbnailPriority.Page)
            {
                // The user is scrolling: page and backlog thumbnails wait until the input is quiet, so they never
                // compete with the tiles on screen for disk, CPU and the UI thread. Visible and nearby ones go ahead.
                workAvailable.Release();
                try
                {
                    await InteractionGovernor.WaitForQuietAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            if (backlogPaused && PeekPriority() is ThumbnailPriority.Backlog)
            {
                // Paused: the backlog stays queued; a new request on screen or the resume wakes a worker again.
                workAvailable.Release();
                try
                {
                    await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            var entry = TryDequeue();
            if (entry is null)
            {
                continue;
            }

            byte[]? held;
            lock (gate)
            {
                held = entry.SourceBytes;
                entry.SourceBytes = null;
                queuedSourceBytes -= held?.Length ?? 0;
            }

            if (!await RunEntryAsync(entry, held, cancellationToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Makes one thumbnail whose entry is already Running and records every outcome. False when the service is shutting
    /// down mid-attempt (the row stays Running and is recovered to Pending on the next start).
    /// </summary>
    private async Task<bool> RunEntryAsync(Entry entry, byte[]? sourceBytes, CancellationToken cancellationToken)
    {
        ThumbnailUpdate update;
        try
        {
            update = await ProcessAsync(entry, sourceBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown mid-attempt: the row stays Running and is recovered to Pending on next start.
            lock (gate)
            {
                processing--;
                entries.Remove((entry.AssetId, entry.Variant));
            }

            entry.Completion.TrySetCanceled();
            return false;
        }
        catch (Exception ex)
        {
            // Only the renderer can say a file "could not be decoded". An error around the attempt (T87: the
            // catalog busy on a slow disk, a read that failed, a cancelled wait) means "try again later": the
            // entry goes back to Pending. Anything else is stored as Unexpected, never as damage.
            var later = IsTransient(ex);
            var status = later ? ThumbnailStatus.Pending : ThumbnailStatus.Failed;
            var category = later ? null : ThumbnailErrorCategories.Unexpected;
            update = new ThumbnailUpdate(entry.AssetId, entry.Variant, status, null, category);
            await RecordOutcomeAsync(entry, status, category).ConfigureAwait(false);
            await ReportOnceAsync(ex, later).ConfigureAwait(false);
            if (later)
            {
                Interlocked.Increment(ref requeued);
            }
            else
            {
                Interlocked.Increment(ref failed);
            }
        }

        lock (gate)
        {
            processing--;
            entries.Remove((entry.AssetId, entry.Variant));
        }

        entry.Completion.TrySetResult(update);
        ThumbnailUpdated?.Invoke(this, update);
        if (entry.Priority == ThumbnailPriority.Backlog)
        {
            NotifyBacklogConsumed();
        }

        return true;
    }

    /// <summary>Errors that say nothing about the file: the catalog was busy, a read failed, a wait was cancelled.</summary>
    internal static bool IsTransient(Exception exception)
        => exception is System.Data.Common.DbException or IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException;

    /// <summary>
    /// Stores the outcome of an attempt that ended in an error. The catalog may be the very thing that is busy, so the
    /// write is tried a few times; a row still left Running is returned to Pending when the library is next opened.
    /// </summary>
    private async Task RecordOutcomeAsync(Entry entry, ThumbnailStatus status, string? category)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await store.CompleteAsync(entry.AssetId, entry.Variant, status, null, null, category, ThumbnailRenderer.CacheVersion, null, CancellationToken.None)
                    .ConfigureAwait(false);
                return;
            }
            catch (Exception) when (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Best effort: the row stays as it was and is picked up again later.
            }
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> reported = new(StringComparer.Ordinal);

    /// <summary>What went wrong around an attempt goes to Diagnostics once per kind of error and session.</summary>
    private async Task ReportOnceAsync(Exception exception, bool later)
    {
        var message = $"{(later ? "A thumbnail was put back in the queue" : "A thumbnail could not be made")}: {exception.GetType().Name}: {exception.Message}";
        if (!reported.TryAdd(message, 0))
        {
            return;
        }

        try
        {
            await new DiagnosticEventRepository(paths).AddAsync(
                    new DiagnosticEvent(
                        Id: AssetId.New().Value,
                        Severity: DiagnosticSeverity.Warning,
                        Module: DiagnosticModules.Thumbnail,
                        EventCode: DiagnosticEventCodes.JobRetrying,
                        Message: message,
                        CreatedAtUtc: DateTimeOffset.UtcNow))
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Diagnostics are best effort; the catalog may be the very thing that is busy.
        }
    }

    private async Task<ThumbnailUpdate> ProcessAsync(Entry entry, byte[]? sourceBytes, CancellationToken cancellationToken)
    {
        if (options.ImportPassFeedsThumbnails && !entry.FromImportPass && entry.Priority >= ThumbnailPriority.Page
            && await store.IsWaitingForDetailsAsync(entry.AssetId, cancellationToken).ConfigureAwait(false))
        {
            // T88: a tile that is loaded but not on screen, for a photo the import pass has not read yet. Reading it here
            // would read the file a second time, out of the pass's order, and take the disk from it; the pass makes it.
            // A tile on screen or next to it (Visible, Nearby) is made at once.
            return new ThumbnailUpdate(entry.AssetId, entry.Variant, ThumbnailStatus.Pending, null, null);
        }

        var asset = await assetRepository.GetByIdAsync(entry.AssetId, cancellationToken).ConfigureAwait(false);
        if (asset is null || asset.DeletedPermanentlyAtUtc is not null)
        {
            return new ThumbnailUpdate(entry.AssetId, entry.Variant, ThumbnailStatus.Failed, null, ThumbnailErrorCategories.SourceMissing);
        }

        var state = await store.GetAsync(entry.AssetId, entry.Variant, cancellationToken).ConfigureAwait(false);
        string? sourcePath;
        try
        {
            sourcePath = AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset);
        }
        catch (InvalidOperationException)
        {
            sourcePath = null;
        }

        var fingerprint = sourcePath is null ? null : ThumbnailCacheLayout.TryFingerprint(sourcePath);
        var provisional = state is { Status: ThumbnailStatus.Completed, Fingerprint: { } stored }
            && stored.StartsWith(ThumbnailStateStore.ProvisionalFingerprintPrefix, StringComparison.Ordinal);

        // Warm cache: the stored thumbnail matches the original and was made by the current renderer (the
        // fingerprint includes the renderer version, so thumbnails from before an orientation fix, and old rows
        // without a fingerprint, are made again). While the original is unreachable the cached one is kept.
        if (state is { Status: ThumbnailStatus.Completed, RelativePath: { } existingPath }
            && (fingerprint is null || state.Fingerprint == fingerprint)
            && TryResolveCacheFile(existingPath) is { } cachedFile)
        {
            Interlocked.Increment(ref cacheHits);
            return new ThumbnailUpdate(entry.AssetId, entry.Variant, ThumbnailStatus.Completed, cachedFile, null, FromCache: true);
        }

        if (state is { Status: ThumbnailStatus.Unsupported or ThumbnailStatus.Failed } && state.Fingerprint == fingerprint && fingerprint is not null)
        {
            // Already terminal for this exact file; do not try again until the file changes or the user retries.
            return new ThumbnailUpdate(entry.AssetId, entry.Variant, state.Status, null, state.ErrorCategory);
        }

        var attempts = state?.Attempts ?? 0;
        if (sourcePath is null || fingerprint is null)
        {
            return await FinishAsync(entry, asset, ThumbnailRenderResult.Transient(ThumbnailErrorCategories.SourceMissing), attempts + 1, fingerprint, null, cancellationToken)
                .ConfigureAwait(false);
        }

        await store.MarkProcessingAsync(entry.AssetId, entry.Variant, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        var relativePath = ThumbnailCacheLayout.RelativePath(entry.AssetId, ToSize(entry.Variant), fingerprint);
        var outputPath = ThumbnailCacheLayout.ToAbsolute(paths, relativePath);
        // T88: an embedded preview only for a photo that has no full thumbnail yet, so no tile ever gets softer.
        var allowPreview = sourceBytes is not null && entry.Variant == ThumbnailVariant.Small
            && (state is not { Status: ThumbnailStatus.Completed } || provisional);
        var request = new ThumbnailRenderRequest(sourcePath, asset.MediaType, asset.Extension, ToSize(entry.Variant), outputPath, allowPreview);
        var isVideo = ThumbnailRenderer.IsVideo(asset.MediaType, asset.Extension);

        var result = await RenderWithTimeoutAsync(request, sourceBytes, isVideo, cancellationToken).ConfigureAwait(false);
        if (provisional && result.Status != ThumbnailRenderStatus.Ready && state!.RelativePath is { } previewPath
            && TryResolveCacheFile(previewPath) is { } previewFile)
        {
            // The full photo could not be decoded now: the thumbnail from its preview stays, kept as final so the idle
            // pass does not try again and again. A preview tile is never replaced by an error.
            await store.CompleteAsync(asset.Id, entry.Variant, ThumbnailStatus.Completed, previewPath, fingerprint, null, ThumbnailRenderer.CacheVersion, null, cancellationToken)
                .ConfigureAwait(false);
            return new ThumbnailUpdate(asset.Id, entry.Variant, ThumbnailStatus.Completed, previewFile, null, FromCache: true);
        }

        var storedFingerprint = fingerprint;
        if (result is { Status: ThumbnailRenderStatus.Ready, Provisional: true })
        {
            // A thumbnail from an embedded preview gets its own file name and a marked fingerprint: the idle pass (and
            // any request from a tile on screen) makes it again from the full photo, and the new file quietly replaces it.
            storedFingerprint = ThumbnailStateStore.ProvisionalFingerprintPrefix + fingerprint;
            var provisionalPath = ThumbnailCacheLayout.RelativePath(entry.AssetId, ToSize(entry.Variant), storedFingerprint);
            File.Move(outputPath, ThumbnailCacheLayout.ToAbsolute(paths, provisionalPath), overwrite: true);
            relativePath = provisionalPath;
        }

        var update = await FinishAsync(entry, asset, result, attempts + 1, storedFingerprint, result.Status == ThumbnailRenderStatus.Ready ? relativePath : null, cancellationToken)
            .ConfigureAwait(false);
        if (result.Status == ThumbnailRenderStatus.Ready && state?.RelativePath is { } previousPath
            && !string.Equals(previousPath, relativePath, StringComparison.OrdinalIgnoreCase))
        {
            // The original changed: the previous cache file is no longer referenced by anything.
            DeleteCacheFile(previousPath);
        }

        return update;
    }

    private void DeleteCacheFile(string relativePath)
    {
        try
        {
            var cacheRoot = Path.GetFullPath(Path.Combine(paths.Root, LibraryPaths.ThumbnailCacheRelativePath.Replace('/', Path.DirectorySeparatorChar)))
                + Path.DirectorySeparatorChar;
            var absolute = AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, relativePath);
            if (absolute.StartsWith(cacheRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(absolute))
            {
                File.Delete(absolute);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            // A stale cache file is harmless; it is only disk space.
        }
    }

    private async Task<ThumbnailRenderResult> RenderWithTimeoutAsync(ThumbnailRenderRequest request, byte[]? sourceBytes, bool isVideo, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (overdueRenders.TryGetValue(request.SourcePath, out var overdue) && !overdue.IsCompleted)
            {
                // T85/T88: the decoder of an earlier attempt that ran out of time is still busy with this file (a decoder
                // call cannot be stopped). A new attempt now would only add a second copy of it; this one counts as timed out.
                return ThumbnailRenderResult.Transient(ThumbnailErrorCategories.Timeout);
            }
        }

        // A movie's key frames are decoded from memory in a fraction of a second; only a decoder that reads the file
        // takes the one video slot (T96).
        var takesVideoSlot = isVideo && sourceBytes is null;
        if (takesVideoSlot)
        {
            await videoSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            // T125: a thumbnail that takes long shows in the work log and in Library health by its file's name.
            using var watch = LongWork.Begin("Making the thumbnail", request.SourcePath);
            using var attemptCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var timeout = isVideo ? options.VideoTimeout : options.ImageTimeout;
            var render = Task.Run(() => renderer.Render(request, sourceBytes, attemptCancellation.Token), CancellationToken.None);
            var finished = await Task.WhenAny(render, Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (finished != render)
            {
                attemptCancellation.Cancel();
                // The decoder call may not observe cancellation; it finishes in the background, and no further attempt for
                // this file starts until it has.
                lock (gate)
                {
                    overdueRenders[request.SourcePath] = render;
                }

                _ = render.ContinueWith(
                    task =>
                    {
                        _ = task.Exception;
                        lock (gate)
                        {
                            if (overdueRenders.TryGetValue(request.SourcePath, out var current) && ReferenceEquals(current, task))
                            {
                                overdueRenders.Remove(request.SourcePath);
                            }
                        }
                    },
                    TaskScheduler.Default);
                return ThumbnailRenderResult.Transient(ThumbnailErrorCategories.Timeout);
            }

            return await render.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ThumbnailRenderResult.Transient(ThumbnailErrorCategories.Timeout);
        }
        finally
        {
            if (takesVideoSlot)
            {
                videoSlots.Release();
            }
        }
    }

    private async Task<ThumbnailUpdate> FinishAsync(
        Entry entry,
        Asset asset,
        ThumbnailRenderResult result,
        int attempts,
        string? fingerprint,
        string? relativePath,
        CancellationToken cancellationToken)
    {
        ThumbnailStatus status;
        switch (result.Status)
        {
            case ThumbnailRenderStatus.Ready:
                status = ThumbnailStatus.Completed;
                Interlocked.Increment(ref generated);
                break;
            case ThumbnailRenderStatus.Unsupported:
                status = ThumbnailStatus.Unsupported;
                Interlocked.Increment(ref unsupported);
                break;
            case ThumbnailRenderStatus.TransientFailure when attempts < options.MaxAttempts:
                // Bounded retry: back to Pending, picked up by the backlog after RetryDelay.
                status = ThumbnailStatus.Pending;
                Interlocked.Increment(ref requeued);
                break;
            default:
                status = ThumbnailStatus.Failed;
                Interlocked.Increment(ref failed);
                break;
        }

        await store.CompleteAsync(
                asset.Id,
                entry.Variant,
                status,
                relativePath,
                fingerprint,
                result.ErrorCategory,
                ThumbnailRenderer.CacheVersion,
                result.DurationMs,
                cancellationToken)
            .ConfigureAwait(false);

        var absolute = status == ThumbnailStatus.Completed && relativePath is not null
            ? ThumbnailCacheLayout.ToAbsolute(paths, relativePath)
            : null;
        return new ThumbnailUpdate(asset.Id, entry.Variant, status, absolute, result.ErrorCategory, result.DurationMs);
    }

    private string? TryResolveCacheFile(string relativePath)
    {
        try
        {
            var absolute = AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, relativePath);
            return File.Exists(absolute) ? absolute : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// T128: with nothing left to make, the backlog is looked at again on news (the catalog changed, Resume) or after this
    /// long. It used to ask the catalog every 5 s: about 700 KB/s of reads with all previews done.
    /// </summary>
    public static readonly TimeSpan IdleBacklogLook = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim backlogWake = new(0);
    private volatile bool backlogEmpty;
    private int improvingPreviews;

    /// <summary>T128: previews made from an embedded preview are being made again from the full photo (true), or are done.</summary>
    public event EventHandler<bool>? ImprovingPreviewsChanged;

    private void SetImproving(bool improving)
    {
        if (Interlocked.Exchange(ref improvingPreviews, improving ? 1 : 0) != (improving ? 1 : 0))
        {
            ImprovingPreviewsChanged?.Invoke(this, improving);
        }
    }

    private async Task BacklogLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await RefillBacklogAsync(cancellationToken).ConfigureAwait(false);
                if (backlogEmpty)
                {
                    await backlogWake.WaitAsync(IdleBacklogLook, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // A busy or locked database is retried on the next tick.
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private void NotifyBacklogConsumed()
    {
        bool lowWater;
        lock (gate)
        {
            lowWater = backlogQueued < options.BacklogWindow / 3;
        }

        if (lowWater)
        {
            StartRefill();
        }
    }

    private void StartRefill()
    {
        lock (gate)
        {
            if (!options.EnableBacklog || disposed || shutdown.IsCancellationRequested)
            {
                return;
            }

            var previous = refillTask;
            refillTask = previous.IsCompleted
                ? RefillBacklogAsync(shutdown.Token)
                : previous;
        }
    }

    private async Task RefillBacklogAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref backlogRefillRunning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            int room;
            lock (gate)
            {
                room = options.BacklogWindow - backlogQueued;
            }

            if (room <= 0)
            {
                return;
            }

            var ids = await store.ListBacklogAsync(
                    room + 64,
                    DateTimeOffset.UtcNow - options.RetryDelay,
                    cancellationToken,
                    ThumbnailRenderer.CacheVersion,
                    skipPendingDetails: options.ImportPassFeedsThumbnails)
                .ConfigureAwait(false);
            var improving = false;
            if (ids.Count == 0 && options.ImportPassFeedsThumbnails)
            {
                // Idle: thumbnails that came from an embedded preview are made again from the full photo, newest first.
                ids = await store.ListProvisionalAsync(room, cancellationToken).ConfigureAwait(false);
                improving = ids.Count > 0;
            }

            backlogEmpty = ids.Count == 0;
            SetImproving(improving);

            lock (gate)
            {
                foreach (var id in ids)
                {
                    if (backlogQueued >= options.BacklogWindow)
                    {
                        break;
                    }

                    if (!entries.ContainsKey((id, ThumbnailVariant.Small)))
                    {
                        Enqueue(id, ThumbnailVariant.Small, ThumbnailPriority.Backlog);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // Try again on the next tick.
        }
        finally
        {
            Volatile.Write(ref backlogRefillRunning, 0);
        }
    }

    private static ThumbnailSize ToSize(ThumbnailVariant variant)
        => variant == ThumbnailVariant.Small ? ThumbnailSize.Small : ThumbnailSize.Medium;

    private enum EntryState
    {
        Queued,
        Running
    }

    private sealed class Entry
    {
        public Entry(string assetId, ThumbnailVariant variant, ThumbnailPriority priority)
        {
            AssetId = assetId;
            Variant = variant;
            Priority = priority;
        }

        public string AssetId { get; }

        public ThumbnailVariant Variant { get; }

        public ThumbnailPriority Priority { get; set; }

        public int Version { get; set; }

        public EntryState State { get; set; } = EntryState.Queued;

        /// <summary>Handed over by the import pass, which has read the file (made even while its details still wait).</summary>
        public bool FromImportPass { get; set; }

        /// <summary>Bytes the import pass handed over with a queued thumbnail (T96); counted in queuedSourceBytes.</summary>
        public byte[]? SourceBytes { get; set; }

        public TaskCompletionSource<ThumbnailUpdate> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
