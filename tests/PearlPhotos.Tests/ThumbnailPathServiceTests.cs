using PearlPhotos.Core;
using PearlPhotos.Media;

namespace PearlPhotos.Tests;

public sealed class ThumbnailPathServiceTests
{
    [Fact]
    public async Task Thumbnail_paths_are_under_cache_and_use_asset_id()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var assetId = AssetId.New().Value;
            var service = new ThumbnailPathService();

            var small = service.GetSmallThumbnailPath(paths, assetId);
            var medium = service.GetMediumThumbnailPath(paths, assetId);

            Assert.Equal($"Cache/Thumbnails/small/{assetId}.jpg", service.GetRelativeSmallThumbnailPath(assetId));
            Assert.Equal($"Cache/Thumbnails/medium/{assetId}.jpg", service.GetRelativeMediumThumbnailPath(assetId));
            Assert.Contains(Path.Combine("Cache", "Thumbnails", "small"), small);
            Assert.Contains(Path.Combine("Cache", "Thumbnails", "medium"), medium);
            Assert.EndsWith($"{assetId}.jpg", small, StringComparison.Ordinal);
            Assert.EndsWith($"{assetId}.jpg", medium, StringComparison.Ordinal);
            Assert.DoesNotContain("IMG_0001", small, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(Path.GetFullPath(paths.Root), Path.GetFullPath(small), StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(Path.GetFullPath(paths.Root), Path.GetFullPath(medium), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
}
