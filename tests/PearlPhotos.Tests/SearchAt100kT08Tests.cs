using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T08 at the owner's scale (≈98k files): a synthetic catalog of 100,000 items written straight into the database (no
/// files, no import), with names, cameras and lenses as a real library has them; then what the window runs for a search
/// (its first page of 200 and the date timeline) for "дача", "IMG_", "a", the camera filter "iPhone" and a search that
/// finds nothing. One warm-up, then 5 timed runs each (median). Measured on the dev PC (docs/SEARCH.md): the first page
/// answers in under 100 ms for every search; a search that finds few (a word, nothing) in under 100 ms with its timeline;
/// one that finds nearly everything ("IMG_", one letter) costs its timeline over ~100k items (~220-260 ms since T159,
/// was ~350-450; All photos without a search ~125-150 ms). The limits below guard against going back, with room for a busy machine (Slow: run in
/// the full check). With PEARL_SEARCH_REPORT=&lt;folder&gt; the table is written there.
/// </summary>
[Trait("Category", "Slow")]
[Trait("Category", "Timing")]
public sealed class SearchAt100kT08Tests
{
    private const int Items = 100_000;
    /// <summary>The first page of 200, any search (measured ≤ 71 ms).</summary>
    private const double PageLimitMs = 200;

    /// <summary>Page and timeline of a search that finds few (measured ≤ 88 ms).</summary>
    private const double NarrowLimitMs = 250;

    /// <summary>Page and timeline of a search that finds nearly everything (measured ≤ 450 ms; the camera 263 ms, was 844).</summary>
    private const double BroadLimitMs = 1_200;

    [Fact]
    public async Task Searches_at_100k_stay_within_their_measured_times()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var build = Stopwatch.StartNew();
            await new SyntheticLibraryBuilder().CreateAsync(root, Items, options: new SyntheticLibraryOptions(LivePhotoEvery: 40));
            var paths = LibraryPaths.FromRoot(root);
            await DressAsync(paths);
            var indexed = await CatalogSearch.CatchUpAsync(paths);
            build.Stop();

            var catalog = new LibraryCatalogService();
            var cases = new (string Name, LibraryCatalogQuery Query)[]
            {
                ("(no search: All photos)", new LibraryCatalogQuery()),
                ("\"дача\"", new LibraryCatalogQuery(SearchText: "дача")),
                ("\"IMG_\"", new LibraryCatalogQuery(SearchText: "IMG_")),
                ("\"a\" (1 letter)", new LibraryCatalogQuery(SearchText: "a")),
                ("camera \"iPhone\"", new LibraryCatalogQuery(CameraMake: "iPhone")),
                ("nothing found (\"zqxj\")", new LibraryCatalogQuery(SearchText: "zqxj")),
                ("\"%\" (as a character)", new LibraryCatalogQuery(SearchText: "%")),
                ("\"_0\" (as characters)", new LibraryCatalogQuery(SearchText: "_0"))
            };

            var lines = new List<string>
            {
                $"Synthetic catalog: {Items:N0} items (Live Photo every 40), built and indexed in {build.Elapsed.TotalSeconds:0.0} s ({indexed:N0} search rows written).",
                "",
                "| Search | Found (page of 200) | Page: median of 5 | Timeline: median of 5 | Both: median of 5 | Both: first (cold) |",
                "| --- | --- | --- | --- | --- | --- |"
            };
            var over = new List<string>();
            var load = MachineLoad.Start();
            foreach (var (name, query) in cases)
            {
                var page = query with { Limit = 200 };
                var found = 0;
                var pageTimes = new List<double>();
                var timelineTimes = new List<double>();
                var bothTimes = new List<double>();
                for (var run = 0; run < 6; run++)
                {
                    var clock = Stopwatch.StartNew();
                    found = (await catalog.ListAssetsAsync(paths, page)).Count;
                    var pageMs = clock.Elapsed.TotalMilliseconds;
                    await catalog.GetDateTimelineAsync(paths, query);
                    var bothMs = clock.Elapsed.TotalMilliseconds;
                    pageTimes.Add(pageMs);
                    timelineTimes.Add(bothMs - pageMs);
                    bothTimes.Add(bothMs);
                }

                var cold = bothTimes[0];
                var median = Median(bothTimes.Skip(1));
                lines.Add(FormattableString.Invariant($"| {name} | {found} | {Median(pageTimes.Skip(1)):0} ms | {Median(timelineTimes.Skip(1)):0} ms | {median:0} ms | {cold:0} ms |"));
                var limit = found < 200 || name.Contains("дача", StringComparison.Ordinal) ? NarrowLimitMs : BroadLimitMs;
                if (median > limit || Median(pageTimes.Skip(1)) > PageLimitMs)
                {
                    over.Add($"{name}: {median:0} ms (page {Median(pageTimes.Skip(1)):0} ms)");
                }
            }

