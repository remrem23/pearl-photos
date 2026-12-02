using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>
/// Fast metadata pass for many files (a newly indexed folder, a large import). Files are read in parallel without
/// the library lock; each batch of results is written in one transaction through <c>writeGate</c>. Originals are only read.
/// <para>
/// T88: one pass reads each new file once, whole, at background I/O priority, and its details and its small thumbnail
/// come from those bytes (<c>thumbnailSink</c>). On a local hard disk the files waiting for details are read in the order
/// they lie on the disk (<see cref="DiskReadOrder"/>), planned once for all of them; elsewhere by folder and
/// name. Keep one runner per open library so the plan is kept between batches.
/// </para>
/// <para>
/// T96: each file is opened once for the whole import. A movie gives its first bytes (an image saved as ".MOV" is found
/// here), its header and the two key frames of its thumbnail, never its media data. The Apple Live Photo evidence of a
/// photo or movie is read from the same bytes and stored, so the Live Photo pass does not open the file again.
/// </para>
/// </summary>
public sealed class MetadataBatchRunner
{
    /// <summary>Files held open at once on a hard disk: 4, 8 and 12 at once read 54, 41 and 28 files/s there (T88).</summary>
    public const int HardDiskReaders = 4;

    /// <summary>The most files planned in one go (the order is planned again when they are done).</summary>
    public const int PlanLimit = 200_000;

    /// <summary>
    /// T125: the longest one file's details may take. A reader that hangs (a decoder that never returns) no longer holds
    /// the queue: the file is tried again later and, after <see cref="MetadataBatchStore.MaxAttempts"/> times, fails.
    /// </summary>
    internal static TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(90);

    private readonly LibraryPaths paths;
    private readonly IMetadataExtractor extractor;
    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;
    private readonly int parallelism;
    private readonly Func<string, byte[]?, CancellationToken, Task>? thumbnailSink;
    private readonly Queue<(Job Job, Asset? Asset)> planned = new();
    private readonly SemaphoreSlim planGate = new(1, 1);
    private int plannedReaders;

