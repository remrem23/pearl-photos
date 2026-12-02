using System.Security.Cryptography;
using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// AVIF files (T76): copied like any photo, from an iPhone and from a folder, counted as photos. When there is no decoding
/// them, the file is still copied and its place shows the usual placeholder. All files here are made up on the spot.
/// </summary>
public sealed class AvifSupportTests
{
    /// <summary>An AVIF's start, then bytes no decoder can read: what a file looks like to a Pearl that can't decode it.</summary>
    private static byte[] Undecodable(int seed = 1)
    {
        byte[] start = [0, 0, 0, 0x1C, .. "ftypavif"u8.ToArray(), 0, 0, 0, 0, .. "avifmif1miaf"u8.ToArray()];
        var rest = new byte[4096];
        new Random(seed).NextBytes(rest);
        return [.. start, .. rest];
    }

    [Theory]
    [InlineData("IMG_0001.AVIF")]
    [InlineData("image.avif")]
    [InlineData(".avif")]
    public void An_avif_is_a_supported_photo(string name)
    {
        var policy = new SupportedMediaTypePolicy();
        Assert.True(policy.IsSupported(name));
        Assert.Equal(MediaType.Photo, policy.GetMediaTypeGuess(name));
    }

    [Theory]
    [InlineData("avif")]
    [InlineData("avis")]
    public void An_avif_saved_under_a_movie_name_is_recognised_as_an_image(string brand)
    {
        byte[] header = [0, 0, 0, 0x1C, .. "ftyp"u8.ToArray(), .. System.Text.Encoding.ASCII.GetBytes(brand), 0, 0, 0, 0];
        var content = MediaContentSniffer.Sniff(header);
        Assert.True(MediaContentSniffer.IsImage(content));
        Assert.Equal(".avif", MediaContentSniffer.ImageExtension(content));
    }

    [Fact]
    public void The_viewer_shows_it_and_it_is_not_registered_with_windows()
    {
        Assert.Equal(PearlPhotos.Desktop.QuickView.QuickViewKind.Photo, PearlPhotos.Desktop.QuickView.QuickViewFormats.Kind("picture.avif"));
        Assert.DoesNotContain(".avif", PearlPhotos.Desktop.QuickView.FileAssociationRegistrar.PhotoExtensions);
    }

    [Fact]
    public void Its_tile_on_the_iphone_page_is_turned_as_its_file_says()
        => Assert.True(IPhoneThumbnailOrientation.MayCarryTurn("IMG_0900.AVIF"));

    [Trait("Category", "Slow")]
    [Fact]
    public async Task From_an_iphone_it_is_new_counted_as_a_photo_and_copied_byte_for_byte()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(2);
        var bytes = Undecodable();
        phone.Add("100APPLE", "IMG_0900.AVIF", bytes, new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero));

        var (scan, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        var avif = scan.Candidates.Single(candidate => candidate.OriginalFilename == "IMG_0900.AVIF");
        Assert.Equal(IPhoneMediaPlanningStatus.New, avif.PlanningStatus);
        Assert.Equal(MediaType.Photo, avif.MediaTypeGuess);
        Assert.Equal(0, scan.UnsupportedCount);
        Assert.Equal(3, result.ImportedCount);
        Assert.Equal(0, result.FailedCount);
        var copied = Directory.EnumerateFiles(library.Destination).Single(path => Path.GetFileName(path) == "IMG_0900.AVIF");
        Assert.Equal(SHA256.HashData(bytes), SHA256.HashData(await File.ReadAllBytesAsync(copied)));

        // The next look knows it, and doesn't offer it again.
        var again = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);
        Assert.Equal(IPhoneMediaPlanningStatus.LikelyExisting, again.Candidates.Single(candidate => candidate.OriginalFilename == "IMG_0900.AVIF").PlanningStatus);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task From_a_folder_it_is_copied_and_a_deep_health_check_finds_nothing_wrong()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            var bytes = Undecodable(2);
            await File.WriteAllBytesAsync(Path.Combine(source, "picture.avif"), bytes);

            var plan = await new FolderImportPlanner().PlanAsync(paths, source);
            var result = await new FolderImportExecutor().ExecuteAsync(paths, plan.ImportSession.Id);

            var asset = (await new AssetRepository(paths).ListAsync()).Single();
            Assert.Equal(MediaType.Photo, asset.MediaType);
            Assert.Equal(1, result.ImportedCount);
            var copied = Path.Combine(paths.Root, asset.LibraryPath.Replace('/', Path.DirectorySeparatorChar));
            Assert.Equal(SHA256.HashData(bytes), SHA256.HashData(await File.ReadAllBytesAsync(copied)));

            var report = await new LibraryHealthReportService().RunAsync(paths, LibraryHealthOptions.Deep);
            Assert.Equal(HealthStatus.Healthy, report.Category(LibraryHealthReportService.ManagedKey)!.Status);
            Assert.Equal(HealthStatus.Healthy, report.Category(LibraryHealthReportService.DatabaseKey)!.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task An_avif_that_can_not_be_decoded_gets_no_thumbnail_and_no_fault()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var original = Path.Combine(paths.Originals, "Unknown", "picture.avif");
            Directory.CreateDirectory(Path.GetDirectoryName(original)!);
            await File.WriteAllBytesAsync(original, Undecodable(3));
            var asset = ThumbnailGeneratorTests.CreatePhotoAsset(AssetId.New().Value, "Originals/Unknown/picture.avif", ".avif");

            var result = await new ThumbnailGenerator().GenerateAsync(paths, asset, ThumbnailSize.Small);

            Assert.NotEqual(ThumbnailStatus.Completed, result.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_real_avif_gets_a_thumbnail_when_the_decoder_can_read_it()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var original = Path.Combine(paths.Originals, "Unknown", "made-up.avif");
            Directory.CreateDirectory(Path.GetDirectoryName(original)!);
            using (var image = new MagickImage(new MagickColor("#3366cc"), 64, 48))
            {
                await image.WriteAsync(original, MagickFormat.Avif);
            }

            var asset = ThumbnailGeneratorTests.CreatePhotoAsset(AssetId.New().Value, "Originals/Unknown/made-up.avif", ".avif");

            var result = await new ThumbnailGenerator().GenerateAsync(paths, asset, ThumbnailSize.Small);

            Assert.Equal(ThumbnailStatus.Completed, result.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
}
