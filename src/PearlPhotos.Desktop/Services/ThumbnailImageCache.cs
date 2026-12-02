using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>Something that shows a cached thumbnail and wants to know when it is ready (a grid tile).</summary>
public interface IThumbnailImageConsumer
{
    void OnThumbnailImageReady();

    void OnThumbnailImageFailed();
}

/// <summary>
/// Bounded in-memory cache of decoded grid thumbnails with a size budget and LRU eviction. Decoding happens on
/// background threads, newest request first (while scrolling fast, tiles that flew past are dropped instead of
/// decoded), and ready tiles are told in one batch per dispatcher pass instead of one callback each. The UI thread
/// never reads a file. Memory depends on the budget, not on the library size.
/// <para>
/// T98: a thumbnail is kept as pixels in a buffer the cache reuses, not as a WPF bitmap. Every WPF bitmap tells the
/// runtime about its native memory (GC.AddMemoryPressure), and the runtime answers with a full collection about every
/// 4 MB of new bitmaps: scrolling the grid ran 40 to 60 of them in 10 s. A grid tile copies the pixels into a bitmap of
/// its own that it keeps while it is recycled (<see cref="ThumbnailBrush"/>), so scrolling makes no new bitmaps at all.
/// Other screens still get a frozen bitmap, made from the pixels when they ask (<see cref="Get"/>).
/// </para>
/// </summary>
public sealed class ThumbnailImageCache
{
    public const long DefaultBudgetBytes = 160L * 1024 * 1024;
    private const int MaxPendingRequests = 400;
    private const int DecodeWorkers = 2;

    private readonly object gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> lru = new();
    private readonly LinkedList<string> pendingOrder = new();
    private readonly Dictionary<string, (LinkedListNode<string> Node, List<WeakReference<IThumbnailImageConsumer>> Consumers)> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> decoding = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> failed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(List<WeakReference<IThumbnailImageConsumer>> Consumers, bool Success)> completed = [];
    private readonly SemaphoreSlim work = new(0);
    private readonly Func<string, ThumbnailPixels?> decode;
    private readonly Stack<byte[]> freeBuffers = new();
    private Dispatcher? dispatcher;
    private bool flushScheduled;
    private long bytes;

    public ThumbnailImageCache(long budgetBytes = DefaultBudgetBytes)
        : this(budgetBytes, decodePixels: null)
    {
    }

    /// <param name="decode">Reads one cached thumbnail; tests pass one that fails in ways a real file can.</param>
    internal ThumbnailImageCache(long budgetBytes, Func<string, BitmapSource?> decode)
        : this(budgetBytes, decodePixels: path => decode(path) is { } image ? ThumbnailPixels.Copy(image, null) : null)
    {
    }

    private ThumbnailImageCache(long budgetBytes, Func<string, ThumbnailPixels?>? decodePixels)
    {
        BudgetBytes = budgetBytes;
        decode = decodePixels ?? DecodePixels;
        for (var index = 0; index < DecodeWorkers; index++)
        {
            new Thread(DecodeLoop) { IsBackground = true, Name = $"Pearl thumbnail decode {index}", Priority = ThreadPriority.BelowNormal }.Start();
        }
    }

    public static ThumbnailImageCache Shared { get; } = new();

    /// <summary>Performance run: thumbnails dropped because their file was written again, and to stay in the budget.</summary>
    internal static int Invalidations, Evictions;

    public long BudgetBytes { get; }

    public long SizeBytes => Interlocked.Read(ref bytes);

    public int Count
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    public int PendingCount
    {
        get
        {
            lock (gate)
            {
                return pending.Count;
            }
        }
    }

    /// <summary>
    /// The decoded thumbnail when it is in memory; otherwise null, and <paramref name="consumer"/> is told when it is
    /// ready (or failed). Called on the UI thread from the tile's binding; never blocks.
    /// </summary>
    public BitmapSource? Get(string path, IThumbnailImageConsumer consumer)
    {
        var pixels = GetPixels(path, consumer);
        return pixels is null ? null : ToBitmap(pixels);
    }

