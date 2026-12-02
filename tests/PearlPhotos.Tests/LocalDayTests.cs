using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T50 (1): a photo belongs to the day and month it was taken where the computer is, not to its UTC day; the date
/// filters start at local midnight and keep using the date index.
/// </summary>
public sealed class LocalDayTests
{
    private static readonly TimeZoneInfo PlusThree = TimeZoneInfo.CreateCustomTimeZone("Test+03", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
    private static readonly TimeZoneInfo MinusFive = TimeZoneInfo.CreateCustomTimeZone("Test-05", TimeSpan.FromHours(-5), "UTC-5", "UTC-5");
    private static readonly TimeZoneInfo PlusFiveThirty = TimeZoneInfo.CreateCustomTimeZone("Test+0530", new TimeSpan(5, 30, 0), "UTC+5:30", "UTC+5:30");

    /// <summary>Four photos around 1 May 2026 (their file dates, in UTC).</summary>
    private static readonly (string Name, DateTime Utc)[] Photos =
    [
        ("a.jpg", new DateTime(2026, 5, 1, 22, 30, 0, DateTimeKind.Utc)), // +3: 2 May 01:30   -5: 1 May 17:30
        ("b.jpg", new DateTime(2026, 5, 1, 20, 0, 0, DateTimeKind.Utc)),  // +3: 1 May 23:00   -5: 1 May 15:00
        ("c.jpg", new DateTime(2026, 4, 30, 23, 30, 0, DateTimeKind.Utc)), // +3: 1 May 02:30  -5: 30 Apr 18:30
        ("d.jpg", new DateTime(2026, 5, 1, 4, 30, 0, DateTimeKind.Utc))   // +3: 1 May 07:30   -5: 30 Apr 23:30
    ];

    [Fact]
    public async Task Days_and_months_follow_the_local_calendar_at_UTC_plus_three_and_minus_five()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        var catalog = new LibraryCatalogService();

        var east = await catalog.GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery(TimeZone: PlusThree));
        Assert.Equal(["a.jpg"], Names(east, "2026-05-02"));
        Assert.Equal(["b.jpg", "c.jpg", "d.jpg"], Names(east, "2026-05-01"));
        Assert.Equal(2, east.Count);
        var eastMonths = await catalog.GetDateTimelineAsync(fixture.Paths, new LibraryCatalogQuery(TimeZone: PlusThree));
        Assert.Equal([(2026, 5, 4L)], eastMonths.Select(entry => (entry.Year, entry.Month, entry.ItemCount)));

