using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>Progress of one background duplicate-hash pass (for a later "Checking for duplicates…" indicator).</summary>
public sealed record HashBackfillProgress(int Processed, int Total);

/// <summary>Outcome of one pass.</summary>
public sealed record HashBackfillPassResult(
    int Pending,
    int Hashed,
    int Discarded,
    int SkippedCloudOnly,
    int SkippedUnavailable,
    int Failed,
    bool HasMore,
    TimeSpan Duration)
{
    public int Processed => Hashed + Discarded + SkippedCloudOnly + SkippedUnavailable + Failed;
}

/// <summary>
/// Computes SHA-256 for duplicate candidates only: files whose size matches another file in the library
/// (<see cref="HashBackfillStore"/>). Files are only read, never written: without the library lock, sequentially with a
/// 1 MB buffer, sharing read, write and delete with other programs, at most two at once and one per library folder.
/// Size and modification time are compared before and after reading; a file that changed meanwhile is not recorded.
/// Cloud-only placeholders (OneDrive "files on demand") are skipped so reading never downloads them, and so are
/// folders that cannot be reached. Between files the pass waits while the user scrolls or an import runs.
/// </summary>
public sealed class HashBackfillRunner
{
    private readonly LibraryPaths paths;
    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;
    private readonly Func<bool> isPaused;
    private readonly int maxParallel;
    private readonly int batchSize;
    private readonly Func<HashCandidate, Task>? beforeRead;
    private readonly Func<HashCandidate, Task>? afterRead;

