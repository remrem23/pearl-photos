using System.Diagnostics;
using System.Globalization;
using System.Text;
using ImageMagick;
using ImageMagick.Drawing;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.App;

/// <summary>
/// Measures the real indexing and thumbnail pipeline on real JPEG files written to a scratch folder:
/// index-in-place time, time to the first visible thumbnails, cold and warm throughput, memory and queue size.
/// Only touches the benchmark's own work directory.
/// </summary>
internal static class ThumbnailBenchmark
{
    private const int ScreenTiles = 40;

    public static async Task<int> RunAsync(string workDirectory, string countText, string[] flags)
    {
        if (!int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 1 || count > 100_000)
        {
            Console.Error.WriteLine("Count must be between 1 and 100000.");
            return 2;
        }

        var width = ReadFlag(flags, "--width", 1600);
        var height = ReadFlag(flags, "--height", 1200);
        var maxColdSeconds = ReadFlag(flags, "--max-cold-seconds", 600);
        var reportPath = ReadTextFlag(flags, "--report");

        var root = Path.GetFullPath(workDirectory);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
        {
            Console.Error.WriteLine("Benchmark work directory must be empty or not exist.");
            return 2;
        }

        var source = Path.Combine(root, "source");
        var libraryRoot = Path.Combine(root, "library");
        var report = new StringBuilder();
        void Line(string text)
        {
            Console.WriteLine(text);
            report.AppendLine(text);
        }

        Line($"## Thumbnail benchmark: {count:N0} files, {width}x{height} JPEG");
        Line(string.Empty);
        Line($"- Machine: {Environment.MachineName}, {Environment.ProcessorCount} logical CPUs, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        Line($"- Thumbnail workers: {new ThumbnailServiceOptions().WorkerCount}; video frame decoder (Media Foundation): {(new ThumbnailRenderer().CanRenderVideo ? "available" : "not available")}");

        var stopwatch = Stopwatch.StartNew();
        WriteSourceFiles(source, count, width, height);
        Line($"- Source files written: {stopwatch.Elapsed.TotalSeconds:0.0} s ({DirectorySize(source) / (1024.0 * 1024.0):0} MB)");

        var paths = await new LibraryLayoutService().CreateLayoutAsync(libraryRoot).ConfigureAwait(false);
        await new LibraryManifestService().CreateManifestAsync(paths).ConfigureAwait(false);
        await new LibraryDatabaseService().InitializeAsync(paths).ConfigureAwait(false);

        stopwatch.Restart();
        var folder = await new LibraryFolderService().AddOrReactivateAsync(paths, source).ConfigureAwait(false);
        var index = await new LibraryRootReconciler().ReconcileAsync(paths, folder.Id).ConfigureAwait(false);
        var indexSeconds = stopwatch.Elapsed.TotalSeconds;
        Line($"- Index in place: {index.Added:N0} assets in {indexSeconds:0.00} s ({index.Added / Math.Max(indexSeconds, 0.001):N0} files/s), copies made: 0");

        stopwatch.Restart();
        var repeat = await new LibraryRootReconciler().ReconcileAsync(paths, folder.Id).ConfigureAwait(false);
        Line($"- Repeat reconciliation (no changes): {stopwatch.Elapsed.TotalSeconds:0.00} s, added {repeat.Added}, changed {repeat.Changed}");

        var ordered = await LoadCatalogOrderAsync(paths).ConfigureAwait(false);
        Line(string.Empty);
        Line("### Decoder comparison (single thread, small thumbnail, 40 files x 3 rounds)");
        CompareDecoders(source, paths, Line);
        Line(string.Empty);
        Line("### Cold cache");
        await RunColdAsync(paths, ordered, maxColdSeconds, Line).ConfigureAwait(false);

        Line(string.Empty);
        Line("### Warm cache (after restart)");
        await RunWarmAsync(paths, ordered, Line).ConfigureAwait(false);

        var counts = await new ThumbnailStateStore(paths).CountSmallAsync().ConfigureAwait(false);
        Line(string.Empty);
        Line($"- Final small thumbnail states: ready {counts.Ready:N0}, pending {counts.Pending:N0}, processing {counts.Processing:N0}, failed {counts.Failed:N0}, unsupported {counts.Unsupported:N0}");
        Line($"- Thumbnail cache: {DirectorySize(Path.Combine(paths.Root, "Cache")) / (1024.0 * 1024.0):0.0} MB under {Path.Combine(paths.Root, "Cache", "Thumbnails")}");

        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            await File.WriteAllTextAsync(reportPath, report.ToString()).ConfigureAwait(false);
        }

        return counts.Processing == 0 ? 0 : 1;
    }