        var west = await catalog.GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery(TimeZone: MinusFive));
        Assert.Equal(["a.jpg", "b.jpg"], Names(west, "2026-05-01"));
        Assert.Equal(["c.jpg", "d.jpg"], Names(west, "2026-04-30"));
        var westMonths = await catalog.GetDateTimelineAsync(fixture.Paths, new LibraryCatalogQuery(TimeZone: MinusFive));
        Assert.Equal([(2026, 5, 0L, 2L), (2026, 4, 2L, 2L)], westMonths.Select(entry => (entry.Year, entry.Month, entry.StartIndex, entry.ItemCount)));

        // Oldest first, and a sort that is not by date (the year scale's other path), give the same local months.
        var oldest = await catalog.GetDateTimelineAsync(fixture.Paths, new LibraryCatalogQuery(SortMode: LibraryCatalogSortMode.OldestFirst, TimeZone: MinusFive));
        Assert.Equal([(2026, 4, 0L, 2L), (2026, 5, 2L, 2L)], oldest.Select(entry => (entry.Year, entry.Month, entry.StartIndex, entry.ItemCount)));
        var byName = await catalog.GetDateTimelineAsync(fixture.Paths, new LibraryCatalogQuery(SortMode: LibraryCatalogSortMode.FilenameAscending, TimeZone: MinusFive));
        Assert.Equal([(2026, 5, 0L, 2L), (2026, 4, 2L, 2L)], byName.Select(entry => (entry.Year, entry.Month, entry.StartIndex, entry.ItemCount)));
    }

    [Fact]
    public async Task A_half_hour_time_zone_splits_the_hour_that_holds_a_month_boundary()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            Write(root, "before.jpg", new DateTime(2026, 4, 30, 18, 15, 0, DateTimeKind.Utc)); // 30 Apr 23:45 at +5:30
            Write(root, "after.jpg", new DateTime(2026, 4, 30, 18, 45, 0, DateTimeKind.Utc));  // 1 May 00:15 at +5:30
        });

        var months = await new LibraryCatalogService().GetDateTimelineAsync(fixture.Paths, new LibraryCatalogQuery(TimeZone: PlusFiveThirty));
        Assert.Equal([(2026, 5, 1L), (2026, 4, 1L)], months.Select(entry => (entry.Year, entry.Month, entry.ItemCount)));
        // 1 May 00:00 at +5:30 is 30 Apr 18:30 UTC: that UTC day is counted per minute; at UTC no day needs it.
        Assert.Contains("2026-04-30", CatalogLocalTime.MonthBoundaryUtcDays(PlusFiveThirty));
        Assert.Contains("2026-04-30", CatalogLocalTime.MonthBoundaryUtcDays(PlusThree));
        Assert.Contains("2026-05-01", CatalogLocalTime.MonthBoundaryUtcDays(MinusFive));
        Assert.Empty(CatalogLocalTime.MonthBoundaryUtcDays(TimeZoneInfo.Utc));
    }

    [Fact]
    public async Task Today_starts_at_local_midnight_and_the_query_keeps_using_the_date_index()
    {
        // 00:30 on 2 May at UTC+3 (21:30 UTC on 1 May): a.jpg (01:30 local) is today, b.jpg (23:00 yesterday) is not.
        var now = new DateTimeOffset(2026, 5, 1, 21, 30, 0, TimeSpan.Zero);
        var today = new DateFilterOption("Today", DateFilterKind.Today).Resolve(now, PlusThree);
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 21, 0, 0, TimeSpan.Zero), today.FromUtc);
        Assert.Equal(new DateTimeOffset(2026, 5, 2, 21, 0, 0, TimeSpan.Zero).AddTicks(-1), today.ToUtc);
        var month = new DateFilterOption("This month", DateFilterKind.ThisMonth).Resolve(now, PlusThree);
        Assert.Equal(new DateTimeOffset(2026, 4, 30, 21, 0, 0, TimeSpan.Zero), month.FromUtc);
        var year = new DateFilterOption("This year", DateFilterKind.ThisYear).Resolve(now, MinusFive);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 5, 0, 0, TimeSpan.Zero), year.FromUtc);

        await using var fixture = await IndexedRootFixture.CreateAsync(Populate);
        var listed = await new LibraryCatalogService().ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery(DateFromUtc: today.FromUtc, DateToUtc: today.ToUtc, TimeZone: PlusThree));
        Assert.Equal(["a.jpg"], listed.Select(asset => asset.OriginalFilename));

        // The filter compares the indexed date expression with two values: no per-row conversion, no sort of the library.
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            await new SyntheticLibraryBuilder().CreateAsync(root, assetCount: 300, options: SyntheticLibraryOptions.Realistic with { AlbumSize = 20, TrashCount = 5 });
            var display = LogicalAssetSql.DisplayDate("a");
            var plan = await ExplainAsync(LibraryPaths.FromRoot(root), $"""
                SELECT a.id FROM assets a LEFT JOIN library_folders lf ON lf.id = a.storage_folder_id
                WHERE 1 = 1 AND a.is_deleted = 0 AND a.source_state <> 'Missing' AND a.is_hidden = 0
                  AND (a.storage_folder_id IS NULL OR lf.is_active = 1) AND {LogicalAssetSql.IsVisible("a")}
                  AND {display} >= '{today.FromUtc!.Value.UtcDateTime:O}' AND {display} <= '{today.ToUtc!.Value.UtcDateTime:O}'
                ORDER BY {display} DESC, a.imported_at_utc DESC, a.id DESC LIMIT 200
                """);
            Assert.Contains("idx_assets_display_order", plan, StringComparison.Ordinal);
            Assert.DoesNotContain("TEMP B-TREE FOR ORDER BY", plan, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void The_import_banner_names_the_year_only_when_it_is_not_this_year()
    {
        var now = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("15 October", LibraryShellViewModel.FormatImportDay(new DateTimeOffset(2026, 10, 15, 9, 0, 0, TimeSpan.Zero), now, PlusThree));
        Assert.Equal("15 October 2025", LibraryShellViewModel.FormatImportDay(new DateTimeOffset(2025, 10, 15, 9, 0, 0, TimeSpan.Zero), now, PlusThree));
        // 31 Dec 23:30 UTC is already the new year at UTC+3.
        Assert.Equal("1 January", LibraryShellViewModel.FormatImportDay(new DateTimeOffset(2025, 12, 31, 23, 30, 0, TimeSpan.Zero), now, PlusThree));
    }

    private static void Populate(string root)
    {
        foreach (var (name, utc) in Photos)
        {
            Write(root, name, utc);
        }
    }

    private static void Write(string root, string name, DateTime utc)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, name);
        File.SetLastWriteTimeUtc(path, utc);
    }

    private static IReadOnlyList<string> Names(IReadOnlyList<LibraryTimelineGroup> groups, string day)
        => groups.Single(group => group.DateKey == day).Items.Select(item => item.OriginalFilename).Order(StringComparer.Ordinal).ToList();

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
}