    /// <param name="writeGate">Wraps each batch write (the library write lock in the app).</param>
    /// <param name="isPaused">True while background hashing must wait (an import is running).</param>
    /// <param name="afterRead">Test hook: runs after a file was read and before it is checked again.</param>
    public HashBackfillRunner(
        LibraryPaths paths,
        Func<Func<Task>, CancellationToken, Task>? writeGate = null,
        Func<bool>? isPaused = null,
        int maxParallel = 2,
        int batchSize = 64,
        Func<HashCandidate, Task>? beforeRead = null,
        Func<HashCandidate, Task>? afterRead = null)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.writeGate = writeGate ?? ((write, _) => write());
        this.isPaused = isPaused ?? (() => false);
        this.maxParallel = Math.Clamp(maxParallel, 1, 2);
        this.batchSize = Math.Max(1, batchSize);
        this.beforeRead = beforeRead;
        this.afterRead = afterRead;
    }

    public event EventHandler<HashBackfillProgress>? Progress;

    /// <summary>
    /// Hashes the candidates that have no current hash. With <paramref name="budget"/> the pass stops starting new
    /// files after that time and reports <see cref="HashBackfillPassResult.HasMore"/>.
    /// </summary>
    public async Task<HashBackfillPassResult> RunAsync(TimeSpan? budget = null, CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.UtcNow;
        var store = new HashBackfillStore(paths);
        var pending = await store.ListPendingAsync(cancellationToken).ConfigureAwait(false);
        var state = new PassState(pending, budget is { } limit ? started + limit : null);
        if (pending.Count == 0)
        {
            return state.ToResult(0, hasMore: false, TimeSpan.Zero);
        }

        Progress?.Invoke(this, new HashBackfillProgress(0, pending.Count));
        var workers = Enumerable.Range(0, Math.Min(maxParallel, pending.Count))
            .Select(_ => WorkAsync(store, state, cancellationToken))
            .ToArray();
        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        finally
        {
            // Whatever was hashed before a cancellation or failure is still kept.
            await FlushAsync(store, state, force: true, CancellationToken.None).ConfigureAwait(false);
        }

        return state.ToResult(pending.Count, state.HasMore, DateTimeOffset.UtcNow - started);
    }

    private async Task WorkAsync(HashBackfillStore store, PassState state, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await WaitForTurnAsync(cancellationToken).ConfigureAwait(false);
            var take = state.TryTake(out var candidate);
            if (take == Take.Done)
            {
                return;
            }

            if (take == Take.Wait)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                var outcome = await HashOneAsync(candidate, state, cancellationToken).ConfigureAwait(false);
                state.Record(candidate, outcome);
            }
            finally
            {
                state.Release(candidate);
            }

            Progress?.Invoke(this, new HashBackfillProgress(state.Processed, state.Total));
            await FlushAsync(store, state, force: false, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Waits while an import runs and while the user is scrolling (delayed, never skipped).</summary>
    private async Task WaitForTurnAsync(CancellationToken cancellationToken)
    {
        while (isPaused())
        {
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        await InteractionGovernor.WaitForQuietAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<Outcome> HashOneAsync(HashCandidate candidate, PassState state, CancellationToken cancellationToken)
    {
        string path;
        try
        {
            if (candidate.ResolveRoot(paths) is { } root && !Directory.Exists(root))
            {
                state.MarkRootUnavailable(candidate.RootKey);
                return Outcome.Unavailable;
            }

            path = candidate.ResolveAbsolutePath(paths);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return Outcome.Failed;
        }

        var before = FileFacts.Read(path);
        if (before is null)
        {
            return Outcome.Unavailable;
        }

        if (before.Value.IsCloudOnly)
        {
            return Outcome.CloudOnly;
        }

        if (!Matches(candidate, before.Value))
        {
            // Changed since the reconciler last saw it; the next reconciliation records the change, then it is hashed.
            return Outcome.Discarded;
        }

        if (beforeRead is not null)
        {
            await beforeRead(candidate).ConfigureAwait(false);
        }

        string sha256;
        try
        {
            sha256 = await FileContentHasher.ComputeSha256Async(path, yieldToInput: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Outcome.Failed;
        }

        if (afterRead is not null)
        {
            await afterRead(candidate).ConfigureAwait(false);
        }

        var after = FileFacts.Read(path);
        if (after is null || after.Value.Length != before.Value.Length || after.Value.MtimeTicks != before.Value.MtimeTicks)
        {
            return Outcome.Discarded;
        }

        state.AddResult(new HashBackfillResult(candidate.AssetId, sha256, candidate.FileSize, candidate.SourceMtimeTicks));
        return Outcome.Hashed;
    }

    private static bool Matches(HashCandidate candidate, FileFacts facts)
        => facts.Length == candidate.FileSize
           && (candidate.SourceMtimeTicks is not { } mtime || facts.MtimeTicks == mtime);

    private async Task FlushAsync(HashBackfillStore store, PassState state, bool force, CancellationToken cancellationToken)
    {
        var batch = state.TakeBatch(force ? 1 : batchSize);
        if (batch.Count == 0)
        {
            return;
        }

        await writeGate(async () => state.AddWritten(await store.ApplyAsync(batch, cancellationToken).ConfigureAwait(false)), cancellationToken)
            .ConfigureAwait(false);
    }

    private enum Take
    {
        Got,
        Wait,
        Done
    }

    private enum Outcome
    {
        Hashed,
        Discarded,
        CloudOnly,
        Unavailable,
        Failed
    }

    /// <summary>The queue of one pass: at most one file per root in flight, results waiting to be written.</summary>
    private sealed class PassState
    {
        private readonly object gate = new();
        private readonly Dictionary<string, Queue<HashCandidate>> queues = new(StringComparer.Ordinal);
        private readonly List<string> rootOrder = [];
        private readonly HashSet<string> busyRoots = new(StringComparer.Ordinal);
        private readonly List<HashBackfillResult> results = [];
        private readonly DateTimeOffset? deadline;
        private int nextRoot;
        private int remaining;

        public PassState(IReadOnlyList<HashCandidate> candidates, DateTimeOffset? deadline)
        {
            this.deadline = deadline;
            Total = candidates.Count;
            remaining = candidates.Count;
            foreach (var candidate in candidates)
            {
                if (!queues.TryGetValue(candidate.RootKey, out var queue))
                {
                    queues[candidate.RootKey] = queue = new Queue<HashCandidate>();
                    rootOrder.Add(candidate.RootKey);
                }

                queue.Enqueue(candidate);
            }
        }

        public int Total { get; }

        public int Processed { get; private set; }

        public int Hashed { get; private set; }

        public int Written { get; private set; }

        public int Discarded { get; private set; }

        public int CloudOnly { get; private set; }

        public int Unavailable { get; private set; }

        public int Failed { get; private set; }

        public bool HasMore { get; private set; }

        /// <summary>Next file from a root no other worker is reading, or why there is none right now.</summary>
        public Take TryTake(out HashCandidate candidate)
        {
            candidate = null!;
            lock (gate)
            {
                if (remaining == 0)
                {
                    return Take.Done;
                }

                if (deadline is { } end && DateTimeOffset.UtcNow >= end)
                {
                    HasMore = true;
                    return Take.Done;
                }

                for (var step = 0; step < rootOrder.Count; step++)
                {
                    var root = rootOrder[(nextRoot + step) % rootOrder.Count];
                    if (busyRoots.Contains(root) || queues[root].Count == 0)
                    {
                        continue;
                    }

                    candidate = queues[root].Dequeue();
                    remaining--;
                    busyRoots.Add(root);
                    nextRoot = (nextRoot + step + 1) % rootOrder.Count;
                    return Take.Got;
                }

                // Every root with files left is being read by the other worker.
                return Take.Wait;
            }
        }

        public void Release(HashCandidate candidate)
        {
            lock (gate)
            {
                busyRoots.Remove(candidate.RootKey);
            }
        }

        /// <summary>The folder cannot be reached: its other files are skipped in this pass without touching the disk.</summary>
        public void MarkRootUnavailable(string rootKey)
        {
            lock (gate)
            {
                var skipped = queues[rootKey].Count;
                queues[rootKey].Clear();
                remaining -= skipped;
                Processed += skipped;
                Unavailable += skipped;
            }
        }

        public void AddResult(HashBackfillResult result)
        {
            lock (gate)
            {
                results.Add(result);
            }
        }

        public void Record(HashCandidate candidate, Outcome outcome)
        {
            lock (gate)
            {
                Processed++;
                switch (outcome)
                {
                    case Outcome.Hashed:
                        Hashed++;
                        break;
                    case Outcome.Discarded:
                        Discarded++;
                        break;
                    case Outcome.CloudOnly:
                        CloudOnly++;
                        break;
                    case Outcome.Unavailable:
                        Unavailable++;
                        break;
                    default:
                        Failed++;
                        break;
                }
            }
        }

        public List<HashBackfillResult> TakeBatch(int minimum)
        {
            lock (gate)
            {
                if (results.Count < minimum)
                {
                    return [];
                }

                var batch = results.ToList();
                results.Clear();
                return batch;
            }
        }

        public void AddWritten(int count)
        {
            lock (gate)
            {
                Written += count;
            }
        }

        public HashBackfillPassResult ToResult(int pending, bool hasMore, TimeSpan duration)
        {
            lock (gate)
            {
                // Hashes the catalog refused (the asset changed between reading and writing) count as discarded.
                return new HashBackfillPassResult(
                    pending, Written, Discarded + (Hashed - Written), CloudOnly, Unavailable, Failed, hasMore, duration);
            }
        }
    }
}
