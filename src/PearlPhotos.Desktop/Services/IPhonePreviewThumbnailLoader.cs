using System.IO;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Import;

namespace PearlPhotos.Desktop;

/// <summary>Reads the thumbnails of some items of a scan session into a folder (the isolated helper, or a stand-in).</summary>
public delegate Task<IPhoneThumbnailBatchResult> IPhoneThumbnailFetch(
    string sessionId,
    IReadOnlyList<string> candidateIds,
    string outputDirectory,
    Action<string> onReady,
    CancellationToken cancellationToken);

public sealed record IPhoneThumbnailLoaderOptions
{
    /// <summary>Items asked of the iPhone at a time (about a screenful's row or two).</summary>
    public int BatchSize { get; init; } = 12;

    /// <summary>Thumbnails decoded at once, off the UI thread.</summary>
    public int DecodeConcurrency { get; init; } = 2;

    /// <summary>The session's thumbnail folder never grows beyond this; the oldest files not on screen go first.</summary>
    public long MaxCacheBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Decoded pictures kept for tiles that scrolled away (so scrolling back shows them at once).</summary>
    public int DecodedCapacity { get; init; } = 300;

    /// <summary>After the iPhone was busy or not there, how long before trying again.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>After this many batches in a row fail, no more thumbnails are asked in this session.</summary>
    public int MaxFailedBatches { get; init; } = 3;

    /// <summary>How long after a file didn't answer (a fault, or a stub of a few hundred bytes) it is asked again, and how many times.</summary>
    public IReadOnlyList<TimeSpan> AskAgainAfter { get; init; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(20)];

    /// <summary>Where the session folders are (inside Pearl's temporary thumbnail folder; tests use a folder of their own).</summary>
    public string CacheRoot { get; init; } = IPhoneThumbnailCache.Root;

    /// <summary>
    /// T40: how long the loader lets tiles come on screen before it takes a batch. Tiles show one by one in a layout
    /// pass; without this the first batch held only the first tile and the rest waited for another helper run.
    /// </summary>
    public TimeSpan GatherDelay { get; init; } = TimeSpan.FromMilliseconds(40);
}