    /// <summary>
    /// As <see cref="Get"/>, the pixels only: what a grid tile copies into its own bitmap (<see cref="ThumbnailBrush"/>).
    /// </summary>
    public ThumbnailPixels? GetPixels(string path, IThumbnailImageConsumer consumer)
    {
        dispatcher ??= Dispatcher.CurrentDispatcher;
        lock (gate)
        {
            if (entries.TryGetValue(path, out var node))
            {
                lru.Remove(node);
                lru.AddFirst(node);
                PerformanceCounters.ThumbnailMemoryHit();
                FrameProfiler.ImagesAssigned++;
                return node.Value.Pixels;
            }

            PerformanceCounters.ThumbnailMemoryMiss();
            if (failed.Contains(path))
            {
                // Another tile asked first and was told; this one must hear it too (it marks its thumbnail missing and
                // asks for a new one), or it would wait for a picture that never comes.
                completed.Add(([new WeakReference<IThumbnailImageConsumer>(consumer)], false));
                ScheduleFlush();
                return null;
            }

            if (pending.TryGetValue(path, out var waiting))
            {
                // Asked again (scrolled back): move to the front of the queue.
                pendingOrder.Remove(waiting.Node);
                pendingOrder.AddFirst(waiting.Node);
                if (!waiting.Consumers.Any(reference => reference.TryGetTarget(out var target) && ReferenceEquals(target, consumer)))
                {
                    waiting.Consumers.Add(new WeakReference<IThumbnailImageConsumer>(consumer));
                }

                return null;
            }

            if (decoding.Contains(path))
            {
                pending[path] = (pendingOrder.AddFirst(path), [new WeakReference<IThumbnailImageConsumer>(consumer)]);
                return null;
            }

            pending[path] = (pendingOrder.AddFirst(path), [new WeakReference<IThumbnailImageConsumer>(consumer)]);
            while (pendingOrder.Count > MaxPendingRequests)
            {
                // The oldest requests belong to tiles that scrolled away long ago.
                var stale = pendingOrder.Last!;
                pendingOrder.RemoveLast();
                pending.Remove(stale.Value);
            }
        }

        work.Release();
        return null;
    }

    /// <summary>The decoded thumbnail when it is in memory, without asking for it or changing its place in the cache.</summary>
    public BitmapSource? Peek(string path)
        => PeekPixels(path) is { } pixels ? ToBitmap(pixels) : null;

    /// <summary>As <see cref="Peek"/>, the pixels only.</summary>
    public ThumbnailPixels? PeekPixels(string path)
    {
        lock (gate)
        {
            return entries.TryGetValue(path, out var node) ? node.Value.Pixels : null;
        }
    }