            // "%" and "_" are ordinary characters: no name has "%", and "_0" is only in "IMG_0…" names.
            Assert.Empty(await catalog.ListAssetsAsync(paths, new LibraryCatalogQuery(SearchText: "%", Limit: 10)));
            Assert.All(await catalog.ListAssetsAsync(paths, new LibraryCatalogQuery(SearchText: "_0", Limit: 50)),
                asset => Assert.Contains("_0", asset.OriginalFilename, StringComparison.Ordinal));

            if (Environment.GetEnvironmentVariable("PEARL_SEARCH_REPORT") is { Length: > 0 } report)
            {
                Directory.CreateDirectory(report);
                await File.WriteAllLinesAsync(Path.Combine(report, "search-100k.md"), lines);
            }

            Assert.True(over.Count == 0, "over the limit: " + string.Join("; ", over) + Environment.NewLine + load.Describe() + Environment.NewLine + string.Join(Environment.NewLine, lines));
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("PEARL_SEARCH_KEEP") is { Length: > 0 } keep)
            {
                // By hand: the catalog stays for a closer look (copied there; the temporary one goes).
                SqliteConnection.ClearAllPools();
                Directory.CreateDirectory(keep);
                File.Copy(Path.Combine(root, "Database", "library.sqlite"), Path.Combine(keep, "library.sqlite"), overwrite: true);
            }

            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    /// <summary>
    /// As a library is: 1 name in 50 says "Дача …", 1 in 70 "family album …"; 7 in 10 photos from iPhones, 2 from a
    /// Canon, 1 without a camera; lenses as they write them.
    /// </summary>
    private static async Task DressAsync(LibraryPaths paths)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
        foreach (var sql in new[]
                 {
                     "UPDATE assets SET original_filename = 'Дача ' || (2000 + rowid % 25) || ' ' || rowid || '.jpg' WHERE rowid % 50 = 0;",
                     "UPDATE assets SET original_filename = 'family album ' || rowid || '.jpg' WHERE rowid % 70 = 0 AND rowid % 50 <> 0;",
                     """
                     INSERT OR REPLACE INTO asset_metadata (asset_id, camera_make, camera_model, lens_model, format)
                     SELECT id,
                            CASE WHEN rowid % 10 < 7 THEN 'Apple' WHEN rowid % 10 < 9 THEN 'Canon' END,
                            CASE WHEN rowid % 10 < 4 THEN 'iPhone 13 Pro' WHEN rowid % 10 < 7 THEN 'iPhone 8' WHEN rowid % 10 < 9 THEN 'Canon EOS 5D Mark II' END,
                            CASE WHEN rowid % 10 < 7 THEN 'iPhone 13 Pro back triple camera 5.7mm f/1.5' WHEN rowid % 10 < 9 THEN 'EF24-105mm f/4L IS USM' END,
                            CASE WHEN rowid % 3 = 0 THEN 'HEIC' ELSE 'JPEG' END
                     FROM assets;
                     """
                 })
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }
}
