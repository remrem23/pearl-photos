using System.Windows;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T167: "Compare with the iPhone" says honestly that the numbers are close, not equal, and shows how they are counted;
/// the scan's event in the log has the same numbers. On the pretend iPhone (never a real one).
/// </summary>
public sealed class IPhoneCountBreakdownTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 12, 9, 0, 0, TimeSpan.Zero);

    private static IPhoneMediaCandidate Item(string name, int second, long size = 2_000_000, string folder = "DCIM/100APPLE", long? durationMs = null, bool hidden = false)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var type = extension is ".mov" or ".mp4" ? MediaType.Video : MediaType.Photo;
        return new IPhoneMediaCandidate(name, "device", "iPhone", name, extension, type, "", IPhoneMediaPlanningStatus.Unknown,
            hidden ? IPhoneMediaAccessStatus.Inaccessible : IPhoneMediaAccessStatus.Readable,
            ParentPath: folder, FileSize: size, CreatedAtUtc: At.AddSeconds(second), DurationMs: durationMs);
    }

    private static IReadOnlyList<IPhoneMediaCandidate> Sample() =>
    [
        Item("IMG_0001.HEIC", 0), Item("IMG_0001.MOV", 0),          // a Live Photo: one photo
        Item("IMG_0002.HEIC", 10), Item("IMG_E0002.HEIC", 10),     // edited: the iPhone counts one
        Item("IMG_0003.MOV", 20, size: 3_000_000),                 // a Live Photo's video, its photo only in iCloud
        Item("IMG_0004.MOV", 30, size: 90_000_000),                // a video
        Item("IMG_0005.JPG", 40),
        Item("IMG_0006.HEIC", 50, folder: "DCIM/101APPLE", hidden: true),
    ];

    [Fact]
    public void Each_file_is_counted_once_and_the_steps_add_up()
    {
        var counts = IPhoneCountBreakdown.From(Sample(), item => item, item => item.AccessStatus == IPhoneMediaAccessStatus.Inaccessible);
        Assert.Equal((8, 1, 1, 1, 3, 2), (counts.Files, counts.LiveVideos, counts.EditedVersions, counts.NotShown, counts.Photos, counts.Videos));
        Assert.Equal(counts.Files, counts.LiveVideos + counts.EditedVersions + counts.NotShown + counts.Photos + counts.Videos);
        Assert.Equal("IMG_0003.MOV", Assert.Single(counts.LiveVideosWithoutPhoto).OriginalFilename);
        Assert.Equal(
            "files 8; Live Photo videos with their photo 1; edited versions 1; not shown on the iPhone 1; = photos 3, videos 2; Live Photo videos without their photo 1",
            counts.ToLogText());
    }

    [Fact]
    public void A_Live_Photo_s_video_is_told_by_its_length_or_without_one_by_its_size()
    {
        Assert.True(IPhoneCountBreakdown.LooksLikeLiveVideo(Item("IMG_1.MOV", 0, size: 50_000_000, durationMs: 2_900)));
        Assert.False(IPhoneCountBreakdown.LooksLikeLiveVideo(Item("IMG_2.MOV", 0, size: 2_000_000, durationMs: 12_000)));
        Assert.True(IPhoneCountBreakdown.LooksLikeLiveVideo(Item("IMG_3.MOV", 0, size: 4_000_000)));
        Assert.False(IPhoneCountBreakdown.LooksLikeLiveVideo(Item("IMG_4.MOV", 0, size: 7_000_000)));
        Assert.False(IPhoneCountBreakdown.LooksLikeLiveVideo(Item("IMG_5.MP4", 0, size: 1_000_000)));
    }

    [Theory]
    [InlineData(5, 10_000, false)]
    [InlineData(20, 1_000, false)]
    [InlineData(21, 1_000, true)]
    [InlineData(50, 10_000, false)]
    [InlineData(51, 10_000, true)]
    public void A_difference_is_large_past_20_or_half_a_percent_of_the_photos(int withoutPhoto, int photos, bool large)
        => Assert.Equal(large, LibraryShellViewModel.IsLargeIPhoneGap(withoutPhoto, photos));

    [Fact]
    public async Task The_scan_s_event_in_the_log_has_the_same_numbers_and_no_file_names()
    {
        var events = new List<string>();
        var writer = new DiagnosticEventWriter((diagnostic, _) =>
        {
            events.Add(diagnostic.Message);
            return Task.CompletedTask;
        });
        var device = (await new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(new RealisticFakeIPhone())).DetectAsync()).Devices[0];
        var result = new IPhoneMediaScanResult(
            ScanId: "s", Device: device, StartedAtUtc: At, FinishedAtUtc: At, Candidates: Sample(), Warnings: [], UserMessage: "",
            BackendName: "WPD", ScanStatus: IPhoneMediaScanStatuses.Completed, IsFreshScan: true);
        await IPhoneMediaScanDiagnosticReporter.WriteResultAsync(writer, result);
        var completed = Assert.Single(events, message => message.Contains("Counted as the iPhone counts", StringComparison.Ordinal));
        Assert.Contains("= photos 3, videos 2; Live Photo videos without their photo 1", completed);
        Assert.DoesNotContain("IMG_", completed);
    }

    // The page ---------------------------------------------------------------------------------------------------------

    /// <summary>20 photos (two of them Live Photos, one with an edited version), a video, and Live Photo videos without photo.</summary>
    internal static RealisticFakeIPhone Phone(int withoutPhoto)
    {
        var phone = new RealisticFakeIPhone { MonthFolders = true };
        const string folder = "202610__";
        for (var index = 1; index <= 20; index++)
        {
            phone.Add(folder, $"IMG_{index:0000}.HEIC", RealisticFakeIPhone.Jpeg(index), At.AddMinutes(index));
        }

        phone.Add(folder, "IMG_0001.MOV", new byte[1_500_000], At.AddMinutes(1));
        phone.Add(folder, "IMG_0002.MOV", new byte[1_500_000], At.AddMinutes(2));
        phone.Add(folder, "IMG_E0003.HEIC", RealisticFakeIPhone.Jpeg(303), At.AddMinutes(3));
        phone.Add(folder, "IMG_0100.MOV", new byte[7_000_000], At.AddHours(2));
        for (var index = 0; index < withoutPhoto; index++)
        {
            phone.Add(folder, $"IMG_{200 + index:0000}.MOV", new byte[1_200_000], At.AddHours(3).AddMinutes(index));
        }

        return phone;
    }

    internal static async Task<LibraryShellViewModel> ScannedPageAsync(IPhoneCampaignStageATests.TestLibrary library, RealisticFakeIPhone phone, IAppSettingsService? settings = null)
    {
        var (scanner, executor) = phone.Pipeline(new IPhoneRememberingScanner(phone));
        var coordinator = new DesktopLibraryCoordinator(
            iphoneDeviceDetector: new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(phone)),
            iphoneMediaScanner: scanner,
            iphoneImportExecutor: executor);
        var viewModel = new LibraryShellViewModel(
            coordinator: coordinator,
            appSettingsService: settings ?? new AppSettingsService(Path.Combine(Path.GetTempPath(), $"pearl-t167-{Guid.NewGuid():N}", "settings.json")))
        {
            IPhonePresenceInterval = TimeSpan.Zero,
            IPhoneLockedRetry = TimeSpan.Zero,
            IPhoneEmptyAnswerPause = TimeSpan.Zero
        };
        await viewModel.OpenLibraryAsync(library.Paths.Root);
        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        return viewModel;
    }

    [Fact]
    public async Task A_small_difference_is_said_calmly_with_how_it_is_counted()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var page = await ScannedPageAsync(library, Phone(withoutPhoto: 1));
        try
        {
            Assert.True(page.HasIPhoneAboutCompare);
            // 20 photos and 1 video (+1 Live Photo video without its photo): 25 files.
            Assert.StartsWith("The iPhone showed Pearl 20 photos and 2 videos.", page.IPhoneAboutCompareText);
            Assert.Contains("A difference of a few is normal", page.IPhoneAboutCompareText);
            Assert.False(page.IsIPhoneAboutCompareWarning);
            Assert.Equal(
                ["Files from the iPhone: 25", "− Live Photo videos counted with their photos: 2", "− edited versions (IMG_E…): 1", "= 20 photos and 2 videos"],
                page.IPhoneHowCountedLines);
            Assert.Equal("Live Photo videos without their photo: 1 — the photo is most likely only in iCloud", page.IPhoneLiveWithoutPhotoText);

            Assert.False(page.IsIPhoneHowCountedOpen);
            page.ToggleIPhoneHowCountedCommand.Execute(null);
            Assert.True(page.IsIPhoneHowCountedOpen);

            // "Show them": only that video in the list; a filter shows the rest again.
            page.ShowIPhoneLiveWithoutPhotoCommand.Execute(null);
            Assert.Equal("IMG_0200.MOV", Assert.Single(page.IPhonePicker.Shown).OriginalFilename);
            page.SetIPhoneFilter(IPhonePickerFilter.All, IPhonePickerKind.PhotosAndVideos);
            Assert.Equal(page.IPhonePicker.Items.Count, page.IPhonePicker.Shown.Count);
        }
        finally
        {
            await page.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Many_Live_Photo_videos_without_photo_make_it_a_warning()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var page = await ScannedPageAsync(library, Phone(withoutPhoto: 25));
        try
        {
            Assert.True(page.IsIPhoneAboutCompareWarning);
            Assert.StartsWith("The iPhone showed Pearl 20 photos and 26 videos.", page.IPhoneAboutCompareText);
            Assert.Equal("Live Photo videos without their photo: 25 — the photo is most likely only in iCloud", page.IPhoneLiveWithoutPhotoText);
        }
        finally
        {
            await page.ShutdownAsync();
        }
    }

    [Fact]
    public void In_Russian_the_words_are_the_owner_s()
    {
        PearlLanguage.Apply(UiLanguage.Russian);
        try
        {
            Assert.StartsWith("iPhone показал Pearl 10 135 фото и 1 120 видео. Обычно это почти совпадает с «Настройки › Основные › Об этом устройстве».",
                PearlText.Format(Strings.IPhone_AboutCompare, 10_135, 1_120).Replace(' ', ' '));
            Assert.Equal("Как посчитано", Strings.IPhone_HowCounted);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }
    }

    // Pictures for the owner (only when PEARL_T167_SHOTS names a folder) --------------------------------------------------

    [Fact]
    public void Pictures_of_a_small_and_a_large_difference_with_how_it_is_counted()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T167_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            PearlLanguage.Apply(UiLanguage.Russian);
            try
            {
                foreach (var (name, withoutPhoto) in new[] { ("small", 1), ("large", 25) })
                {
                    await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
                    var page = await ScannedPageAsync(library, Phone(withoutPhoto));
                    var window = new MainWindow
                    {
                        DataContext = page, Width = 1440, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
                    };
                    window.Show();
                    try
                    {
                        page.IsIPhoneHowCountedOpen = true;
                        await WalkthroughUiTests.SettleAsync();
                        await Task.Delay(400);
                        await WalkthroughUiTests.SettleAsync();
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(window);
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                        await using var stream = File.Create(Path.Combine(folder, $"iphone-compare-{name}-ru-light.png"));
                        encoder.Save(stream);
                    }
                    finally
                    {
                        window.Close();
                        await page.ShutdownAsync();
                    }
                }
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });
    }
}