    /// <summary>
    /// A frozen bitmap of these pixels, made once (for the screens that show a cached thumbnail as a bitmap); null when
    /// the pixels already left the cache and no bitmap was made before.
    /// </summary>
    public BitmapSource? ToBitmap(ThumbnailPixels pixels)
    {
        lock (gate)
        {
            if (pixels.Bitmap is null && !pixels.IsReleased)
            {
                var bitmap = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, pixels.Buffer, pixels.Stride);
                bitmap.Freeze();
                pixels.Bitmap = bitmap;
            }

            return pixels.Bitmap;
        }
    }

    /// <summary>
    /// Copies the pixels into <paramref name="target"/> (at its top left; it must be at least as large). False when the
    /// pixels already left the cache (their buffer holds another picture now): nothing is copied.
    /// </summary>
    public bool TryCopy(ThumbnailPixels pixels, WriteableBitmap target)
    {
        lock (gate)
        {
            if (pixels.IsReleased)
            {
                return false;
            }

            var (width, height, stride) = (pixels.PixelWidth, pixels.PixelHeight, pixels.Stride);
            target.WritePixels(new Int32Rect(0, 0, width, height), pixels.Buffer, stride, 0);
            // One more column and row repeat the edge: the brush shows only the picture's part of the bitmap, and
            // smoothing at its edge must not reach into what an earlier picture left there.
            if (width < target.PixelWidth)
            {
                target.WritePixels(new Int32Rect(width, 0, 1, height), pixels.Buffer, stride, (width - 1) * 4);
            }

            if (height < target.PixelHeight)
            {
                target.WritePixels(new Int32Rect(0, height, width, 1), pixels.Buffer, stride, (height - 1) * stride);
            }

            return true;
        }
    }

    /// <summary>Forgets a thumbnail whose file was replaced (regenerated at the same path).</summary>
    public void Invalidate(string path)
    {
        lock (gate)
        {
            failed.Remove(path);
            if (entries.Remove(path, out var node))
            {
                Invalidations++;
                lru.Remove(node);
                Interlocked.Add(ref bytes, -node.Value.Bytes);
                Release(node.Value.Pixels);
            }
        }
    }

    /// <summary>Under the lock: the pixels left the cache; their buffer is used again for the next picture.</summary>
    private void Release(ThumbnailPixels pixels)
    {
        pixels.IsReleased = true;
        if (pixels.Buffer.Length == ThumbnailPixels.PooledBufferBytes && freeBuffers.Count < MaxFreeBuffers)
        {
            freeBuffers.Push(pixels.Buffer);
        }
    }

    /// <summary>A buffer for one decoded thumbnail: a free one when there is one (no new memory while scrolling).</summary>
    private byte[] RentBuffer(int bytesNeeded)
    {
        if (bytesNeeded > ThumbnailPixels.PooledBufferBytes)
        {
            return new byte[bytesNeeded];
        }

        lock (gate)
        {
            if (freeBuffers.TryPop(out var buffer))
            {
                return buffer;
            }
        }

        return new byte[ThumbnailPixels.PooledBufferBytes];
    }

    private void ReturnBuffer(byte[] buffer)
    {
        lock (gate)
        {
            if (buffer.Length == ThumbnailPixels.PooledBufferBytes && freeBuffers.Count < MaxFreeBuffers)
            {
                freeBuffers.Push(buffer);
            }
        }
    }

    private void DecodeLoop()
    {
        while (true)
        {
            work.Wait();
            string? path;
            List<WeakReference<IThumbnailImageConsumer>>? consumers;
            lock (gate)
            {
                path = pendingOrder.First?.Value;
                if (path is null)
                {
                    continue;
                }

                pendingOrder.RemoveFirst();
                consumers = pending[path].Consumers;
                pending.Remove(path);
                if (!consumers.Any(reference => reference.TryGetTarget(out _)))
                {
                    continue;
                }

                decoding.Add(path);
            }

            ThumbnailPixels? image;
            try
            {
                image = decode(path);
            }
            catch (Exception)
            {
                // T85 (Interface, 13): whatever one cached file does (out of memory, a damaged file, an overflow), that
                // tile shows its placeholder and asks again; an exception here used to end this thread and, with it, Pearl.
                image = null;
            }

            lock (gate)
            {
                decoding.Remove(path);
                if (image is null)
                {
                    failed.Add(path);
                }
                else if (!entries.ContainsKey(path))
                {
                    image.Owner = this;
                    var entry = new Entry(path, image, (long)image.PixelWidth * image.PixelHeight * 4);
                    entries[path] = lru.AddFirst(entry);
                    Interlocked.Add(ref bytes, entry.Bytes);
                    while (Interlocked.Read(ref bytes) > BudgetBytes && lru.Last is { } oldest && lru.Count > 1)
                    {
                        lru.RemoveLast();
                        Evictions++;
                        entries.Remove(oldest.Value.Path);
                        Interlocked.Add(ref bytes, -oldest.Value.Bytes);
                        Release(oldest.Value.Pixels);
                    }
                }
                else
                {
                    // Decoded twice (asked again while decoding): the copy in the cache stays.
                    Release(image);
                    image = entries[path].Value.Pixels;
                }

                // A request that arrived while this path was decoding is satisfied by the same result.
                if (pending.Remove(path, out var late))
                {
                    pendingOrder.Remove(late.Node);
                    consumers.AddRange(late.Consumers);
                }

                completed.Add((consumers, image is not null));
                ScheduleFlush();
            }
        }
    }

    /// <summary>Under the lock: makes sure one flush is queued on the UI thread.</summary>
    private void ScheduleFlush()
    {
        if (!flushScheduled && dispatcher is not null)
        {
            flushScheduled = true;
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Flush));
        }
    }

    /// <summary>Runs on the UI thread: tells every waiting tile at once.</summary>
    private void Flush()
    {
        var profiled = FrameProfiler.Now;
        List<(List<WeakReference<IThumbnailImageConsumer>> Consumers, bool Success)> ready;
        lock (gate)
        {
            ready = [.. completed];
            completed.Clear();
            flushScheduled = false;
        }

        var notified = 0;
        foreach (var (consumers, success) in ready)
        {
            foreach (var reference in consumers)
            {
                if (!reference.TryGetTarget(out var consumer))
                {
                    continue;
                }

                notified++;
                if (success)
                {
                    consumer.OnThumbnailImageReady();
                }
                else
                {
                    consumer.OnThumbnailImageFailed();
                }
            }
        }

        PerformanceCounters.UiBatch(notified);
        if (profiled != 0)
        {
            FrameProfiler.AddThumbnailFlush(profiled, notified);
        }
    }

    /// <summary>
    /// Reads a cached thumbnail into a reused buffer. The decoder keeps no picture of its own (no cache option), so no
    /// WPF bitmap is made and no memory pressure is added (T98).
    /// </summary>
    private ThumbnailPixels? DecodePixels(string path)
    {
        byte[]? buffer = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 16384, FileOptions.SequentialScan);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            BitmapSource source = frame.Format == PixelFormats.Pbgra32 ? frame : new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            var (width, height) = (source.PixelWidth, source.PixelHeight);
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            buffer = RentBuffer(checked(width * height * 4));
            source.CopyPixels(buffer, width * 4, 0);
            PerformanceCounters.ThumbnailDecoded();
            var pixels = new ThumbnailPixels(buffer, width, height);
            buffer = null;
            return pixels;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or FileFormatException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
        finally
        {
            if (buffer is not null)
            {
                ReturnBuffer(buffer);
            }
        }
    }

    /// <summary>Free buffers kept for the next pictures (more come back as the cache trims itself to its budget).</summary>
    private const int MaxFreeBuffers = 64;

    private sealed record Entry(string Path, ThumbnailPixels Pixels, long Bytes);
}

