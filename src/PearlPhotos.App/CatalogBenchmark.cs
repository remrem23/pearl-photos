using System.Diagnostics;
using System.Globalization;
using System.Text;
using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.App;

/// <summary>
/// Measures the catalog queries behind the photo grid, the date timeline, the info panel and the viewer on an
/// existing library (read-only), and writes realistic synthetic fixtures for it. Numbers from synthetic catalogs are
/// regression signals, not a validation of a real library.
/// </summary>
internal static class CatalogBenchmark
{
    private const int PageSize = 200;
    private const int Repeats = 5;

    /// <summary>--benchmark-catalog &lt;library&gt; [--report &lt;file&gt;]</summary>
    public static async Task<int> RunAsync(string libraryPath, string[] flags)
    {
        var paths = LibraryPaths.FromRoot(libraryPath);
        if (!File.Exists(paths.DatabaseFile))
        {
            Console.Error.WriteLine($"No catalog at {paths.DatabaseFile}.");
            return 2;
        }

        var reportPath = ReadTextFlag(flags, "--report");
        var catalog = new LibraryCatalogService();
        var report = new StringBuilder();
        void Line(string text)
        {
            Console.WriteLine(text);
            report.AppendLine(text);
        }

        var summary = await catalog.GetSummaryAsync(paths).ConfigureAwait(false);
        var total = summary.TotalAssets;
        Line($"## Catalog benchmark: {total:N0} visible assets");
        Line(string.Empty);
        Line($"- Database: {new FileInfo(paths.DatabaseFile).Length / (1024.0 * 1024.0):0.0} MB; machine: {Environment.ProcessorCount} logical CPUs, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        Line($"- Median of {Repeats} runs after one warm-up run; page size {PageSize}.");
        Line(string.Empty);
        Line("| Operation | Median ms | Max ms | Rows | DB connections |");
        Line("|---|---|---|---|---|");

        async Task Measure(string name, Func<Task<int>> action)
        {
            await action().ConfigureAwait(false);
            var times = new List<double>();
            var rows = 0;
            var connectionsBefore = PerformanceCounters.DbConnectionsOpened;
            for (var run = 0; run < Repeats; run++)
            {
                var stopwatch = Stopwatch.StartNew();
                rows = await action().ConfigureAwait(false);
                times.Add(stopwatch.Elapsed.TotalMilliseconds);
            }

            var connections = (PerformanceCounters.DbConnectionsOpened - connectionsBefore) / (double)Repeats;
            times.Sort();
            Line($"| {name} | {times[times.Count / 2]:0.0} | {times[^1]:0.0} | {rows:N0} | {connections:0.#} |");
        }

        var baseQuery = new LibraryCatalogQuery(Limit: PageSize);
        await Measure("Summary counts (Home)", async () => (await catalog.GetSummaryAsync(paths).ConfigureAwait(false)).TotalAssets).ConfigureAwait(false);
        await Measure("Date timeline (year/month index)", async () => (await catalog.GetDateTimelineAsync(paths, baseQuery).ConfigureAwait(false)).Count).ConfigureAwait(false);
        await Measure("First page (All Photos)", async () => Count(await catalog.GetTimelineAsync(paths, baseQuery).ConfigureAwait(false))).ConfigureAwait(false);
        foreach (var fraction in new[] { 0.25, 0.5, 0.99 })
        {
            var offset = Math.Max(0, (int)(total * fraction) - PageSize);
            await Measure($"Page at {fraction:P0} (offset {offset:N0})", async () => Count(await catalog.GetTimelineAsync(paths, baseQuery with { Offset = offset }).ConfigureAwait(false))).ConfigureAwait(false);
        }

        var firstPage = await catalog.ListAssetsAsync(paths, baseQuery).ConfigureAwait(false);
        var sample = firstPage.Count > 10 ? firstPage[10].AssetId : firstPage.FirstOrDefault()?.AssetId;
        if (sample is not null)
        {
            await Measure("Asset details (info panel)", async () => await catalog.GetAssetDetailsAsync(paths, sample).ConfigureAwait(false) is null ? 0 : 1).ConfigureAwait(false);
            await Measure("Viewer asset", async () => await catalog.GetViewerAssetAsync(paths, sample).ConfigureAwait(false) is null ? 0 : 1).ConfigureAwait(false);
            await Measure("Viewer next/previous context", async () => (await catalog.GetNavigationContextAsync(paths, baseQuery, sample).ConfigureAwait(false)).TotalCount).ConfigureAwait(false);
        }

        await Measure("Search 'IMG_01'", async () => (await catalog.ListAssetsAsync(paths, baseQuery with { SearchText = "IMG_01" }).ConfigureAwait(false)).Count).ConfigureAwait(false);
        await Measure("Search 'дача' (index)", async () => (await catalog.ListAssetsAsync(paths, baseQuery with { SearchText = "дача" }).ConfigureAwait(false)).Count).ConfigureAwait(false);
        await Measure("Search 'да' (2 letters, no index)", async () => (await catalog.ListAssetsAsync(paths, baseQuery with { SearchText = "да" }).ConfigureAwait(false)).Count).ConfigureAwait(false);
        await Measure("Search 'дача' date timeline", async () => (await catalog.GetDateTimelineAsync(paths, baseQuery with { SearchText = "дача" }).ConfigureAwait(false)).Count).ConfigureAwait(false);
        await Measure("Favorites page", async () => (await catalog.ListAssetsAsync(paths, baseQuery with { IsFavorite = true }).ConfigureAwait(false)).Count).ConfigureAwait(false);
        var albums = await new AlbumRepository(paths).ListAsync().ConfigureAwait(false);
        if (albums.Count > 0)
        {
            // The largest album, read like the grid reads it: the album's date timeline, then pages deep into it.
            var album = albums.MaxBy(candidate => candidate.AssetCount)!;
            var albumQuery = baseQuery with { AlbumId = album.AlbumId };
            await Measure($"Album date timeline ({album.AssetCount:N0} items)", async () => (await catalog.GetDateTimelineAsync(paths, albumQuery).ConfigureAwait(false)).Count).ConfigureAwait(false);
            await Measure("Album page", async () => (await catalog.ListAssetsAsync(paths, albumQuery).ConfigureAwait(false)).Count).ConfigureAwait(false);
            foreach (var fraction in new[] { 0.5, 0.99 })
            {
                var offset = Math.Max(0, (int)(album.AssetCount * fraction) - PageSize);
                if (offset > 0)
                {
                    await Measure($"Album page at {fraction:P0} (offset {offset:N0})", async () => Count(await catalog.GetTimelineAsync(paths, albumQuery with { Offset = offset }).ConfigureAwait(false))).ConfigureAwait(false);
                }
            }
        }

        await Measure("Trash page", async () => (await new TrashService().ListTrashAsync(paths, PageSize).ConfigureAwait(false)).Count).ConfigureAwait(false);
        await Measure("Library summary + recent imports", async () => (await catalog.ListRecentImportsAsync(paths, 10).ConfigureAwait(false)).Count).ConfigureAwait(false);

        foreach (var extra in ExtraMeasurements)
        {
            await Measure(extra.Name, () => extra.Run(paths)).ConfigureAwait(false);
        }

        Line(string.Empty);
        Line($"- Process memory after the run: {Environment.WorkingSet / (1024.0 * 1024.0):0} MB working set; GC heap {GC.GetTotalMemory(false) / (1024.0 * 1024.0):0} MB.");
        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            await File.WriteAllTextAsync(reportPath, report.ToString()).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Additional operations registered by newer code paths, measured with the same method.</summary>
    internal static List<(string Name, Func<LibraryPaths, Task<int>> Run)> ExtraMeasurements { get; } = [];

    /// <summary>Writes a small real JPEG for every synthetic thumbnail row (a few distinct images, copied).</summary>
    public static int WriteSyntheticThumbnails(LibraryPaths paths)
    {
        var templates = new List<byte[]>();
        for (var index = 0; index < 24; index++)
        {
            using var image = new MagickImage(MagickColor.FromRgb((byte)(40 + index * 8), (byte)(90 + index * 5 % 120), (byte)(200 - index * 6)), 256, 192);
            image.Format = MagickFormat.Jpeg;
            image.Quality = 80;
            templates.Add(image.ToByteArray());
        }

        var written = 0;
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT small_path FROM thumbnail_status WHERE small_status = 'Completed' AND small_path IS NOT NULL;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var full = Path.Combine(paths.Root, reader.GetString(0).Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, templates[written % templates.Count]);
            written++;
        }

        return written;
    }

    private static int Count(IReadOnlyList<LibraryTimelineGroup> groups) => groups.Sum(group => group.Items.Count);

    private static string? ReadTextFlag(string[] flags, string name)
    {
        var index = Array.IndexOf(flags, name);
        return index >= 0 && index + 1 < flags.Length ? flags[index + 1] : null;
    }
}
