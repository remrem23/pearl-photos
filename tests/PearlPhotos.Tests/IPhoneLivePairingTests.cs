using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;

namespace PearlPhotos.Tests;

/// <summary>
/// A Live Photo's two halves in iPhone Import's preview (T58, LIV/EDT): an .AAE edit file beside them doesn't break the
/// pair, and without folders (scans through the helper) the iPhone's dates keep apart files that only share a name.
/// </summary>
public sealed class IPhoneLivePairingTests
{
    private static readonly DateTimeOffset Moment = new(2024, 5, 1, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null)]
    [InlineData("\\Internal Storage\\DCIM\\100APPLE")]
    public void An_edit_file_beside_a_live_photo_does_not_break_the_pair(string? folder)
    {
        // The .AAE comes first, as it can in WPD's order; it must not be taken for the photo.
        var items = new[]
        {
            Item("IMG_0002.AAE", MediaType.Unknown, Moment, folder),
            Item("IMG_0002.HEIC", MediaType.Photo, Moment, folder),
            Item("IMG_0002.MOV", MediaType.Video, Moment, folder)
        };

        var pair = Assert.Single(IPhoneLivePairing.Pair(items, item => item));

        Assert.Equal("IMG_0002.HEIC", pair.Still.OriginalFilename);
        Assert.Equal("IMG_0002.MOV", pair.Motion.OriginalFilename);
    }

    [Fact]
    public void Without_folders_names_that_repeat_after_IMG_9999_pair_only_by_their_moment()
    {
        var items = new[]
        {
            Item("IMG_0001.JPG", MediaType.Photo, Moment),
            Item("IMG_0001.MOV", MediaType.Video, Moment.AddSeconds(1)),
            Item("IMG_0001.JPG", MediaType.Photo, Moment.AddMonths(8)),
            Item("IMG_0001.MOV", MediaType.Video, Moment.AddMonths(9))
        };

        var pair = Assert.Single(IPhoneLivePairing.Pair(items, item => item));

        Assert.Equal(Moment, pair.Still.CreatedAtUtc);
        Assert.Equal(Moment.AddSeconds(1), pair.Motion.CreatedAtUtc);
    }

    [Fact]
    public void A_photo_and_an_ordinary_video_that_share_a_name_are_not_a_live_photo()
    {
        var items = new[]
        {
            Item("IMG_0005.JPG", MediaType.Photo, Moment),
            Item("IMG_0005.MOV", MediaType.Video, Moment.AddHours(2))
        };

        Assert.Empty(IPhoneLivePairing.Pair(items, item => item));
    }

    [Fact]
    public void Without_dates_only_a_lone_photo_and_movie_of_a_name_pair()
    {
        Assert.Single(IPhoneLivePairing.Pair(
            [Item("IMG_0007.JPG", MediaType.Photo, null), Item("IMG_0007.MOV", MediaType.Video, null)],
            item => item));
        Assert.Empty(IPhoneLivePairing.Pair(
            [Item("IMG_0007.JPG", MediaType.Photo, null), Item("IMG_0007.JPG", MediaType.Photo, null), Item("IMG_0007.MOV", MediaType.Video, null)],
            item => item));
    }

    [Fact]
    public async Task The_real_scanner_on_a_phone_with_edit_files_gives_one_live_photo()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone();
        phone.Add("100APPLE", "IMG_0002.HEIC", RealisticFakeIPhone.Jpeg(2), Moment);
        phone.Add("100APPLE", "IMG_0002.AAE", "<plist/>"u8.ToArray(), Moment.AddSeconds(30));
        phone.Add("100APPLE", "IMG_0002.MOV", RealisticFakeIPhone.Jpeg(3), Moment);
        phone.Add("100APPLE", "IMG_0003.JPG", RealisticFakeIPhone.Jpeg(4), Moment.AddMinutes(1));

        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        var pair = Assert.Single(IPhoneLivePairing.Pair(scan.Candidates, candidate => candidate));
        Assert.Equal("IMG_0002.HEIC", pair.Still.OriginalFilename);
        Assert.Equal("IMG_0002.MOV", pair.Motion.OriginalFilename);
    }

    private static IPhoneMediaCandidate Item(string name, MediaType type, DateTimeOffset? created, string? folder = null)
        => new(
            CandidateId: Guid.NewGuid().ToString("N"),
            DeviceId: "redacted-test",
            DeviceDisplayName: "Apple iPhone",
            OriginalFilename: name,
            Extension: Path.GetExtension(name),
            MediaTypeGuess: type,
            FastFingerprint: string.Empty,
            PlanningStatus: IPhoneMediaPlanningStatus.New,
            AccessStatus: IPhoneMediaAccessStatus.Readable,
            ParentPath: folder,
            CreatedAtUtc: created);
}