    private static async Task RunColdAsync(LibraryPaths paths, IReadOnlyList<string> ordered, int maxColdSeconds, Action<string> line)
    {
        var sampler = new ResourceSampler();
        await using var service = new ThumbnailService(paths);
        var firstReady = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = Stopwatch.StartNew();
        service.ThumbnailUpdated += (_, update) =>
        {
            if (update.Status == ThumbnailStatus.Completed)
            {
                firstReady.TrySetResult(clock.Elapsed);
            }
        };

        using var sampling = new CancellationTokenSource();
        var samplerTask = sampler.RunAsync(service, sampling.Token);

        // First screen, exactly as the grid reports it: visible tiles plus one screen of look-ahead.
        var visible = ordered.Take(ScreenTiles).ToList();
        var nearby = ordered.Skip(ScreenTiles).Take(ScreenTiles).ToList();
        service.Prioritize(visible, nearby);
        await service.StartAsync().ConfigureAwait(false);
        await Task.WhenAll(visible.Select(id => service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible))).ConfigureAwait(false);
        var firstScreen = clock.Elapsed;
        line($"- Time to first thumbnail: {(await firstReady.Task.ConfigureAwait(false)).TotalMilliseconds:N0} ms");
        line($"- Time to first screen ({visible.Count} visible tiles): {firstScreen.TotalMilliseconds:N0} ms");

