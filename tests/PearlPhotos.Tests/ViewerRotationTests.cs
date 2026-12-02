using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;
using Corner = PearlPhotos.Tests.OrientationTests.Corner;

namespace PearlPhotos.Tests;

public sealed class ViewerRotationTests
{
    [Theory]
    [InlineData(0, "Width", 1200)]
    [InlineData(0, "Height", 780)]
    [InlineData(90, "Width", 780)]
    [InlineData(90, "Height", 1200)]
    [InlineData(270, "Width", 780)]
    [InlineData(180, "Height", 780)]
    public void Fit_limits_swap_for_a_quarter_turn(int degrees, string side, double expected)
    {
        var limit = new RotatedFitSizeConverter().Convert([1200d, 780d, degrees], typeof(double), side, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expected, limit);
    }

    [Fact]
    public void Fit_limits_are_open_before_layout()
    {
        var limit = new RotatedFitSizeConverter().Convert([0d, double.NaN, 90], typeof(double), "Width", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(double.PositiveInfinity, limit);
    }

    [Theory]
    [InlineData(1, Corner.TopLeft, false)]
    [InlineData(2, Corner.TopRight, false)]
    [InlineData(3, Corner.BottomRight, false)]
    [InlineData(4, Corner.BottomLeft, false)]
    [InlineData(5, Corner.TopLeft, true)]
    [InlineData(6, Corner.TopRight, true)]
    [InlineData(7, Corner.BottomRight, true)]
    [InlineData(8, Corner.BottomLeft, true)]
    public void Viewer_shows_every_exif_orientation_upright(int exif, Corner expected, bool portrait)
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var path = Path.Combine(folder, "photo.jpg");
            OrientationTests.WriteMarkerJpeg(path, exif);

            var image = OrientedImageLoader.Load(path);

            Assert.Equal(portrait, image.PixelHeight > image.PixelWidth);
            Assert.Equal(expected, FindMarker(image));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void Upright_thumbnail_is_shown_as_it_is()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var source = Path.Combine(folder, "photo.jpg");
            OrientationTests.WriteMarkerJpeg(source, 6);
            var thumbnail = Path.Combine(folder, "thumb.jpg");
            new ThumbnailRenderer().Render(new ThumbnailRenderRequest(source, MediaType.Photo, ".jpg", ThumbnailSize.Medium, thumbnail));

            var image = OrientedImageLoader.Load(thumbnail);

            Assert.True(image.PixelHeight > image.PixelWidth);
            Assert.Equal(Corner.TopRight, FindMarker(image));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public async Task Details_preview_is_upright()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => OrientationTests.WriteMarkerJpeg(Path.Combine(root, "turned.jpg"), 6));
        var assetId = await fixture.AssetIdAsync("turned.jpg");
        await using (var service = new ThumbnailService(fixture.Paths, options: new ThumbnailServiceOptions { EnableBacklog = false }))
        {
            await service.StartAsync();
            await service.RequestAsync(assetId, ThumbnailVariant.Medium, ThumbnailPriority.Visible).WaitAsync(TimeSpan.FromSeconds(60));
        }

        var details = await new LibraryCatalogService().GetAssetDetailsAsync(fixture.Paths, assetId);
        var panel = AssetDetailsPanelViewModel.From(details!, fixture.Paths);

        Assert.NotNull(panel.PreviewThumbnailPath);
        OrientationTests.AssertMarker(panel.PreviewThumbnailPath!, Corner.TopRight, portrait: true);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Portrait_iPhone_Live_Photo_still_and_motion_agree_without_catalog_metadata()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var id = LivePhotoFixtures.NewIdentifier();
            var still = Path.Combine(source, "IMG_9924.JPG");
            // Stored landscape and marked "rotate 90 CW" (EXIF 6), as an iPhone held upright writes it.
            LivePhotoFixtures.CreateStill(still, id, orientation: 6);

            var motion = Path.Combine(source, "IMG_9924.MOV");
            LivePhotoFixtures.CreateMotion(motion, id);
            File.WriteAllBytes(motion, VideoRotationTests.WithRotation(File.ReadAllBytes(motion), 90));

            // No metadata job runs: the viewer must not depend on catalog orientation, which may be missing.
            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            await new LivePhotoLinker().LinkAsync(paths);
            var stillId = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery())).Single().AssetId;

            var viewer = new ViewerViewModel(new DesktopLibraryCoordinator(), paths, new LibraryCatalogQuery());
            await viewer.LoadAsync(stillId);

            Assert.True(viewer.IsLivePhotoMode);
            var image = Assert.IsAssignableFrom<BitmapSource>(viewer.DisplayImageSource);
            Assert.True(image.PixelHeight > image.PixelWidth, $"still shown {image.PixelWidth}x{image.PixelHeight}");
            // The shown image is already upright: only the user's own turns are added.
            Assert.Equal(0, viewer.VisualRotationDegrees);
            // The movie is stored landscape too and turned by its track rotation, so it plays portrait like the still.
            Assert.Equal(90, viewer.MotionRotationDegrees);
            Assert.True(DisplayOrientation.FromRotation(viewer.MotionRotationDegrees).SwapsDimensions);
            Assert.Equal(0, viewer.VideoRotationDegrees);

            // While the movie plays it covers the still; neither the still nor a placeholder shows around it.
            viewer.TogglePlaybackCommand.Execute(null);
            Assert.True(viewer.ShowLiveMotionPlayer);
            Assert.False(viewer.ShowImage);
            Assert.False(viewer.ShowFallback);
            viewer.LiveMotionEnded();
            Assert.True(viewer.ShowImage);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static Corner FindMarker(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        var pixels = new byte[width * height * 4];
        converted.CopyPixels(pixels, width * 4, 0);

        bool IsRed(int x, int y)
        {
            var offset = ((y * width) + x) * 4;
            return pixels[offset + 2] > 150 && pixels[offset] < 110;
        }

        const int inset = 3;
        var corners = new Dictionary<Corner, bool>
        {
            [Corner.TopLeft] = IsRed(inset, inset),
            [Corner.TopRight] = IsRed(width - 1 - inset, inset),
            [Corner.BottomLeft] = IsRed(inset, height - 1 - inset),
            [Corner.BottomRight] = IsRed(width - 1 - inset, height - 1 - inset)
        };
        var red = corners.Where(pair => pair.Value).Select(pair => pair.Key).ToList();
        Assert.True(red.Count == 1, $"expected one red corner, found {red.Count}");
        return red[0];
    }
}