/// <summary>
/// A decoded thumbnail: premultiplied BGRA pixels, top row first, in a buffer the cache owns and reuses once the
/// thumbnail leaves it (T98). Read only through the cache (<see cref="ThumbnailImageCache.TryCopy"/>,
/// <see cref="ThumbnailImageCache.ToBitmap"/>), which knows whether the buffer still holds this picture.
/// </summary>
public sealed class ThumbnailPixels
{
    /// <summary>A buffer of a 256 × 256 picture: every small thumbnail fits (their longer side is at most 256).</summary>
    internal const int PooledBufferBytes = 256 * 256 * 4;

    internal ThumbnailPixels(byte[] buffer, int pixelWidth, int pixelHeight)
    {
        Buffer = buffer;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
    }

    public int PixelWidth { get; }

    public int PixelHeight { get; }

    internal int Stride => PixelWidth * 4;

    internal byte[] Buffer { get; }

    /// <summary>The cache that holds the pixels (their buffer is read under its lock).</summary>
    internal ThumbnailImageCache? Owner { get; set; }

    /// <summary>Set under the cache's lock when the thumbnail left the cache: the buffer may hold another picture.</summary>
    internal bool IsReleased { get; set; }

    /// <summary>The frozen bitmap made for screens that want one (<see cref="ThumbnailImageCache.ToBitmap"/>).</summary>
    internal BitmapSource? Bitmap { get; set; }

    /// <summary>Tests: the pixels of a bitmap, in a buffer of their own.</summary>
    internal static ThumbnailPixels Copy(BitmapSource image, byte[]? buffer)
    {
        BitmapSource source = image.Format == PixelFormats.Pbgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
        buffer ??= new byte[source.PixelWidth * source.PixelHeight * 4];
        source.CopyPixels(buffer, source.PixelWidth * 4, 0);
        return new ThumbnailPixels(buffer, source.PixelWidth, source.PixelHeight);
    }
}