        // Scroll jumps while the backlog is running: visible tiles must not wait for the backlog.
        var random = new Random(7);
        var jumpLatencies = new List<double>();
        for (var jump = 0; jump < 5 && ordered.Count > ScreenTiles * 4; jump++)
        {
            var start = random.Next(ScreenTiles * 2, ordered.Count - ScreenTiles);
            var window = ordered.Skip(start).Take(ScreenTiles).ToList();
            var jumpClock = Stopwatch.StartNew();
            service.Prioritize(window, ordered.Skip(start + ScreenTiles).Take(ScreenTiles).ToList());
            await Task.WhenAll(window.Select(id => service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible))).ConfigureAwait(false);
            jumpLatencies.Add(jumpClock.Elapsed.TotalMilliseconds);
        }

        if (jumpLatencies.Count > 0)
        {
            line($"- Scroll jump to an unseen region, {ScreenTiles} tiles ready: median {Median(jumpLatencies):N0} ms, max {jumpLatencies.Max():N0} ms (backlog running)");
        }

        var store = new ThumbnailStateStore(paths);
        var deadline = TimeSpan.FromSeconds(maxColdSeconds);
        while (clock.Elapsed < deadline)
        {
            var counts = await store.CountSmallAsync().ConfigureAwait(false);
            if (counts.Pending + counts.Processing == 0)
            {
                break;
            }

            await Task.Delay(250).ConfigureAwait(false);
        }

        var elapsed = clock.Elapsed.TotalSeconds;
        var stats = service.GetStats();
        sampling.Cancel();
        await samplerTask.ConfigureAwait(false);
        var complete = stats.Generated + stats.Failed + stats.Unsupported >= ordered.Count;
        line($"- Generated {stats.Generated:N0} thumbnails in {elapsed:0.0} s: {stats.Generated / Math.Max(elapsed, 0.001):N1} thumbs/s{(complete ? string.Empty : $" (stopped after {maxColdSeconds} s)")}");
        line($"- Failed {stats.Failed}, unsupported {stats.Unsupported}, retried later {stats.Requeued}");
        line($"- Peak in-memory queue: {sampler.PeakQueued:N0} entries (library has {ordered.Count:N0} assets)");
        line($"- Peak working set: {sampler.PeakWorkingSetMb:N0} MB, peak managed heap: {sampler.PeakManagedMb:N0} MB");
    }

    private static async Task RunWarmAsync(LibraryPaths paths, IReadOnlyList<string> ordered, Action<string> line)
    {
        await using var service = new ThumbnailService(paths, options: new ThumbnailServiceOptions { EnableBacklog = false });
        await service.StartAsync().ConfigureAwait(false);
        var clock = Stopwatch.StartNew();
        await Task.WhenAll(ordered.Take(ScreenTiles).Select(id => service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible))).ConfigureAwait(false);
        line($"- Time to first screen: {clock.Elapsed.TotalMilliseconds:N0} ms");

        // Only thumbnails that exist in the cache: a cold phase stopped by its time limit leaves the rest pending,
        // and generating them here would not be a warm-cache measurement.
        var cached = await LoadReadyIdsAsync(paths).ConfigureAwait(false);
        var warmSet = ordered.Where(cached.Contains).ToList();
        clock.Restart();
        foreach (var batch in warmSet.Chunk(500))
        {
            await Task.WhenAll(batch.Select(id => service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Page))).ConfigureAwait(false);
        }

        var stats = service.GetStats();
        var elapsed = clock.Elapsed.TotalSeconds;
        line($"- Resolved {warmSet.Count:N0} cached thumbnails in {elapsed:0.00} s: {warmSet.Count / Math.Max(elapsed, 0.001):N0} thumbs/s; regenerated {stats.Generated}, cache hits {stats.CacheHits:N0}");
    }

    /// <summary>
    /// Old pipeline (full-resolution decode + Resize, as ThumbnailGenerator v1 did) against the new renderer.
    /// Files are read once first (disk cache, antivirus), then both paths run alternately on the same files and
    /// the median is reported, which keeps a noisy shared machine from favouring either side.
    /// </summary>
    private static void CompareDecoders(string source, LibraryPaths paths, Action<string> line)
    {
        var files = Directory.EnumerateFiles(source, "*.jpg", SearchOption.AllDirectories).Take(40).ToList();
        var scratch = Path.Combine(paths.Root, "Temp", "decoder-comparison");
        Directory.CreateDirectory(scratch);
        var maxDimension = ThumbnailDimensions.GetMaxDimension(ThumbnailSize.Small);
        var renderer = new ThumbnailRenderer();
        foreach (var file in files)
        {
            _ = File.ReadAllBytes(file);
        }

        var legacyTimes = new List<double>();
        var currentTimes = new List<double>();
        for (var round = 0; round < 3; round++)
        {
            foreach (var file in files)
            {
                var legacy = Stopwatch.StartNew();
                using (var image = new MagickImage(file))
                {
                    image.AutoOrient();
                    image.Resize(new MagickGeometry((uint)maxDimension, (uint)maxDimension));
                    image.Format = MagickFormat.Jpeg;
                    image.Quality = 85;
                    image.Write(Path.Combine(scratch, "legacy.jpg"));
                }

                legacyTimes.Add(legacy.Elapsed.TotalMilliseconds);
                var current = Stopwatch.StartNew();
                renderer.Render(new ThumbnailRenderRequest(file, MediaType.Photo, ".jpg", ThumbnailSize.Small, Path.Combine(scratch, "new.jpg")));
                currentTimes.Add(current.Elapsed.TotalMilliseconds);
            }
        }

        Directory.Delete(scratch, recursive: true);
        var legacyMedian = Median(legacyTimes);
        var currentMedian = Median(currentTimes);
        line($"- Old decode (full resolution + Resize): median {legacyMedian:N1} ms/file");
        line($"- New decode (JPEG shrink-on-load + Thumbnail): median {currentMedian:N1} ms/file ({legacyMedian / Math.Max(currentMedian, 0.001):0.0}x) over {legacyTimes.Count} alternating runs");
        line("- The old pipeline also decoded every photo a second time for the medium size; the new one decodes the medium size only when it is shown.");
    }

    private static async Task<HashSet<string>> LoadReadyIdsAsync(LibraryPaths paths)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT asset_id FROM thumbnail_status WHERE small_status = 'Completed';";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static async Task<IReadOnlyList<string>> LoadCatalogOrderAsync(LibraryPaths paths)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM assets WHERE is_deleted = 0 ORDER BY imported_at_utc DESC, id DESC;";
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static void WriteSourceFiles(string source, int count, int width, int height)
    {
        // A handful of distinct camera-like JPEGs, copied under unique names in nested folders.
        var templates = new List<byte[]>();
        for (var index = 0; index < 12; index++)
        {
            using var image = new MagickImage($"gradient:{Color(index)}-{Color(index + 5)}", (uint)width, (uint)height);
            var drawables = new Drawables().FillColor(new MagickColor(Color(index + 3))).Ellipse(width / 2.0, height / 2.0, width / 4.0, height / 3.0, 0, 360);
            drawables.Draw(image);
            image.AddNoise(NoiseType.Gaussian, 0.4);
            image.Format = MagickFormat.Jpeg;
            image.Quality = 88;
            templates.Add(image.ToByteArray());
        }

        for (var index = 0; index < count; index++)
        {
            var directory = Path.Combine(source, $"{2000 + index / 5000}", $"batch-{index / 250:D4}");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, $"IMG_{index:D6}.jpg"), templates[index % templates.Count]);
        }
    }

    private static string Color(int index)
        => (index % 8) switch
        {
            0 => "#2d5b8a",
            1 => "#d98c3f",
            2 => "#3f8f6b",
            3 => "#b8475a",
            4 => "#e8d8b0",
            5 => "#1f2a36",
            6 => "#7a6bb8",
            _ => "#c9e0f0"
        };

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(value => value).ToList();
        return sorted[sorted.Count / 2];
    }

    private static long DirectorySize(string path)
        => Directory.Exists(path)
            ? new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length)
            : 0;

    private static int ReadFlag(string[] flags, string name, int fallback)
    {
        var index = Array.IndexOf(flags, name);
        return index >= 0 && index + 1 < flags.Length && int.TryParse(flags[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    private static string? ReadTextFlag(string[] flags, string name)
    {
        var index = Array.IndexOf(flags, name);
        return index >= 0 && index + 1 < flags.Length ? flags[index + 1] : null;
    }

    private sealed class ResourceSampler
    {
        public int PeakQueued { get; private set; }

        public double PeakWorkingSetMb { get; private set; }

        public double PeakManagedMb { get; private set; }

        public async Task RunAsync(ThumbnailService service, CancellationToken cancellationToken)
        {
            using var process = Process.GetCurrentProcess();
            while (!cancellationToken.IsCancellationRequested)
            {
                process.Refresh();
                PeakQueued = Math.Max(PeakQueued, service.GetStats().Queued);
                PeakWorkingSetMb = Math.Max(PeakWorkingSetMb, process.WorkingSet64 / (1024.0 * 1024.0));
                PeakManagedMb = Math.Max(PeakManagedMb, GC.GetTotalMemory(false) / (1024.0 * 1024.0));
                try
                {
                    await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
