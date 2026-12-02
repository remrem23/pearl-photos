using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// What the iPhone XS on iOS 18 showed that the iPhone 5c on iOS 10 didn't (T72): locked, it lists Internal Storage with
/// nothing in it; its photos are in month folders ("202409__") with no DCIM; .AAE edit files lie beside them; and after
/// Trust it came back under another device id.
/// </summary>
public sealed class IPhoneIos18Tests
{
    [Fact]
    public async Task A_locked_ios18_iphone_is_not_reported_as_having_no_photos()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = Ios18Phone();
        phone.Locked = true;
        phone.ShowsStorageOnlyWhileLocked = true;
        var (scanner, _) = phone.Pipeline();

        var scan = await scanner.ScanFirstAvailableAsync(library.Paths);

        Assert.Equal(IPhoneScanTerminationReasons.StorageShownEmpty, scan.TerminationReason);
        Assert.Equal(IPhoneMediaScanStatuses.Failed, scan.ScanStatus);
        Assert.Empty(scan.Candidates);
        Assert.Equal("Pearl can see your iPhone, but no photos or videos on it.", scan.UserMessage);
        Assert.Contains("unlock it and keep it unlocked, then scan again", scan.Warnings[0].RecommendedAction, StringComparison.Ordinal);

        // Unlocked: everything is there.
        phone.Locked = false;
        var unlocked = await scanner.ScanFirstAvailableAsync(library.Paths);
        Assert.Equal(5, unlocked.TotalFound);
    }

    [Fact]
    public async Task An_unlocked_iphone_with_no_photos_gets_the_same_honest_text()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone { MonthFolders = true };
        var (scanner, _) = phone.Pipeline();

        var scan = await scanner.ScanFirstAvailableAsync(library.Paths);

        Assert.Equal(IPhoneScanTerminationReasons.StorageShownEmpty, scan.TerminationReason);
        Assert.Contains("If it has no photos, there's nothing to import.", scan.Warnings[0].RecommendedAction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Month_folders_are_scanned_and_counted_and_the_edit_files_are_not()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = Ios18Phone();
        phone.Progress = new WpdOperationProgress();

        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        Assert.Equal(5, scan.TotalFound);
        Assert.DoesNotContain(scan.Candidates, candidate => candidate.OriginalFilename.EndsWith(".AAE", StringComparison.OrdinalIgnoreCase));
        // "Found N" during the scan ends on what the scan lists: 5, not the 6 files.
        Assert.Equal(5, phone.Progress.Snapshot().FilesFound);

        var dump = await new WpdDiagnostics(phone).DumpAsync(maxDepth: 5, limit: 0);
        var device = Assert.Single(dump.Devices);
        // Two month folders and the six files in them; DCIM isn't there at all.
        Assert.Equal(8, device.DcimObjectCount);
        Assert.Equal(5, device.MediaObjectCount);
        Assert.True(device.Opened);
    }

    [Fact]
    public async Task The_wpd_dump_says_a_partial_listing_opened_and_a_refused_open_failed()
    {
        var phone = Ios18Phone();

        var partial = Assert.Single((await new WpdDiagnostics(phone).DumpAsync(maxDepth: 5, limit: 3)).Devices);
        Assert.True(partial.Opened);
        Assert.Equal(DiagnosticEventCodes.IPhoneWpdEnumerationPartial, partial.WarningCode);

        var refused = Assert.Single((await new WpdDiagnostics(new RefusingPhone()).DumpAsync(maxDepth: 5, limit: 3)).Devices);
        Assert.False(refused.Opened);
        Assert.Equal(DiagnosticEventCodes.IPhoneWpdAccessDenied, refused.WarningCode);
    }

    [Theory]
    [InlineData("DCIM", true)]
    [InlineData("202409__", true)]
    [InlineData("201906_a", true)]
    [InlineData("201906_A", false)]
    [InlineData("201906-a", false)]
    [InlineData("100APPLE", false)]
    [InlineData("2024091__", false)]
    [InlineData("20240a__", false)]
    [InlineData("Internal Storage", false)]
    public void Photo_folders_are_dcim_and_ios_18_month_folders(string name, bool expected)
        => Assert.Equal(expected, IPhonePhotoFolders.IsPhotoFolderName(name));

    [Fact]
    public async Task The_same_iphone_under_another_device_id_imports_and_stays_already_in_the_library()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = Ios18Phone();
        var (scanner, executor) = phone.Pipeline();
        var scan = await scanner.ScanFirstAvailableAsync(library.Paths);
        var chosen = scan.Candidates.Select(candidate => candidate.CandidateId).ToArray();
        await new ImportSessionItemRepository(library.Paths).SetSelectionAsync(scan.ImportSessionId!, chosen, selected: true);

        // Trust tapped and plugged in again after the scan: another device id, the same photos (iPhone XS: ed0dcd3a0dd3
        // then 366a0767915b). It isn't taken for another iPhone: each file is checked by name and size, and copied.
        phone.ReconnectUnderAnotherId();
        var options = ImportOptions.Default with { DestinationFolderPath = library.Destination };
        var result = await executor.ExecuteAsync(library.Paths, new IPhoneImportRequest(
            scan.ImportSessionId!, chosen, options, ConfirmedDestinationFolderPath: library.Destination, ConfirmedSkipExactDuplicates: true));
        Assert.False(result.Stopped, result.StopReason);
        Assert.Equal(5, result.ImportedCount);

        // And a scan under the new id still knows them.
        var rescan = await scanner.ScanFirstAvailableAsync(library.Paths);
        Assert.Equal(5, rescan.LikelyExistingCount);
        Assert.Equal(0, rescan.NewCount);
    }

    /// <summary>Five photos and videos in two month folders, with an .AAE edit beside one.</summary>
    private static RealisticFakeIPhone Ios18Phone()
    {
        var phone = new RealisticFakeIPhone { MonthFolders = true };
        var september = new DateTimeOffset(2024, 9, 29, 14, 15, 0, TimeSpan.Zero);
        phone.Add("202409__", "IMG_5634.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 1), september);
        phone.Add("202409__", "IMG_5635.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 2), september.AddMinutes(1));
        var january = new DateTimeOffset(2025, 1, 18, 0, 56, 0, TimeSpan.Zero);
        phone.Add("202501__", "IMG_5055.JPG", RealisticFakeIPhone.Jpeg(5055), january);
        phone.Add("202501__", "IMG_5056.JPG", RealisticFakeIPhone.Jpeg(5056), january.AddSeconds(9));
        phone.Add("202501__", "NEWA3466.JPG", RealisticFakeIPhone.Jpeg(3466), january.AddMinutes(5));
        phone.Add("202501__", "BAZK4424.AAE", "<?xml version=\"1.0\"?><plist/>"u8.ToArray(), january.AddMinutes(5));
        return phone;
    }

    /// <summary>An iPhone that is listed but won't open (as a refused read-only open would).</summary>
    private sealed class RefusingPhone : IWpdPortableDeviceApi
    {
        public Task<IReadOnlyList<WpdDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<WpdDeviceInfo>>([new WpdDeviceInfo(RealisticFakeIPhone.DeviceIdA, "Apple iPhone", "Apple Inc.", "Apple iPhone")]);

        public Task<WpdObjectTraversalResult> ListObjectsAsync(string deviceId, int maxDepth, int maxItems, CancellationToken cancellationToken = default)
            => throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdAccessDenied, "Access is denied. (0x80070005)");

        public Task<long> CopyObjectToFileAsync(string deviceId, string objectId, string destinationPath, long? expectedBytes = null, CancellationToken cancellationToken = default)
            => throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdAccessDenied, "Access is denied. (0x80070005)");
    }
}