/// <summary>
/// The thumbnails of iPhone Import's grid (T34). Only tiles on screen are wanted (the view says which); the most
/// recently shown come first. One batch at a time is asked of the iPhone through the isolated helper, and a batch whose
/// tiles all scrolled away is stopped. Nothing is asked while paused (an import copies, a scan looks, the page is not
/// shown). The files live in Pearl's temporary folder for this scan session only, within a size limit, and are removed
/// with a new scan and when Pearl closes. Pictures are decoded off the UI thread, turned upright once by the file's
/// own EXIF orientation. An item without a thumbnail keeps its placeholder and is not asked again; one that didn't answer
/// is asked again a few times while on screen, after longer and longer pauses, and again when it comes back on screen.
/// </summary>
public sealed class IPhonePreviewThumbnailLoader : IDisposable
{
    private readonly IPhoneThumbnailFetch fetch;
    private readonly Func<string, ImageSource?> decode;
    private readonly Action<Action> post;
    private readonly IPhoneThumbnailLoaderOptions options;
    private readonly object gate = new();
    private readonly LinkedList<IPhoneMediaCandidateRowViewModel> wanted = new();
    private readonly Dictionary<string, LinkedListNode<IPhoneMediaCandidateRowViewModel>> wantedById = new(StringComparer.Ordinal);
    // No thumbnail, or reading it failed: the placeholder stays and the item is not asked again in this session.
    private readonly HashSet<string> unavailable = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Asked, DateTime Next)> askAgain = new(StringComparer.Ordinal);
    private readonly HashSet<string> gaveUp = new(StringComparer.Ordinal);
    private readonly HashSet<string> decoding = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> cachedFiles = new(StringComparer.Ordinal);
    private readonly LinkedList<string> cacheOrder = new();
    private readonly LinkedList<(string Id, ImageSource Image)> decoded = new();
    private readonly Dictionary<string, LinkedListNode<(string Id, ImageSource Image)>> decodedById = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim decodeGate;
    private readonly SemaphoreSlim signal = new(0, int.MaxValue);
    private readonly CancellationTokenSource lifetime = new();
    private string? sessionId;
    private string? directory;
    private bool paused = true;
    private int failedBatches;
    private long cachedBytes;
    private CancellationTokenSource? batchStop;
    private HashSet<string>? batchPending;
    private TaskCompletionSource idle = NewIdle(completed: true);
    private Task? worker;

    public IPhonePreviewThumbnailLoader(
        IPhoneThumbnailFetch fetch,
        Func<string, ImageSource?>? decode = null,
        Action<Action>? post = null,
        IPhoneThumbnailLoaderOptions? options = null)
    {
        this.fetch = fetch ?? throw new ArgumentNullException(nameof(fetch));
        this.decode = decode ?? DecodeUpright;
        this.post = post ?? (action => action());
        this.options = options ?? new IPhoneThumbnailLoaderOptions();
        decodeGate = new SemaphoreSlim(Math.Max(1, this.options.DecodeConcurrency));
    }

    /// <summary>Ids asked of the iPhone so far, in order (tests and the design capture's log).</summary>
    public List<string> RequestedIds { get; } = [];

    public long CachedBytes
    {
        get
        {
            lock (gate)
            {
                return cachedBytes;
            }
        }
    }

    public string? CacheDirectory => directory;

    /// <summary>
    /// A new scan session: the previous session's thumbnails (and any left by a Pearl that didn't close cleanly) are
    /// removed, and nothing is wanted until tiles show.
    /// </summary>
    public void Begin(string? newSessionId)
    {
        StopBatch();
        lock (gate)
        {
            sessionId = string.IsNullOrWhiteSpace(newSessionId) ? null : newSessionId;
            directory = sessionId is null ? null : IPhoneThumbnailCache.SessionDirectory(sessionId, options.CacheRoot);
            wanted.Clear();
            wantedById.Clear();
            unavailable.Clear();
            askAgain.Clear();
            gaveUp.Clear();
            decoding.Clear();
            cachedFiles.Clear();
            cacheOrder.Clear();
            decoded.Clear();
            decodedById.Clear();
            cachedBytes = 0;
            failedBatches = 0;
        }

        DeleteSessionFolders(options.CacheRoot, keep: directory);
    }

    /// <summary>Paused while an import copies, a scan looks, or the page is not shown: nothing is asked of the iPhone.</summary>
    public bool IsPaused
    {
        get
        {
            lock (gate)
            {
                return paused;
            }
        }
        set
        {
            // T40: set under the lock that also takes a batch, so a batch is either taken before the pause (and stopped
            // just below) or not at all; before, one could start between the worker's look at the pause and its take.
            lock (gate)
            {
                paused = value;
            }

            if (value)
            {
                StopBatch();
            }
            else
            {
                Kick();
            }
        }
    }

    /// <summary>Waits until no batch is running (an import starts only when the helper has let go of the iPhone).</summary>
    public Task WhenIdleAsync()
    {
        lock (gate)
        {
            return idle.Task;
        }
    }

    /// <summary>
    /// Waits until the tiles on screen have their pictures (or none can be had), for at most <paramref name="longest"/>:
    /// the turn thumbnails get between two steps of reading the iPhone (T73b). Unlike <see cref="WhenIdleAsync"/> it also
    /// waits for a batch that is wanted and hasn't started yet.
    /// </summary>
    public async Task WhenWantedReadAsync(TimeSpan longest, CancellationToken cancellationToken = default)
    {
        var until = DateTime.UtcNow + longest;
        while (DateTime.UtcNow < until && HasWantedLeft())
        {
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private bool HasWantedLeft()
    {
        lock (gate)
        {
            return !idle.Task.IsCompleted
                   || wanted.Any(row => !row.HasThumbnail && !unavailable.Contains(row.ThumbnailCandidateId) && !gaveUp.Contains(row.ThumbnailCandidateId));
        }
    }

    /// <summary>
    /// The picture of the same file in the previous list (T73b: a reading step's list replaces the one on screen): kept
    /// as this tile's, so it isn't read from the iPhone again.
    /// </summary>
    public void Adopt(IPhoneMediaCandidateRowViewModel row, ImageSource image)
    {
        ArgumentNullException.ThrowIfNull(row);
        var id = row.ThumbnailCandidateId;
        lock (gate)
        {
            if (!decodedById.ContainsKey(id))
            {
                decodedById[id] = decoded.AddFirst((id, image));
                while (decoded.Count > options.DecodedCapacity)
                {
                    var last = decoded.Last!;
                    decoded.RemoveLast();
                    decodedById.Remove(last.Value.Id);
                }
            }
        }

        row.Thumbnail = image;
    }

    /// <summary>A tile came on screen.</summary>
    public void Want(IPhoneMediaCandidateRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var id = row.ThumbnailCandidateId;
        ImageSource? ready = null;
        lock (gate)
        {
            if (wantedById.Remove(id, out var existing))
            {
                wanted.Remove(existing);
            }

            wantedById[id] = wanted.AddFirst(row);

            // Back on screen: one that didn't answer gets its asks again.
            if (gaveUp.Remove(id))
            {
                askAgain.Remove(id);
            }

            if (decodedById.TryGetValue(id, out var node))
            {
                decoded.Remove(node);
                decoded.AddFirst(node);
                ready = node.Value.Image;
            }
        }

        if (ready is not null)
        {
            row.Thumbnail = ready;
            return;
        }

        Kick();
    }

    /// <summary>A tile left the screen: it is no longer asked for, and a batch of only such tiles stops.</summary>
    public void Unwant(IPhoneMediaCandidateRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        CancellationTokenSource? stop = null;
        lock (gate)
        {
            if (wantedById.Remove(row.ThumbnailCandidateId, out var node))
            {
                wanted.Remove(node);
            }

            if (batchPending is { Count: > 0 } pending && !pending.Any(wantedById.ContainsKey))
            {
                stop = batchStop;
            }
        }

        stop?.Cancel();
    }

    public void Dispose()
    {
        lifetime.Cancel();
        StopBatch();
        signal.Release();
        Begin(null);
    }

    private void Kick()
    {
        lock (gate)
        {
            worker ??= Task.Run(RunAsync);
        }

        signal.Release();
    }

    private void StopBatch()
    {
        CancellationTokenSource? stop;
        lock (gate)
        {
            stop = batchStop;
        }

        stop?.Cancel();
    }

    private async Task RunAsync()
    {
        var token = lifetime.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await signal.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // T40: tiles that come on screen together go in one batch.
            if (options.GatherDelay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(options.GatherDelay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                // The wake-ups of those tiles are answered by the batch taken next.
                while (signal.Wait(0))
                {
                }
            }

            while (!token.IsCancellationRequested && TakeBatch() is { } batch)
            {
                await RunBatchAsync(batch, token).ConfigureAwait(false);
            }
        }
    }

    private sealed record Batch(string SessionId, string Directory, List<IPhoneMediaCandidateRowViewModel> Rows);

    /// <summary>The next tiles to read: on screen, newest first, not read yet; those already in the folder are decoded now.</summary>
    private Batch? TakeBatch()
    {
        var fromDisk = new List<(IPhoneMediaCandidateRowViewModel Row, string Path)>();
        Batch? batch = null;
        lock (gate)
        {
            if (paused || sessionId is null || directory is null || failedBatches >= options.MaxFailedBatches)
            {
                return null;
            }

            var now = DateTime.UtcNow;
            var rows = new List<IPhoneMediaCandidateRowViewModel>();
            DateTime? soonest = null;
            foreach (var row in wanted)
            {
                var id = row.ThumbnailCandidateId;
                if (unavailable.Contains(id) || gaveUp.Contains(id) || decodedById.ContainsKey(id) || decoding.Contains(id) || rows.Any(other => other.ThumbnailCandidateId == id))
                {
                    continue;
                }

                if (askAgain.TryGetValue(id, out var again) && again.Next > now)
                {
                    soonest = soonest is { } earlier && earlier < again.Next ? earlier : again.Next;
                    continue;
                }

                if (cachedFiles.ContainsKey(id))
                {
                    decoding.Add(id);
                    fromDisk.Add((row, IPhoneThumbnailCache.FileFor(directory, id)));
                    continue;
                }

                rows.Add(row);
                if (rows.Count == options.BatchSize)
                {
                    break;
                }
            }

            // Nothing is due yet: look again when the first one is.
            if (rows.Count == 0 && soonest is { } due)
            {
                _ = Task.Delay(due - now + TimeSpan.FromMilliseconds(30), lifetime.Token).ContinueWith(_ => signal.Release(), TaskScheduler.Default);
            }

            if (rows.Count > 0)
            {
                batch = new Batch(sessionId, directory, rows);
                batchStop = new CancellationTokenSource();
                batchPending = rows.Select(row => row.ThumbnailCandidateId).ToHashSet(StringComparer.Ordinal);
                if (idle.Task.IsCompleted)
                {
                    idle = NewIdle(completed: false);
                }
            }
        }

        foreach (var (row, path) in fromDisk)
        {
            _ = DecodeAsync(row.ThumbnailCandidateId, path);
        }

        return batch;
    }

    private async Task RunBatchAsync(Batch batch, CancellationToken token)
    {
        CancellationTokenSource stop;
        lock (gate)
        {
            stop = batchStop!;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        var ids = batch.Rows.Select(row => row.ThumbnailCandidateId).Distinct(StringComparer.Ordinal).ToList();
        lock (gate)
        {
            RequestedIds.AddRange(ids);
        }

        IPhoneThumbnailBatchResult result;
        try
        {
            result = await fetch(batch.SessionId, ids, batch.Directory, id => OnReady(batch, id), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result = new IPhoneThumbnailBatchResult(true, IPhoneThumbnailBatchStatuses.Stopped, []);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = new IPhoneThumbnailBatchResult(false, IPhoneThumbnailBatchStatuses.Failed, [], 0, ex.GetType().Name, ex.Message);
        }

        var retryLater = false;
        TimeSpan? wake = null;
        TaskCompletionSource done;
        lock (gate)
        {
            foreach (var item in result.Items)
            {
                if (item.Status == IPhoneThumbnailStatuses.Ready)
                {
                    TrackFile(batch.Directory, item.CandidateId);
                }

                // No thumbnail: the placeholder stays, and the item is not asked again.
                if (item.Status == IPhoneThumbnailStatuses.NoThumbnail)
                {
                    unavailable.Add(item.CandidateId);
                }

                if (item.Status == IPhoneThumbnailStatuses.Failed)
                {
                    var asked = askAgain.GetValueOrDefault(item.CandidateId).Asked;
                    if (asked < options.AskAgainAfter.Count)
                    {
                        var after = options.AskAgainAfter[asked];
                        askAgain[item.CandidateId] = (asked + 1, DateTime.UtcNow + after);
                        wake = wake is { } soonest && soonest < after ? soonest : after;
                    }
                    else
                    {
                        gaveUp.Add(item.CandidateId);
                    }
                }
            }

            switch (result.Status)
            {
                case IPhoneThumbnailBatchStatuses.Completed or IPhoneThumbnailBatchStatuses.Stopped:
                    failedBatches = 0;
                    break;
                case IPhoneThumbnailBatchStatuses.Busy or IPhoneThumbnailBatchStatuses.DeviceNotConnected:
                    retryLater = true;
                    failedBatches++;
                    break;
                default:
                    // Timed out, crashed or refused: the batch's tiles keep their placeholders.
                    failedBatches++;
                    foreach (var id in ids.Where(id => !cachedFiles.ContainsKey(id)))
                    {
                        unavailable.Add(id);
                    }

                    break;
            }

            batchStop = null;
            batchPending = null;
            done = idle;
        }

        // T40: the batch's stop is not disposed: Unwant, a pause or a new session may have taken it under the lock and
        // cancel it a moment later, which on a disposed source throws on the UI thread. It holds no timer, so nothing leaks.
        done.TrySetResult();
        if (retryLater && !token.IsCancellationRequested)
        {
            _ = Task.Delay(options.RetryDelay, token).ContinueWith(_ => signal.Release(), TaskScheduler.Default);
        }

        if (wake is { } delay && !token.IsCancellationRequested)
        {
            // A little past the time: a timer can fire just before it.
            _ = Task.Delay(delay + TimeSpan.FromMilliseconds(30), token).ContinueWith(_ => signal.Release(), TaskScheduler.Default);
        }

    }

    /// <summary>Any thread: one thumbnail of the running batch is in its folder.</summary>
    private void OnReady(Batch batch, string candidateId)
    {
        lock (gate)
        {
            batchPending?.Remove(candidateId);
            TrackFile(batch.Directory, candidateId);
            decoding.Add(candidateId);
        }

        _ = DecodeAsync(candidateId, IPhoneThumbnailCache.FileFor(batch.Directory, candidateId));
    }

    private void TrackFile(string folder, string candidateId)
    {
        if (cachedFiles.ContainsKey(candidateId))
        {
            return;
        }

        long size;
        try
        {
            size = new FileInfo(IPhoneThumbnailCache.FileFor(folder, candidateId)).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        cachedFiles[candidateId] = size;
        cacheOrder.AddLast(candidateId);
        cachedBytes += size;
        // Over the limit: the oldest files of tiles not on screen go (they are read again if they come back).
        var node = cacheOrder.First;
        while (cachedBytes > options.MaxCacheBytes && node is not null)
        {
            var next = node.Next;
            if (!wantedById.ContainsKey(node.Value))
            {
                cachedBytes -= cachedFiles[node.Value];
                cachedFiles.Remove(node.Value);
                TryDelete(IPhoneThumbnailCache.FileFor(folder, node.Value));
                cacheOrder.Remove(node);
            }

            node = next;
        }
    }

    private async Task DecodeAsync(string candidateId, string path)
    {
        await decodeGate.WaitAsync().ConfigureAwait(false);
        ImageSource? image;
        try
        {
            image = await Task.Run(() => decode(path)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            image = null;
        }
        finally
        {
            decodeGate.Release();
        }

        if (image is null)
        {
            lock (gate)
            {
                // Not a picture Windows can read: the placeholder stays.
                decoding.Remove(candidateId);
                unavailable.Add(candidateId);
            }

            return;
        }

        List<IPhoneMediaCandidateRowViewModel> rows;
        lock (gate)
        {
            decoding.Remove(candidateId);
            if (decodedById.Remove(candidateId, out var existing))
            {
                decoded.Remove(existing);
            }

            decodedById[candidateId] = decoded.AddFirst((candidateId, image));
            while (decoded.Count > options.DecodedCapacity)
            {
                var last = decoded.Last!;
                decoded.RemoveLast();
                decodedById.Remove(last.Value.Id);
            }

            rows = wanted.Where(row => row.ThumbnailCandidateId == candidateId).ToList();
        }

        if (rows.Count > 0)
        {
            post(() =>
            {
                foreach (var row in rows)
                {
                    row.Thumbnail = image;
                }
            });
        }
    }

    /// <summary>Upright, at most twice the tile's size, from the thumbnail file's own EXIF orientation (applied once).</summary>
    private static ImageSource? DecodeUpright(string path)
    {
        try
        {
            return OrientedImageLoader.LoadForDisplay(path, 264).Image;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Removes the session folders under the root (the previous scan's, or ones a Pearl that didn't close left), but <paramref name="keep"/>.</summary>
    private static void DeleteSessionFolders(string root, string? keep)
    {
        try
        {
            if (!Directory.Exists(root))
            {
                return;
            }

            foreach (var folder in Directory.EnumerateDirectories(root, IPhoneThumbnailCache.SessionPrefix + "*"))
            {
                if (keep is null || !string.Equals(Path.GetFullPath(folder), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFolder(folder);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the temporary folder is Pearl's own and is tried again next time.
        }
    }

    private static void TryDeleteFolder(string folder)
    {
        try
        {
            if (IPhoneThumbnailCache.IsInside(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static TaskCompletionSource NewIdle(bool completed)
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (completed)
        {
            source.SetResult();
        }

        return source;
    }
}