    public MetadataBatchRunner(
        LibraryPaths paths,
        IMetadataExtractor? extractor = null,
        Func<Func<Task>, CancellationToken, Task>? writeGate = null,
        int? parallelism = null,
        Func<string, byte[]?, CancellationToken, Task>? thumbnailSink = null)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.extractor = extractor ?? MetadataExtractorFactory.CreateDefault();
        this.writeGate = writeGate ?? ((write, _) => write());
        this.parallelism = parallelism ?? Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
        this.thumbnailSink = thumbnailSink;
    }

    public LibraryPaths Paths => paths;

    /// <summary>Processes one batch of pending metadata jobs. Returns how many were handled (0 when none wait).</summary>
    public async Task<int> RunBatchAsync(int batchSize = 64, CancellationToken cancellationToken = default)
    {
        var store = new MetadataBatchStore(paths);
        var (batch, readers) = await NextBatchAsync(store, batchSize, cancellationToken).ConfigureAwait(false);
        if (batch.Count == 0)
        {
            return 0;
        }

        var results = new MetadataBatchResult[batch.Count];
        var evidence = new LivePhotoEvidenceRow?[batch.Count];
        await Parallel.ForEachAsync(
                Enumerable.Range(0, batch.Count),
                new ParallelOptions { MaxDegreeOfParallelism = readers, CancellationToken = cancellationToken },
                async (index, token) => (results[index], evidence[index]) = await ReadWithinLimitAsync(batch[index].Job, batch[index].Asset, token).ConfigureAwait(false))
            .ConfigureAwait(false);

        try
        {
            await WriteAsync(store, results, evidence.OfType<LivePhotoEvidenceRow>().ToList(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !IsBusy(ex))
        {
            // T125: one file's value the catalog refuses (a NaN coordinate) failed the whole batch, and the same batch was
            // read again on every tick, forever. Now the batch is written file by file: the one at fault fails with its
            // reason and the others are kept. (A busy catalog is no fault of a file: the batch is tried again later.)
            PearlLog.Warning("background", $"Writing the details of {results.Length} files failed ({ex.GetType().Name}); writing them one by one.");
            for (var index = 0; index < results.Length; index++)
            {
                var result = results[index];
                try
                {
                    await WriteAsync(store, [result], evidence[index] is { } row ? [row] : [], cancellationToken).ConfigureAwait(false);
                }
                catch (Exception one) when (one is not OperationCanceledException && !IsBusy(one))
                {
                    PearlLog.Warning("background", $"The details of one file could not be written ({one.GetType().Name}: {one.Message}); it is marked as failed.");
                    await writeGate(() => store.FailAsync(result.Job.Id, $"Pearl could not store its details ({one.GetType().Name}: {one.Message})", cancellationToken), cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        return results.Length;
    }

    private Task WriteAsync(MetadataBatchStore store, IReadOnlyList<MetadataBatchResult> results, IReadOnlyList<LivePhotoEvidenceRow> evidenceRows, CancellationToken cancellationToken)
        => writeGate(
            async () =>
            {
                await store.ApplyAsync(results, cancellationToken).ConfigureAwait(false);
                await new LivePhotoLinkStore(paths).SaveEvidenceAsync(evidenceRows, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);

    /// <summary>The catalog was busy (or a disk hiccup): nothing a file did; the batch waits for the next tick.</summary>
    private static bool IsBusy(Exception exception)
        => exception is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 } or IOException;

    /// <summary>
    /// T125: one file's details within <see cref="ReadTimeout"/>. A reader still busy then is left to finish on its own (a
    /// decoder call cannot be stopped) and the file is read again later; the queue goes on.
    /// </summary>
    private async Task<(MetadataBatchResult Result, LivePhotoEvidenceRow? Evidence)> ReadWithinLimitAsync(Job job, Asset? asset, CancellationToken cancellationToken)
    {
        using var watch = LongWork.Begin("Reading the details", asset?.OriginalFilename);
        var reading = Task.Run(() => ReadAsync(job, asset, cancellationToken), CancellationToken.None);
        try
        {
            return await reading.WaitAsync(ReadTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _ = reading.ContinueWith(task => _ = task.Exception, TaskScheduler.Default);
            PearlLog.Warning("background", $"Reading the details of {asset?.OriginalFilename ?? "a file"} took longer than {ReadTimeout.TotalSeconds:0} s; it is tried again later.");
            return (new MetadataBatchResult(job, null, $"TimedOut: reading its details took longer than {ReadTimeout.TotalSeconds:0} s", TryAgain: true), null);
        }
    }

    /// <summary>
    /// The next files of the plan that still wait, each with its asset as the catalog has it now (the plan may be
    /// minutes old: a file removed or read meanwhile is skipped). Plans again when the plan is used up.
    /// </summary>
    private async Task<(List<(Job Job, Asset? Asset)> Batch, int Readers)> NextBatchAsync(
        MetadataBatchStore store,
        int batchSize,
        CancellationToken cancellationToken)
    {
        await planGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (planned.Count == 0)
            {
                await PlanAsync(store, cancellationToken).ConfigureAwait(false);
            }

            while (planned.Count > 0)
            {
                var part = new List<(Job Job, Asset? Asset)>(batchSize);
                while (part.Count < batchSize && planned.TryDequeue(out var next))
                {
                    part.Add(next);
                }

                var stillPending = await store.FilterPendingAsync(part.Select(item => item.Job.Id).ToList(), cancellationToken).ConfigureAwait(false);
                var current = (await new AssetRepository(paths)
                        .GetByIdsAsync(part.Select(item => item.Job.AssetId).OfType<string>().ToList(), cancellationToken)
                        .ConfigureAwait(false))
                    .ToDictionary(asset => asset.Id, StringComparer.Ordinal);
                var batch = part
                    .Where(item => stillPending.Contains(item.Job.Id))
                    .Select(item => (item.Job, Asset: item.Job.AssetId is { } id && current.TryGetValue(id, out var asset) ? asset : null))
                    .ToList();
                if (batch.Count > 0)
                {
                    return (batch, plannedReaders);
                }
            }

            return ([], plannedReaders);
        }
        finally
        {
            planGate.Release();
        }
    }

    /// <summary>
    /// Lists every file waiting for its details and orders them for reading: by position on a local hard disk, otherwise
    /// by folder and name. Reading positions takes well under a millisecond per file and reads no file data.
    /// </summary>
    private async Task PlanAsync(MetadataBatchStore store, CancellationToken cancellationToken)
    {
        var jobs = await store.ListPendingAsync(PlanLimit, cancellationToken).ConfigureAwait(false);
        if (jobs.Count == 0)
        {
            return;
        }

        var ids = jobs.Select(job => job.AssetId).OfType<string>().Where(id => id.Length > 0).ToList();
        var assets = (await new AssetRepository(paths).GetByIdsAsync(ids, cancellationToken).ConfigureAwait(false))
            .ToDictionary(asset => asset.Id, StringComparer.Ordinal);
        var items = jobs.Select(job => (Job: job, Asset: job.AssetId is { } id && assets.TryGetValue(id, out var asset) ? asset : null)).ToList();
        var ordered = DiskReadOrder.Order(items, item => item.Asset is { } asset ? TryResolve(asset) : null, cancellationToken);
        var onHardDisk = items.Any(item => item.Asset is { } asset && TryResolve(asset) is { } path && DiskReadOrder.IsLocalHardDisk(path));
        plannedReaders = Math.Max(1, onHardDisk ? Math.Min(HardDiskReaders, parallelism) : parallelism);
        foreach (var item in ordered)
        {
            planned.Enqueue(item);
        }
    }

    private string? TryResolve(Asset asset)
    {
        try
        {
            return AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private async Task<(MetadataBatchResult Result, LivePhotoEvidenceRow? Evidence)> ReadAsync(Job job, Asset? asset, CancellationToken cancellationToken)
    {
        if (asset is null)
        {
            return (new MetadataBatchResult(job, null, "Asset was not found for metadata job."), null);
        }

        try
        {
            var fromBytes = extractor as ISourceBytesMetadataExtractor;
            byte[]? sourceBytes = null;
            byte[]? moov = null;
            MetadataExtractionResult result;
            var becamePhoto = false;
            var becameVideo = false;
            var path = TryResolve(asset);
            if (asset.MediaType == MediaType.Photo && path is not null && MediaContentSniffer.IsMovieDisguiseExtension(asset.Extension)
                && MediaContentSniffer.SniffFile(path) == SniffedContent.Movie)
            {
                // T130: a QuickTime movie saved under a photo name (a Live Photo's movie, "IMG_5055_01.HEIC", as some
                // transfer programs write it): a video, read as one in this same pass and paired by its Apple identifier.
                becameVideo = true;
                asset = asset with { MediaType = MediaType.Video };
            }

            if (fromBytes is not null && path is not null && ThumbnailRenderer.IsVideo(asset.MediaType, asset.Extension)
                && (QuickTimeKeyFrames.AppliesTo(asset.Extension) || becameVideo) && TryReadMovie(path) is { } movie)
            {
                // One open: the first bytes (the folder walk types files by extension and opens none, T94), the header and
                // the key frames. An image saved as ".MOV" becomes a photo, read and written as one in this same pass.
                becamePhoto = movie.ImageBytes is not null && asset.MediaType == MediaType.Video && MediaContentSniffer.IsVideoExtension(asset.Extension);
                if (becamePhoto)
                {
                    asset = asset with { MediaType = MediaType.Photo };
                    sourceBytes = movie.ImageBytes;
                    result = fromBytes.ExtractFromBytes(asset, sourceBytes!);
                }
                else
                {
                    moov = movie.Moov;
                    sourceBytes = movie.KeyFrames?.Movie;
                    result = fromBytes.ExtractMovie(asset, moov);
                }
            }
            else
            {
                becamePhoto = asset.MediaType == MediaType.Video && IsImageNamedAsVideo(asset);
                if (becamePhoto)
                {
                    asset = asset with { MediaType = MediaType.Photo };
                }

                sourceBytes = ThumbnailRenderer.IsVideo(asset.MediaType, asset.Extension) ? null : TryReadWhole(asset);
                result = sourceBytes is not null && fromBytes is not null
                    ? fromBytes.ExtractFromBytes(asset, sourceBytes)
                    : await extractor.ExtractAsync(paths, asset, cancellationToken).ConfigureAwait(false);
            }

            if (thumbnailSink is not null && result.Success && !asset.IsDeleted && !becamePhoto && !becameVideo)
            {
                // The thumbnail is made from the same bytes (a movie's: its key frames), or queued when the thumbnails are
                // busy: the pass and the dates never wait for it. A file that became a photo gets its thumbnail queued with
                // the new type.
                await thumbnailSink(asset.Id, sourceBytes, cancellationToken).ConfigureAwait(false);
            }

            var evidence = path is null || becamePhoto || becameVideo || !result.Success ? null : ReadLivePhotoEvidence(asset, path, sourceBytes, moov);
            return (result.Success && result.Metadata is not null
                ? new MetadataBatchResult(job, result.Metadata, null, becamePhoto, BecameVideo: becameVideo)
                : new MetadataBatchResult(job, null, $"{result.ErrorCode ?? "MetadataExtractionFailed"}: {result.ErrorMessage ?? "Metadata extraction failed."}", becamePhoto, BecameVideo: becameVideo),
                evidence);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // One file's failure stays with that file (its job is marked failed with the reason) and the batch is
            // written: before T87 an exception here left the whole batch unwritten, so the same first job failed
            // again every 30 s and no photo of the library got its date. Catalog errors (reading the assets when the
            // plan is made) still end the batch, to be retried, so a busy catalog never marks a file as failed.
            return (new MetadataBatchResult(job, null, $"{ex.GetType().Name}: {ex.Message}"), null);
        }
    }

    /// <summary>
    /// The Apple Live Photo evidence of a photo (from its whole file) or a ".MOV" (from its header), stored with the
    /// details so the Live Photo pass finds it current and does not open the file again (T96). Null when this pass did
    /// not hold the bytes it needs; the Live Photo pass then reads the file itself, as before.
    /// </summary>
    private static LivePhotoEvidenceRow? ReadLivePhotoEvidence(Asset asset, string path, byte[]? sourceBytes, byte[]? moov)
    {
        var isMovie = ThumbnailRenderer.IsVideo(asset.MediaType, asset.Extension);
        if (isMovie ? moov is null : sourceBytes is null)
        {
            return null;
        }

        return Import.LivePhotoLinker.EvidenceFromImportPass(
            asset.Id,
            asset.Extension,
            ThumbnailCacheLayout.TryFingerprint(path),
            () => AppleLivePhotoMetadataReader.ReadStill(sourceBytes!, asset.Extension),
            () => AppleLivePhotoMetadataReader.ReadMotion(moov));
    }

    /// <summary>A movie read once (<see cref="SourceFileReader.ReadMovie"/>); null when it cannot be read (then by path).</summary>
    private static SourceFileReader.MovieRead? TryReadMovie(string path)
    {
        try
        {
            return SourceFileReader.ReadMovie(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>A file with a movie extension whose first bytes are an image's.</summary>
    private bool IsImageNamedAsVideo(Asset asset)
        => MediaContentSniffer.IsVideoExtension(asset.Extension)
            && TryResolve(asset) is { } path
            && MediaContentSniffer.IsImage(MediaContentSniffer.SniffFile(path));

    /// <summary>The whole still, or null when it is too large to hold or cannot be read (then it is read by path).</summary>
    private byte[]? TryReadWhole(Asset asset)
    {
        if (TryResolve(asset) is not { } path)
        {
            return null;
        }

        try
        {
            return SourceFileReader.ReadAll(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
