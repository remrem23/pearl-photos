using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>Items are sorted and grouped by when they were taken, never by when they were added to the library.</summary>
public sealed class CatalogDisplayDateTests
{
    [Fact]
    public async Task Indexed_file_uses_its_own_date_until_the_capture_date_is_read()
    {
        var old = new DateTime(2020, 6, 13, 21, 7, 38, DateTimeKind.Utc);
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            var path = Path.Combine(root, "20200613_IMG_2807.JPG");
            TestImageFactory.CreateJpeg(path);
            File.SetLastWriteTimeUtc(path, old);
            TestImageFactory.CreateJpeg(Path.Combine(root, "today.jpg"));
        });

        var assets = await new LibraryCatalogService().ListAssetsAsync(fixture.Paths, new LibraryCatalogQuery());

        var photo = assets.Single(asset => asset.OriginalFilename == "20200613_IMG_2807.JPG");
        Assert.Null(photo.TakenAtUtc);
        Assert.Equal(old, photo.DisplayDateUtc.UtcDateTime);
        // Newest first: today's file comes before the 2020 photo, although both were added just now.
        Assert.Equal("today.jpg", assets[0].OriginalFilename);
        var timeline = await new LibraryCatalogService().GetDateTimelineAsync(fixture.Paths, new LibraryCatalogQuery());
        Assert.Contains(timeline, entry => entry.Year == 2020 && entry.Month == 6);
        var groups = await new LibraryCatalogService().GetTimelineAsync(fixture.Paths, new LibraryCatalogQuery());
        Assert.Contains(groups, group => group.DateKey == "2020-06-13");
    }
}
