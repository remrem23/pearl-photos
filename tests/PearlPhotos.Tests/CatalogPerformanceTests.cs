using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Regression tests for the catalog performance root causes: the grid order must come from an index (no full sort
/// per page), the viewer's next/previous must follow the grid order exactly (including items with equal dates),
/// and the fast date timeline must match the rows.
/// </summary>
[Trait("Category", "Slow")]
public sealed class CatalogPerformanceTests
{
    [Fact]
    public async Task Grid_page_query_walks_the_display_order_index_without_sorting_the_library()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 300, options: SyntheticLibraryOptions.Realistic with { AlbumSize = 20, TrashCount = 5 });
            var paths = LibraryPaths.FromRoot(root);
            var display = LogicalAssetSql.DisplayDate("a");
            var plan = await ExplainAsync(paths, $"""
                SELECT a.id FROM assets a LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
                WHERE 1 = 1 AND a.is_deleted = 0 AND a.source_state <> 'Missing' AND a.is_hidden = 0
                  AND (a.storage_folder_id IS NULL OR lf.is_active = 1) AND {LogicalAssetSql.IsVisible("a")}
                ORDER BY {display} DESC, a.imported_at_utc DESC, a.id DESC LIMIT 200 OFFSET 100
                """);

            Assert.Contains("idx_assets_display_order", plan, StringComparison.Ordinal);
            Assert.DoesNotContain("TEMP B-TREE FOR ORDER BY", plan, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Theory]
    [InlineData(LibraryCatalogSortMode.NewestFirst)]
    [InlineData(LibraryCatalogSortMode.OldestFirst)]
    [InlineData(LibraryCatalogSortMode.ImportedNewestFirst)]
    public async Task Viewer_next_and_previous_follow_the_grid_order_exactly_even_with_equal_dates(LibraryCatalogSortMode sortMode)
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 60, options: new SyntheticLibraryOptions(LivePhotoEvery: 7));
            var paths = LibraryPaths.FromRoot(root);
            // Many equal sort keys: ties must be broken the same way by the grid and by next/previous.
            await ExecuteAsync(paths, "UPDATE assets SET taken_at_utc = '2024-05-01T10:00:00.0000000Z' WHERE rowid % 3 = 0;");
            await ExecuteAsync(paths, "UPDATE assets SET imported_at_utc = '2024-06-01T10:00:00.0000000Z' WHERE rowid % 5 = 0;");
            var catalog = new LibraryCatalogService();
            var query = new LibraryCatalogQuery(Limit: 1000, SortMode: sortMode);
            var grid = (await catalog.ListAssetsAsync(paths, query)).Select(asset => asset.AssetId).ToList();

            var walked = new List<string> { grid[0] };
            var context = await catalog.GetNavigationContextAsync(paths, query, grid[0]);
            Assert.Null(context.PreviousAssetId);
            Assert.Equal(1, context.CurrentIndex);
            Assert.Equal(grid.Count, context.TotalCount);
            while (context.NextAssetId is { } next)
            {
                walked.Add(next);
                context = await catalog.GetNavigationContextAsync(paths, query, next);
                Assert.Equal(walked.Count, context.CurrentIndex);
                Assert.Equal(walked[^2], context.PreviousAssetId);
            }

            Assert.Equal(grid, walked);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Pages_deep_in_the_library_match_the_full_ordered_list()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 450, options: SyntheticLibraryOptions.Realistic with { AlbumSize = 30, TrashCount = 10 });
            var paths = LibraryPaths.FromRoot(root);
            var catalog = new LibraryCatalogService();
            var all = (await catalog.ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 5000))).Select(asset => asset.AssetId).ToList();
            var paged = new List<string>();
            for (var offset = 0; offset < all.Count; offset += 97)
            {
                paged.AddRange((await catalog.ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 97, Offset: offset))).Select(asset => asset.AssetId));
            }

            Assert.Equal(all, paged);
            Assert.Equal(all.Count, all.Distinct().Count());
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Theory]
    [InlineData(LibraryCatalogSortMode.NewestFirst)]
    [InlineData(LibraryCatalogSortMode.OldestFirst)]
    public async Task Date_timeline_month_starts_point_at_the_first_item_of_each_month(LibraryCatalogSortMode sortMode)
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 400, options: SyntheticLibraryOptions.Realistic with { AlbumSize = 0, TrashCount = 10 });
            var paths = LibraryPaths.FromRoot(root);
            var catalog = new LibraryCatalogService();
            var query = new LibraryCatalogQuery(Limit: 5000, SortMode: sortMode);
            var rows = await catalog.ListAssetsAsync(paths, query);
            var months = await catalog.GetDateTimelineAsync(paths, query);

            Assert.Equal(rows.Count, months.Sum(month => month.ItemCount));
            Assert.All(months, month => Assert.Equal(rows.Count, month.TotalCount));
            foreach (var month in months)
            {
                // Months are the person's (the query's time zone), not UTC: a photo taken just after midnight on the 1st
                // belongs to the new month.
                var first = TimeZoneInfo.ConvertTime(rows[(int)month.StartIndex].DisplayDateUtc, query.Zone).DateTime;
                Assert.Equal((month.Year, month.Month), (first.Year, first.Month));
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Library_summary_counts_logical_items_in_one_pass()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 200, options: SyntheticLibraryOptions.Realistic with { AlbumSize = 0, TrashCount = 12 });
            var paths = LibraryPaths.FromRoot(root);
            var summary = await new LibraryCatalogService().GetSummaryAsync(paths);
            var listed = await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 5000));

            Assert.Equal(listed.Count, summary.TotalAssets);
            // T121: a RAW file is a photo: photos and videos add up to the tiles.
            Assert.Equal(listed.Count(asset => asset.MediaType is MediaType.Photo or MediaType.LivePhotoStill or MediaType.Raw), summary.PhotosCount);
            Assert.Equal(summary.TotalAssets, summary.PhotosCount + summary.VideosCount);
            Assert.Equal(listed.Count(asset => asset.MediaType is MediaType.Video or MediaType.LivePhotoMotion), summary.VideosCount);
            Assert.Equal(12, summary.DeletedCount);
            Assert.DoesNotContain(listed, asset => asset.MediaType == MediaType.LivePhotoMotion);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private static async Task<string> ExplainAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(3));
        }

        return string.Join(" | ", lines);
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
