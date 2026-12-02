using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Beta 5, Media: T140 (a stable list is probably iCloud; nothing listed right after plugging in is read again quietly),
/// T136 (what Windows sees goes to the log; «Windows не видит iPhone»), T142/T143 (the card for an iPhone connected for the
/// first time, in one place, Beta 5's answers carried over).
/// All through the pretend iPhone; settings in a temporary file.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhoneBeta5MediaTests
{
    // T140 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Two_complete_checks_with_the_same_number_make_a_stable_list_and_iCloud_is_named_only_for_someone_looking_for_more()
    {
        var stability = new IPhoneListStability();
        Assert.False(stability.NoteCompleteCheck("iphone-a", 649, 660));
        // The tester's numbers: 648–653 files of 659–662 objects, check after check.
        Assert.True(stability.NoteCompleteCheck("iphone-a", 652, 662));
        Assert.True(stability.IsStable("iphone-a"));
        Assert.False(stability.IsProbablyICloudLimited("iphone-a"));

        stability.NoteDoubt("iphone-a");
        Assert.True(stability.IsProbablyICloudLimited("iphone-a"));
        Assert.False(stability.IsStable("iphone-b"));

        // A frozen list gives numbers far apart, or says it is short: then it isn't stable.
        Assert.False(stability.NoteCompleteCheck("iphone-a", 990, 1004));
        stability.NoteCompleteCheck("iphone-a", 990, 1004);
        Assert.True(stability.IsStable("iphone-a"));
        stability.NoteShortListing("iphone-a");
        Assert.False(stability.IsStable("iphone-a"));
        Assert.False(stability.IsProbablyICloudLimited("iphone-a"));
    }

    [Fact]
    public async Task Plugged_in_again_and_the_same_list_comes_the_page_says_probably_iCloud_not_plug_in_again()
    {
        await using var fixture = await Fixture.ScannedAsync();
        var page = fixture.ViewModel;
        Assert.False(page.IsIPhoneListStable);
        Assert.False(page.IsIPhoneProbablyICloud);

        // The tester's rounds: unplug, lock, plug in again: the same list.
        await fixture.PlugInAgainAsync();
        await page.IPhoneCheckTask;
        Assert.True(page.IsIPhoneListStable);
        Assert.True(page.IsIPhoneProbablyICloud);
        Assert.False(page.IsIPhonePartialWarningVisible);
        Assert.Contains("Download and Keep Originals", page.IPhoneICloudHintText);
    }

    [Fact]
    public async Task New_photos_between_two_checks_are_not_a_stable_list()
    {
        await using var fixture = await Fixture.ScannedAsync();
        fixture.Phone.AddPhotos(200, startNumber: 50_000, folder: "202610__", from: new DateTimeOffset(2026, 10, 20, 9, 0, 0, TimeSpan.Zero));
        await fixture.PlugInAgainAsync();
        await fixture.ViewModel.IPhoneCheckTask;
        Assert.False(fixture.ViewModel.IsIPhoneListStable);
        Assert.False(fixture.ViewModel.IsIPhoneProbablyICloud);
    }

    [Fact]
    public async Task Nothing_listed_right_after_plugging_in_is_read_again_quietly_and_never_shown_as_not_all_photos()
    {
        await using var fixture = await Fixture.ScannedAsync();
        var page = fixture.ViewModel;

        // The first answer after plugging in shows no photo folder (status Partial, 0 objects).
        fixture.Phone.EmptyListings = 1;
        await fixture.PlugInAgainAsync();
        await page.IPhoneCheckTask;

        Assert.Equal(0, fixture.Phone.EmptyListings);
        Assert.False(page.IsIPhoneCheckUnfinished);
        Assert.False(page.IsIPhoneScanPartial);
        Assert.False(page.IsIPhonePartialWarningVisible);
        Assert.Equal(IPhoneMediaScanStatuses.Completed, page.IPhoneScanResultStatus);
        Assert.Equal(1000, page.IPhoneMediaCandidates.Count);
    }

    [Fact]
    public async Task A_really_locked_iPhone_is_still_asked_to_be_unlocked_and_its_list_stays_whole()
    {
        await using var fixture = await Fixture.ScannedAsync();
        var page = fixture.ViewModel;
        fixture.Phone.EmptyListings = 100;
        await fixture.PlugInAgainAsync();
        await page.IPhoneCheckTask;

        // After the quiet reads, the usual wait for an unlock; the saved list isn't marked "not all photos".
        Assert.True(page.IsIPhoneCheckUnfinished);
        Assert.False(page.IsIPhoneScanPartial);
        Assert.Equal(1000, page.IPhoneMediaCandidates.Count);
        Assert.True(fixture.Phone.EmptyListings <= 100 - (LibraryShellViewModel.IPhoneEmptyAnswersAllowed + 1));
    }

    [Fact]
    public void Only_an_answer_that_listed_nothing_is_read_again_quietly()
    {
        IPhoneMediaScanResult Result(string status, int objects, string termination)
            => new(
                ScanId: "s",
                Device: null,
                StartedAtUtc: DateTimeOffset.UtcNow,
                FinishedAtUtc: DateTimeOffset.UtcNow,
                Candidates: [],
                Warnings: [],
                UserMessage: "",
                BackendName: "WPD",
                ScanStatus: status,
                IsFreshScan: true,
                ObjectsVisited: objects,
                TerminationReason: termination);

        Assert.True(LibraryShellViewModel.IsNothingListedYet(Result(IPhoneMediaScanStatuses.Partial, 0, IPhoneScanTerminationReasons.AccessDenied)));
        Assert.True(LibraryShellViewModel.IsNothingListedYet(Result(IPhoneMediaScanStatuses.Partial, 0, IPhoneScanTerminationReasons.TimedOut)));
        Assert.False(LibraryShellViewModel.IsNothingListedYet(Result(IPhoneMediaScanStatuses.Partial, 0, IPhoneScanTerminationReasons.ListedPartly)));
        Assert.False(LibraryShellViewModel.IsNothingListedYet(Result(IPhoneMediaScanStatuses.Partial, 0, IPhoneScanTerminationReasons.DeviceDisconnected)));
        Assert.False(LibraryShellViewModel.IsNothingListedYet(Result(IPhoneMediaScanStatuses.Partial, 660, IPhoneScanTerminationReasons.TimedOut)));
        Assert.False(LibraryShellViewModel.IsNothingListedYet(Result(IPhoneMediaScanStatuses.Completed, 0, IPhoneScanTerminationReasons.Exhausted)));
        Assert.False(LibraryShellViewModel.IsNothingListedYet(Result(IPhoneMediaScanStatuses.Partial, 0, IPhoneScanTerminationReasons.AccessDenied) with { BackendName = "Saved", IsFreshScan = false }));
    }

    // T136 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_log_says_what_Windows_sees_and_never_the_name_the_owner_gave_the_iPhone()
    {
        var phone = RealisticFakeIPhone.WithPhotos(3);
        phone.FriendlyName = "Anna's iPhone";
        var usb = new PretendUsb
        {
            Devices = [new SurveyedDevice("Apple Mobile Device USB Composite Device", "Apple, Inc.", null, 0), new SurveyedDevice("Apple iPhone", "Apple Inc.", null, 0)],
            DriverInstalled = true
        };
        var seen = await new WindowsDeviceSurveyor(phone, usb).SurveyAsync();
        Assert.Equal(WindowsIPhoneVisibility.Seen, seen.Visibility);
        var line = seen.ToLogLine("iPhone page");
        Assert.Contains("WPD devices 1 (iPhone (own name) / Apple Inc.)", line);
        Assert.Contains("Apple USB devices 2", line);
        Assert.Contains("driver installed", line);
        Assert.DoesNotContain("Anna", line);

        // The tester's computer: the iPhone on USB, Windows shows no portable device, no driver for it.
        phone.Connected = false;
        usb.Devices = [new SurveyedDevice("Apple iPhone", "Apple Inc.", null, 28)];
        usb.DriverInstalled = false;
        var notSeen = await new WindowsDeviceSurveyor(phone, usb).SurveyAsync();
        Assert.Equal(WindowsIPhoneVisibility.OnUsbOnly, notSeen.Visibility);
        Assert.True(notSeen.AppleDeviceHasDriverProblem);
        Assert.Contains("WPD devices 0", notSeen.ToLogLine("check"));
        Assert.Contains("problem 28", notSeen.ToLogLine("check"));
        Assert.Contains("NOT installed", notSeen.ToLogLine("check"));

        usb.Devices = [];
        Assert.Equal(WindowsIPhoneVisibility.NotOnUsb, (await new WindowsDeviceSurveyor(phone, usb).SurveyAsync()).Visibility);
    }

    [Theory]
    [InlineData("Apple iPhone", "Apple iPhone")]
    [InlineData("iPhone", "iPhone")]
    [InlineData("Anna's iPhone", "iPhone (own name)")]
    [InlineData("iPhone Ивана", "iPhone (own name)")]
    [InlineData("Apple Mobile Device USB Composite Device", "Apple Mobile Device USB Composite Device")]
    [InlineData("Ivan’s Galaxy S20", "(own name)")]
    [InlineData("", "(no name)")]
    public void A_device_name_in_the_log_keeps_products_and_drops_owners(string name, string logged)
        => Assert.Equal(logged, WindowsDeviceSurvey.SafeName(name));

    [Fact]
    public async Task Windows_not_showing_an_iPhone_on_USB_is_a_flag_for_the_page_and_goes_when_it_shows_it()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 1);
        phone.Connected = false;
        var usb = new PretendUsb { Devices = [new SurveyedDevice("Apple iPhone", "Apple Inc.", null, 28)], DriverInstalled = false };
        await using var fixture = await Fixture.OpenAsync(library, phone, usb: usb);
        var page = fixture.ViewModel;

        await page.RefreshIPhoneDevicesAsync();
        Assert.False(page.HasIPhoneDevices);
        Assert.True(page.IsIPhoneNotSeenByWindows);
        Assert.True(page.IsAppleDriverMissing);
        Assert.Equal(WindowsIPhoneVisibility.OnUsbOnly, page.WindowsDeviceSurvey!.Visibility);

        // Nothing on USB: not "Windows doesn't see it" (it isn't plugged in); Apple's driver not installed is only logged.
        usb.Devices = [];
        await page.RefreshIPhoneDevicesAsync();
        Assert.False(page.IsIPhoneNotSeenByWindows);
        Assert.False(page.IsAppleDriverMissing);
        Assert.False(page.WindowsDeviceSurvey!.AppleDriverInstalled);

        // Apple Devices installed, unlocked and trusted: Windows shows it, nothing to say.
        phone.Connected = true;
        usb.Devices = [new SurveyedDevice("Apple iPhone", "Apple Inc.", null, 0)];
        usb.DriverInstalled = true;
        await page.RefreshIPhoneDevicesAsync();
        Assert.True(page.HasIPhoneDevices);
        Assert.False(page.IsIPhoneNotSeenByWindows);
        Assert.False(page.IsAppleDriverMissing);
    }

    // T142, one place since T143 ------------------------------------------------------------------------------------

    private static string KeyOf(string rawDeviceId) => $"iphone-{WindowsIPhoneDeviceDetector.ComputeStableHash(rawDeviceId)[..12]}";

    [Fact]
    public async Task A_new_iPhone_gets_the_first_card_before_its_first_scan_and_a_known_one_does_not()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 1);
        var settings = TemporarySettings();
        await using (var first = await Fixture.OpenAsync(library, phone, settings))
        {
            await first.ViewModel.RefreshIPhoneDevicesAsync();
            Assert.True(first.ViewModel.IsIPhoneFirstTipsVisible);

            // Done without "Don't show again": the card goes, the scan runs, nothing is kept in the settings...
            first.ViewModel.IPhoneFirstTipsDoneCommand.Execute(null);
            Assert.False(first.ViewModel.IsIPhoneFirstTipsVisible);
            await WaitUntilAsync(() => !first.ViewModel.IsIPhoneScanInProgress && first.ViewModel.IPhoneMediaCandidates.Count == 1000);
            await first.ViewModel.IPhoneCheckTask;
        }

        Assert.Empty((await settings.LoadAsync()).IPhoneFirstTipsDismissed);

        // ...and the iPhone is known to this library now: no card next time.
        await using var again = await Fixture.OpenAsync(library, phone, settings);
        await again.ViewModel.RefreshIPhoneDevicesAsync();
        Assert.True(again.ViewModel.HasIPhoneDevices);
        Assert.False(again.ViewModel.IsIPhoneFirstTipsVisible);
    }

    [Theory]
    [InlineData("skip")]
    [InlineData("done, don't show again")]
    public async Task The_answer_is_kept_by_the_iPhone_s_key_the_card_comes_back_from_the_help_and_another_iPhone_still_gets_it(string answer)
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 1);
        phone.Locked = true;
        var settings = TemporarySettings();
        await using (var first = await Fixture.OpenAsync(library, phone, settings))
        {
            await first.ViewModel.RefreshIPhoneDevicesAsync();
            Assert.True(first.ViewModel.IsIPhoneFirstTipsVisible);
            if (answer == "skip")
            {
                first.ViewModel.IPhoneFirstTipsSkipCommand.Execute(null);
            }
            else
            {
                // Locked: the scan reads nothing, so only the answer keeps the card away.
                first.ViewModel.IPhoneFirstTipsDontShow = true;
                first.ViewModel.IPhoneFirstTipsDoneCommand.Execute(null);
                await WaitUntilAsync(() => !first.ViewModel.IsIPhoneScanInProgress);
            }

            Assert.False(first.ViewModel.IsIPhoneFirstTipsVisible);
            await first.ViewModel.SettingsSave;
        }

        Assert.Equal([KeyOf(RealisticFakeIPhone.DeviceIdA)], (await settings.LoadAsync()).IPhoneFirstTipsDismissed);
        phone.Locked = false;
        await using (var again = await Fixture.OpenAsync(library, phone, settings))
        {
            await again.ViewModel.RefreshIPhoneDevicesAsync();
            Assert.True(again.ViewModel.HasIPhoneDevices);
            Assert.False(again.ViewModel.IsIPhoneFirstTipsVisible);

            // From "Not every photo?" (T141) the card comes back on request.
            again.ViewModel.ShowIPhoneFirstTipsCommand.Execute(null);
            Assert.True(again.ViewModel.IsIPhoneFirstTipsVisible);
        }

        phone.SwapForAnotherIPhone();
        await using var other = await Fixture.OpenAsync(library, phone, settings);
        await other.ViewModel.RefreshIPhoneDevicesAsync();
        Assert.True(other.ViewModel.IsIPhoneFirstTipsVisible);
    }

    [Fact]
    public async Task Beta_5_answers_from_the_second_store_are_carried_over_and_an_older_copy_never_drops_them()
    {
        var settings = TemporarySettings();
        Directory.CreateDirectory(Path.GetDirectoryName(settings.SettingsFilePath)!);
        var answered = KeyOf(RealisticFakeIPhone.DeviceIdA);
        var skipped = KeyOf(RealisticFakeIPhone.DeviceIdB);
        // As Beta 5 wrote it: both stores, one iPhone in each.
        await File.WriteAllTextAsync(settings.SettingsFilePath, $$"""
            {
              "onboarding_completed": true,
              "iphone_first_tips_dismissed": ["{{skipped}}"],
              "iphone_first_import_answers": { "{{answered}}": "never" }
            }
            """);

        var read = await settings.LoadAsync();
        Assert.Equal([skipped, answered], read.IPhoneFirstTipsDismissed);
        Assert.Null(read.IPhoneFirstImportAnswers);

        // Saved once: one store in the file; an older copy (without either key) saved later keeps both.
        await settings.SaveAsync(read);
        var text = await File.ReadAllTextAsync(settings.SettingsFilePath);
        Assert.DoesNotContain("iphone_first_import_answers", text);
        await settings.SaveAsync(AppSettings.CreateDefault());
        Assert.Equal([skipped, answered], (await settings.LoadAsync()).IPhoneFirstTipsDismissed);

        // And the page goes by it: the iPhone answered in Beta 5's second store gets no card.
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        await using var fixture = await Fixture.OpenAsync(library, IPhoneFastRescanTests.CameraRoll(months: 1), settings);
        await fixture.ViewModel.RefreshIPhoneDevicesAsync();
        Assert.True(fixture.ViewModel.HasIPhoneDevices);
        Assert.False(fixture.ViewModel.IsIPhoneFirstTipsVisible);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(20);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------

    private static AppSettingsService TemporarySettings()
        => new(Path.Combine(Path.GetTempPath(), $"pearl-t142-{Guid.NewGuid():N}", "settings.json"));

    internal sealed class PretendUsb : IWindowsUsbDeviceList
    {
        public IReadOnlyList<SurveyedDevice> Devices { get; set; } = [];

        public bool? DriverInstalled { get; set; }

        public IReadOnlyList<SurveyedDevice> ListAppleUsbDevices(CancellationToken cancellationToken = default) => Devices;

        public bool? IsAppleDriverInstalled() => DriverInstalled;
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private IPhoneCampaignStageATests.TestLibrary? owned;

        private Fixture(RealisticFakeIPhone phone, LibraryShellViewModel viewModel)
        {
            Phone = phone;
            ViewModel = viewModel;
        }

        public RealisticFakeIPhone Phone { get; }

        public LibraryShellViewModel ViewModel { get; }

        public static async Task<Fixture> OpenAsync(
            IPhoneCampaignStageATests.TestLibrary library,
            RealisticFakeIPhone phone,
            IAppSettingsService? settings = null,
            PretendUsb? usb = null)
        {
            var (scanner, executor) = phone.Pipeline(new IPhoneRememberingScanner(phone));
            var coordinator = new DesktopLibraryCoordinator(
                iphoneDeviceDetector: new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(phone)),
                iphoneMediaScanner: scanner,
                iphoneImportExecutor: executor,
                windowsDeviceSurveyor: new WindowsDeviceSurveyor(phone, usb ?? new PretendUsb { DriverInstalled = true }));
            var viewModel = new LibraryShellViewModel(
                coordinator: coordinator,
                confirmationService: new Yes(),
                appSettingsService: settings ?? TemporarySettings())
            {
                IPhonePresenceInterval = TimeSpan.Zero,
                IPhoneLockedRetry = TimeSpan.Zero,
                IPhoneEmptyAnswerPause = TimeSpan.Zero
            };
            await viewModel.OpenLibraryAsync(library.Paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
            return new Fixture(phone, viewModel);
        }

        /// <summary>A known iPhone (one month, 1,000 files) read once, its check finished.</summary>
        public static async Task<Fixture> ScannedAsync()
        {
            var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
            var fixture = await OpenAsync(library, IPhoneFastRescanTests.CameraRoll(months: 1));
            fixture.owned = library;
            await fixture.ViewModel.RefreshIPhoneDevicesAsync();
            await fixture.ViewModel.ScanIPhoneAsync();
            await fixture.ViewModel.IPhoneCheckTask;
            Assert.False(fixture.ViewModel.IsIPhoneCheckUnfinished);
            Assert.Equal(1000, fixture.ViewModel.IPhoneMediaCandidates.Count);
            return fixture;
        }

        /// <summary>The cable out and in: the saved list at once, and the check starts.</summary>
        public async Task PlugInAgainAsync()
        {
            Phone.Connected = false;
            await ViewModel.CheckIPhoneConnectionAsync();
            Phone.Connected = true;
            Phone.Reconnect();
            await ViewModel.CheckIPhoneConnectionAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await ViewModel.ShutdownAsync();
            if (owned is not null)
            {
                await owned.DisposeAsync();
            }
        }
    }

    private sealed class Yes : IUserConfirmationService
    {
        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null) => true;
    }
}
