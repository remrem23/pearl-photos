using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T58 stage A: what the real iPhones showed (B0 on an iPhone 5c / iOS 10, RC1 on a large iPhone), proven on the
/// realistic fake iPhone through the real scanner, planner, transfer service and executor.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhoneCampaignStageATests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_first_scan_into_an_empty_library_plans_every_item_new_with_or_without_device_dates(bool reportsDates)
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(12);
        phone.ReportsDates = reportsDates;

        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        // On main every item was Unknown on a real iPhone (B0: 166 of 166), so New was 0 and "All new" chose nothing.
        Assert.Equal(12, scan.TotalFound);
        Assert.Equal(12, scan.NewCount);
        Assert.Equal(0, scan.UnknownCount);
        Assert.All(scan.Candidates, candidate => Assert.Equal(reportsDates, candidate.CreatedAtUtc is not null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_next_scan_shows_what_was_imported_as_in_library_and_only_new_photos_as_new(bool reportsDates)
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(5);
        phone.ReportsDates = reportsDates;
        var (_, first) = await phone.ScanAndImportAsync(library.Paths, library.Destination);
        Assert.Equal(5, first.ImportedCount);

        // A week later: three new photos on the phone.
        phone.AddPhotos(3, startNumber: 6);
        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        Assert.Equal(8, scan.TotalFound);
        Assert.Equal(["IMG_0006.JPG", "IMG_0007.JPG", "IMG_0008.JPG"], scan.Candidates.Where(candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.New).Select(candidate => candidate.OriginalFilename).Order());
        Assert.Equal(5, scan.LikelyExistingCount);
        Assert.Equal(0, scan.UnknownCount);
    }

    [Fact]
    public async Task Importing_everything_again_copies_only_the_new_photos()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(5);
        await phone.ScanAndImportAsync(library.Paths, library.Destination);
        phone.AddPhotos(2, startNumber: 6);
        phone.Read.Clear();

        // "All": the five imported before are chosen too; they are skipped without being read from the phone again.
        var (_, again) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.Equal(2, again.ImportedCount);
        Assert.Equal(5, again.SkippedDuplicates);
        Assert.Equal(["IMG_0006.JPG", "IMG_0007.JPG"], phone.Read);
        Assert.Equal(7, Directory.EnumerateFiles(library.Destination).Count());
    }

    [Fact]
    public async Task An_item_imported_before_whose_photo_was_deleted_is_offered_as_new_again()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(2);
        var (_, first) = await phone.ScanAndImportAsync(library.Paths, library.Destination);
        var removed = first.ImportedAssetIds[0];
        await new TrashService().MoveToTrashAsync(library.Paths, removed);

        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        Assert.Equal(1, scan.NewCount);
        Assert.Equal(1, scan.LikelyExistingCount);
    }

    [Fact]
    public async Task A_file_without_dates_is_unsure_only_when_the_library_already_has_one_of_that_name()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(2);
        await phone.ScanAndImportAsync(library.Paths, library.Destination, candidate => candidate.OriginalFilename == "IMG_0001.JPG");

        // The phone stops giving dates: IMG_0001 has a namesake in the library that a date would have told apart.
        phone.ReportsDates = false;
        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        Assert.Equal(IPhoneMediaPlanningStatus.Unknown, scan.Candidates.Single(candidate => candidate.OriginalFilename == "IMG_0001.JPG").PlanningStatus);
        Assert.Equal(IPhoneMediaPlanningStatus.New, scan.Candidates.Single(candidate => candidate.OriginalFilename == "IMG_0002.JPG").PlanningStatus);
    }

    [Fact]
    public async Task Photos_converted_while_copying_are_imported_whole_and_not_duplicated_next_time()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(4).ConvertWhileCopying();

        // Transfer: Automatic. The phone reports the original's size and delivers another (whole) JPEG.
        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.Equal(4, result.ImportedCount);
        Assert.Equal(0, result.FailedCount);
        foreach (var item in phone.Items)
        {
            var imported = await File.ReadAllBytesAsync(Path.Combine(library.Destination, item.Name));
            Assert.Equal(item.Converted, imported);
            Assert.NotEqual(item.ReportedSize, imported.LongLength);
        }

        // The conversion gives other bytes on every copy; the second import recognises the items without copying.
        phone.ConvertWhileCopying();
        phone.Read.Clear();
        var (scan, again) = await phone.ScanAndImportAsync(library.Paths, library.Destination);
        Assert.Equal(4, scan.LikelyExistingCount);
        Assert.Equal(0, again.ImportedCount);
        Assert.Equal(4, again.SkippedDuplicates);
        Assert.Empty(phone.Read);
        Assert.Equal(4, Directory.EnumerateFiles(library.Destination).Count());
    }

    [Fact]
    public async Task A_copy_that_ended_early_is_not_added_and_says_why()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(2);
        var whole = phone.Items[0].Bytes;
        phone.Add("100APPLE", "IMG_0099.JPG", whole, new DateTimeOffset(2024, 5, 2, 9, 0, 0, TimeSpan.Zero), converted: whole[..(whole.Length / 2)]);

        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.Equal(2, result.ImportedCount);
        var failed = Assert.Single(result.ItemResults!, item => item.Status == IPhoneImportItemStatus.Failed);
        Assert.Equal("IMG_0099.JPG", failed.OriginalFilename);
        Assert.Equal(IPhoneImportErrorCodes.StagedFileSizeMismatch, failed.ErrorCode);
        Assert.Contains("ended early", failed.ErrorMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(library.Destination, "IMG_0099.JPG")));
        Assert.Empty(Directory.EnumerateFiles(library.Paths.Staging, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_file_is_judged_whole_by_its_own_structure()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"pearl-integrity-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            string Write(string name, byte[] bytes)
            {
                var path = Path.Combine(folder, name);
                File.WriteAllBytes(path, bytes);
                return path;
            }

            static byte[] Box(string type, int bodyLength)
            {
                var box = new byte[8 + bodyLength];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
                System.Text.Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
                return box;
            }

            var jpeg = RealisticFakeIPhone.Jpeg(1);
            Assert.True(StagedMediaIntegrity.LooksComplete(Write("whole.jpg", jpeg)));
            Assert.False(StagedMediaIntegrity.LooksComplete(Write("cut.jpg", jpeg[..(jpeg.Length - 40)])));

            byte[] movie = [.. Box("ftyp", 12), .. Box("mdat", 300), .. Box("moov", 40)];
            Assert.True(StagedMediaIntegrity.LooksComplete(Write("whole.mov", movie)));
            Assert.False(StagedMediaIntegrity.LooksComplete(Write("cut.mov", movie[..(movie.Length - 10)])));

            Assert.False(StagedMediaIntegrity.LooksComplete(Write("unknown.bin", new byte[64])));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Pulling_the_cable_stops_the_import_once_and_the_rest_wait_for_a_reconnect()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(6);
        phone.DisconnectAfterCopies = 2;

        var (scan, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        // The third item finds no iPhone; nothing after it is tried and nothing is counted as failed.
        Assert.True(result.Stopped);
        Assert.Equal(IPhoneImportStopReasons.DeviceDisconnected, result.StopReason);
        Assert.Equal(2, result.ImportedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(4, result.NotStartedCount);
        Assert.Equal(["IMG_0001.JPG", "IMG_0002.JPG"], phone.Read);
        Assert.Empty(Directory.EnumerateFiles(library.Paths.Staging, "*", SearchOption.AllDirectories));
        var items = await new ImportSessionItemRepository(library.Paths).ListBySessionIdAsync(scan.ImportSessionId!);
        Assert.Equal(4, items.Count(item => item.Status == ImportItemStatus.Pending));
        Assert.DoesNotContain(items, item => item.Status == ImportItemStatus.Failed);

        // Reconnected: the next scan shows the two as in the library and imports only the other four.
        phone.Connected = true;
        phone.DisconnectAfterCopies = null;
        phone.Read.Clear();
        var (rescan, rest) = await phone.ScanAndImportAsync(library.Paths, library.Destination, candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.New);
        Assert.Equal(2, rescan.LikelyExistingCount);
        Assert.Equal(4, rescan.NewCount);
        Assert.Equal(4, rest.ImportedCount);
        Assert.False(rest.Stopped);
        Assert.Null(rest.StopReason);
        Assert.Equal(["IMG_0003.JPG", "IMG_0004.JPG", "IMG_0005.JPG", "IMG_0006.JPG"], phone.Read);
        Assert.Equal(6, Directory.EnumerateFiles(library.Destination).Count());
    }

    [Fact]
    public async Task A_phone_that_locks_mid_import_stops_it_as_locked()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(5);
        phone.LockAfterCopies = 3;

        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.True(result.Stopped);
        Assert.Equal(IPhoneImportStopReasons.DeviceLocked, result.StopReason);
        Assert.Equal(3, result.ImportedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(2, result.NotStartedCount);
    }

    [Fact]
    public async Task A_device_that_stops_functioning_stops_the_import_instead_of_failing_every_item()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(40);

        // 0x8007001F "A device attached to the system is not functioning", as WpdPortableDeviceApi now maps it.
        phone.FailReadsFrom = (4, DiagnosticEventCodes.IPhoneWpdDeviceDisconnected);

        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.Equal(IPhoneImportStopReasons.DeviceDisconnected, result.StopReason);
        Assert.Equal(3, result.ImportedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(37, result.NotStartedCount);
        Assert.Equal(3, phone.Read.Count);
    }

    [Fact]
    public async Task One_unreadable_item_is_a_failure_of_that_item_not_a_lost_iphone()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(3);
        phone.Add("100APPLE", "IMG_0004.JPG", RealisticFakeIPhone.Jpeg(4), new DateTimeOffset(2024, 5, 1, 10, 4, 0, TimeSpan.Zero), iCloudOnly: true);
        phone.AddPhotos(1, startNumber: 5);

        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.False(result.Stopped);
        Assert.Null(result.StopReason);
        Assert.Equal(4, result.ImportedCount);
        Assert.Equal(1, result.FailedCount);
    }

    [Theory]
    [InlineData(IPhoneImportErrorCodes.DeviceDisconnected, IPhoneImportStopReasons.DeviceDisconnected)]
    [InlineData(IPhoneImportErrorCodes.DeviceNotConnected, IPhoneImportStopReasons.DeviceDisconnected)]
    [InlineData(IPhoneImportErrorCodes.TransferInterrupted, IPhoneImportStopReasons.DeviceDisconnected)]
    [InlineData(IPhoneImportErrorCodes.AccessDenied, IPhoneImportStopReasons.DeviceLocked)]
    [InlineData(IPhoneImportErrorCodes.DeviceLocked, IPhoneImportStopReasons.DeviceLocked)]
    [InlineData(IPhoneImportErrorCodes.DeviceNotTrusted, IPhoneImportStopReasons.DeviceLocked)]
    [InlineData(IPhoneImportErrorCodes.CopyFailed, null)]
    [InlineData(IPhoneImportErrorCodes.StagedFileSizeMismatch, null)]
    public void Only_errors_about_the_iphone_itself_stop_the_import(string errorCode, string? stopReason)
        => Assert.Equal(stopReason, IPhoneImportExecutor.DeviceLossReason(errorCode));

    [Fact]
    public async Task A_helper_that_hears_nothing_from_the_iphone_is_ended_and_says_what_was_imported()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            // One item done, then a read that never returns (no progress, no heartbeat).
            var runner = new SilentHelperRunner(beatFor: TimeSpan.Zero);
            var service = new IPhoneWpdHelperProcessService(CreateFakeCli(root), runner, importStallTimeout: TimeSpan.FromMilliseconds(600));
            var started = DateTime.UtcNow;

            var result = await service.ImportAsync(root, "session-1", ["a", "b", "c"], ImportOptions.Default with { DestinationFolderPath = root }, runControl: new IPhoneImportRunControl());

            Assert.True(runner.WasCancelled);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
            var report = result.ImportReport!;
            Assert.True(report.Stopped);
            Assert.Equal(IPhoneImportStopReasons.DeviceNotResponding, report.StopReason);
            Assert.Equal(1, report.ImportedCount);
            Assert.Equal(2, report.NotStartedCount);
            Assert.False(File.Exists(runner.Request!.ProgressFilePath));
            Assert.False(File.Exists(IPhoneImportProgressFile.HeartbeatPath(runner.Request.ProgressFilePath!)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task A_slow_import_that_is_still_reading_is_never_cut_off_by_the_clock()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            // A long video: no item finishes for longer than the stall limit, but the helper's heartbeat keeps moving.
            var runner = new SilentHelperRunner(beatFor: TimeSpan.FromSeconds(2));
            var service = new IPhoneWpdHelperProcessService(CreateFakeCli(root), runner, importStallTimeout: TimeSpan.FromMilliseconds(600));

            var result = await service.ImportAsync(root, "session-1", ["a", "b", "c"], ImportOptions.Default with { DestinationFolderPath = root }, runControl: new IPhoneImportRunControl());

            Assert.False(runner.WasCancelled);
            Assert.False(result.ImportReport!.Stopped);
            Assert.Equal(3, result.ImportReport.ImportedCount);

            // No two-hour cap (RC1: a large camera roll); only a far safety net.
            Assert.True(runner.Request!.TimeoutSeconds >= TimeSpan.FromHours(24).TotalSeconds);
            Assert.True(runner.Timeout >= TimeSpan.FromHours(24));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task An_import_without_progress_keeps_its_time_limit()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var runner = new SilentHelperRunner(beatFor: TimeSpan.Zero, answerAtOnce: true);
            var service = new IPhoneWpdHelperProcessService(CreateFakeCli(root), runner);

            await service.ImportAsync(root, "session-1", ["a"], ImportOptions.Default with { DestinationFolderPath = root });

            Assert.Equal(7200, runner.Request!.TimeoutSeconds);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task A_photo_without_a_capture_date_is_placed_by_the_iphone_date_not_today()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(2);

        // The fake's JPEGs carry no EXIF date, like screenshots and saved images.
        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.Equal(2, result.ImportedCount);
        foreach (var item in phone.Items)
        {
            var path = Path.Combine(library.Destination, item.Name);
            Assert.Equal(item.Created.UtcDateTime, File.GetLastWriteTimeUtc(path));
            Assert.Equal(item.Created.UtcDateTime, File.GetCreationTimeUtc(path));
        }

        var assets = await Task.WhenAll(result.ImportedAssetIds.Select(id => new AssetRepository(library.Paths).GetByIdAsync(id)));
        Assert.Equal(phone.Items.Select(item => item.Created).Order(), assets.Select(asset => asset!.ModifiedAtUtc!.Value).Order());
        Assert.Equal(phone.Items.Select(item => item.Created).Order(), await DisplayDatesAsync(library.Paths));
    }

    [Fact]
    public async Task Without_iphone_dates_the_import_date_is_the_only_one_left()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(1);
        phone.ReportsDates = false;
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        var asset = await new AssetRepository(library.Paths).GetByIdAsync(result.ImportedAssetIds.Single());
        Assert.Null(asset!.ModifiedAtUtc);
        Assert.True(Assert.Single(await DisplayDatesAsync(library.Paths)) >= before);
    }

    [Fact]
    public async Task An_import_that_cannot_fit_is_refused_before_anything_is_copied()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(5);
        phone.FreeBytes = IPhoneImportGate.SpaceMarginBytes + 100;

        var refused = await Assert.ThrowsAsync<IPhoneImportGateException>(() => phone.ScanAndImportAsync(library.Paths, library.Destination));

        Assert.StartsWith("Not enough free space for this import on ", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Nothing was copied.", refused.Message, StringComparison.Ordinal);
        Assert.Empty(phone.Read);
        Assert.Empty(Directory.EnumerateFiles(library.Destination));
        Assert.Equal(0, await new AssetRepository(library.Paths).CountAsync());
    }

    [Fact]
    public async Task Items_already_in_the_library_are_not_counted_against_free_space()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(5);
        await phone.ScanAndImportAsync(library.Paths, library.Destination);
        phone.AddPhotos(1, startNumber: 6);
        var newSize = phone.Items[^1].ReportedSize;

        // Room for the one new photo (and the margin), not for all six that "All" chooses.
        phone.FreeBytes = IPhoneImportGate.SpaceMarginBytes + newSize + newSize / 20 + 1;
        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.Equal(1, result.ImportedCount);
        Assert.Equal(5, result.SkippedDuplicates);
    }

    [Fact]
    public async Task A_heic_counts_double_because_it_may_arrive_as_a_larger_jpeg()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone();
        var heic = phone.Add("100APPLE", "IMG_0001.HEIC", RealisticFakeIPhone.Jpeg(1), new DateTimeOffset(2024, 5, 1, 10, 0, 0, TimeSpan.Zero));
        var size = heic.ReportedSize;
        phone.FreeBytes = IPhoneImportGate.SpaceMarginBytes + size + size / 20 + 1;

        await Assert.ThrowsAsync<IPhoneImportGateException>(() => phone.ScanAndImportAsync(library.Paths, library.Destination));

        phone.FreeBytes = IPhoneImportGate.SpaceMarginBytes + 2 * size + 2 * size / 20 + 1;
        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);
        Assert.Equal(1, result.ImportedCount);
    }

    [Fact]
    public async Task A_locked_or_untrusted_iphone_is_reported_as_such_not_as_an_empty_one()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(3);
        phone.Locked = true;

        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        // Before T58: "Completed", 0 found, "no DCIM or media objects were found", and the device still "Connected".
        Assert.Equal(IPhoneMediaScanStatuses.Failed, scan.ScanStatus);
        Assert.Equal(IPhoneScanTerminationReasons.AccessDenied, scan.TerminationReason);
        Assert.Equal(IPhoneDeviceAccessStatus.Locked, scan.Device!.AccessStatus);
        Assert.Contains("locked or hasn't trusted this computer", scan.UserMessage, StringComparison.Ordinal);
        Assert.Contains("tap Trust", scan.Warnings.Single().RecommendedAction, StringComparison.Ordinal);
        Assert.Empty(scan.Candidates);
    }

    [Fact]
    public async Task An_unlocked_iphone_without_photos_is_not_mistaken_for_a_locked_one()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone();

        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        Assert.NotEqual(IPhoneScanTerminationReasons.AccessDenied, scan.TerminationReason);
        Assert.NotEqual(IPhoneDeviceAccessStatus.Locked, scan.Device!.AccessStatus);
        Assert.Equal(0, scan.TotalFound);
    }

    [Fact]
    public async Task Another_iphone_plugged_in_after_the_scan_is_not_read()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(4);
        var (scanner, executor) = phone.Pipeline();
        var scan = await scanner.ScanFirstAvailableAsync(library.Paths);
        var chosen = scan.Candidates.Select(candidate => candidate.CandidateId).ToArray();
        await new ImportSessionItemRepository(library.Paths).SetSelectionAsync(scan.ImportSessionId!, chosen, selected: true);

        // Between the scan and Import, the first iPhone is unplugged and another one plugged in.
        phone.SwapForAnotherIPhone();
        var options = ImportOptions.Default with { DestinationFolderPath = library.Destination };
        var result = await executor.ExecuteAsync(library.Paths, new IPhoneImportRequest(
            scan.ImportSessionId!, chosen, options, ConfirmedDestinationFolderPath: library.Destination, ConfirmedSkipExactDuplicates: true));

        Assert.True(result.Stopped);
        Assert.Equal(IPhoneImportStopReasons.DeviceChanged, result.StopReason);
        Assert.Equal(0, result.ImportedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(4, result.NotStartedCount);
        Assert.Empty(phone.Read);
        Assert.Empty(Directory.EnumerateFiles(library.Destination));
    }

    [Fact]
    public async Task The_same_iphone_under_a_new_device_id_is_still_read_once_its_files_match()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(3);
        var (scanner, executor) = phone.Pipeline();
        var scan = await scanner.ScanFirstAvailableAsync(library.Paths);
        var chosen = scan.Candidates.Select(candidate => candidate.CandidateId).ToArray();
        await new ImportSessionItemRepository(library.Paths).SetSelectionAsync(scan.ImportSessionId!, chosen, selected: true);

        // Windows names the same iPhone differently (another driver path): its objects are still the scanned files.
        phone.DeviceId = RealisticFakeIPhone.DeviceIdB;
        var options = ImportOptions.Default with { DestinationFolderPath = library.Destination };
        var result = await executor.ExecuteAsync(library.Paths, new IPhoneImportRequest(
            scan.ImportSessionId!, chosen, options, ConfirmedDestinationFolderPath: library.Destination, ConfirmedSkipExactDuplicates: true));

        Assert.False(result.Stopped);
        Assert.Equal(3, result.ImportedCount);
    }

    [Fact]
    public async Task Photos_with_the_same_name_in_100APPLE_and_101APPLE_are_both_imported_and_both_known_next_time()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone();
        phone.Add("100APPLE", "IMG_0001.JPG", RealisticFakeIPhone.Jpeg(1), new DateTimeOffset(2019, 3, 1, 9, 0, 0, TimeSpan.Zero));
        phone.Add("101APPLE", "IMG_0001.JPG", RealisticFakeIPhone.Jpeg(2), new DateTimeOffset(2021, 7, 9, 18, 30, 0, TimeSpan.Zero));

        var (_, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.Equal(2, result.ImportedCount);
        Assert.Equal(2, Directory.EnumerateFiles(library.Destination).Count());
        var again = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);
        Assert.Equal(2, again.LikelyExistingCount);
        Assert.Equal(0, again.NewCount);
    }

    [Fact]
    public async Task Edit_files_and_iCloud_only_items_are_shown_but_do_not_spoil_the_import()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(2);
        phone.Add("100APPLE", "IMG_0001.AAE", "<plist/>"u8.ToArray(), new DateTimeOffset(2024, 5, 1, 10, 1, 30, TimeSpan.Zero));
        phone.Add("100APPLE", "IMG_0010.JPG", RealisticFakeIPhone.Jpeg(10), new DateTimeOffset(2024, 5, 1, 10, 10, 0, TimeSpan.Zero), iCloudOnly: true);

        var (scan, result) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        Assert.Equal(IPhoneMediaPlanningStatus.Unsupported, scan.Candidates.Single(candidate => candidate.OriginalFilename == "IMG_0001.AAE").PlanningStatus);
        Assert.DoesNotContain("IMG_0001.AAE", phone.Read);
        Assert.Equal(2, result.ImportedCount);
        Assert.False(result.Stopped);
        var stub = Assert.Single(result.ItemResults!, item => item.Status != IPhoneImportItemStatus.Imported);
        Assert.Equal("IMG_0010.JPG", stub.OriginalFilename);
        Assert.Empty(Directory.EnumerateFiles(library.Paths.Staging, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_camera_roll_of_30000_items_scans_whole_and_plans_every_item()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone().AddCameraRoll(30_000);
        var timer = System.Diagnostics.Stopwatch.StartNew();

        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        timer.Stop();
        Assert.Equal(IPhoneMediaScanStatuses.Completed, scan.ScanStatus);
        Assert.Equal(IPhoneScanTerminationReasons.Exhausted, scan.TerminationReason);
        Assert.Equal(30_000, scan.TotalFound);
        Assert.Equal(30_000, scan.NewCount);
        Assert.Equal(30_000, await new ImportSessionItemRepository(library.Paths).CountBySessionIdAsync(scan.ImportSessionId!));

        // Names repeat after IMG_9999 (IMG_0001 four times, in 100, 109, 119 and 129APPLE); the dates keep them apart.
        Assert.Equal(4, scan.Candidates.Count(candidate => candidate.OriginalFilename == "IMG_0001.JPG"));
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(60), $"Scan and plan took {timer.Elapsed}.");
    }

    [Fact]
    public async Task Files_keep_their_iphone_names_including_the_case_of_the_extension()
    {
        await using var library = await TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone();
        var moment = new DateTimeOffset(2024, 5, 1, 10, 0, 0, TimeSpan.Zero);
        phone.Add("100APPLE", "IMG_0001.HEIC", RealisticFakeIPhone.Jpeg(1), moment);
        phone.Add("100APPLE", "IMG_0002.MOV", RealisticFakeIPhone.Jpeg(2), moment.AddMinutes(1));
        phone.Add("100APPLE", "IMG_0003.PNG", RealisticFakeIPhone.Jpeg(3), moment.AddMinutes(2));

        var (_, first) = await phone.ScanAndImportAsync(library.Paths, library.Destination);

        // T67: before, the destination got IMG_0001.heic, IMG_0002.mov, IMG_0003.png.
        Assert.Equal(3, first.ImportedCount);
        Assert.Equal(["IMG_0001.HEIC", "IMG_0002.MOV", "IMG_0003.PNG"], Directory.EnumerateFiles(library.Destination).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        phone.Read.Clear();
        var (rescan, again) = await phone.ScanAndImportAsync(library.Paths, library.Destination);
        Assert.Equal(3, rescan.LikelyExistingCount);
        Assert.Equal(0, again.ImportedCount);
        Assert.Equal(3, again.SkippedDuplicates);
        Assert.Empty(phone.Read);
        Assert.Equal(3, Directory.EnumerateFiles(library.Destination).Count());
    }

    private static async Task<List<DateTimeOffset>> DisplayDatesAsync(LibraryPaths paths)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {LogicalAssetSql.DisplayDate("a")} FROM assets a ORDER BY 1";
        var dates = new List<DateTimeOffset>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            dates.Add(DateTimeOffset.Parse(reader.GetString(0), System.Globalization.CultureInfo.InvariantCulture));
        }

        return dates;
    }

    private static string CreateFakeCli(string root)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "PearlPhotos.App.exe");
        File.WriteAllText(path, "");
        return path;
    }

    /// <summary>
    /// Plays the helper: reports the first of three items, then touches the heartbeat for <c>beatFor</c> (still reading)
    /// and either finishes all three or, with no heartbeat, hangs until the desktop ends it.
    /// </summary>
    private sealed class SilentHelperRunner(TimeSpan beatFor, bool answerAtOnce = false) : IIPhoneWpdHelperProcessRunner
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

        public IPhoneHelperImportRequest? Request { get; private set; }

        public TimeSpan Timeout { get; private set; }

        public bool WasCancelled { get; private set; }

        public async Task<IPhoneWpdHelperRawProcessResult> RunAsync(string executablePath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Timeout = timeout;
            Request = await IPhoneHelperImportRequestFile.ReadAsync(arguments[arguments.ToList().IndexOf("--request-file") + 1], cancellationToken);
            if (!answerAtOnce)
            {
                var progressPath = Request.ProgressFilePath!;
                IPhoneImportProgressFile.Write(progressPath, new IPhoneImportProgress(3, 1, 1, 0, 0, "IMG_0001.JPG", IPhoneImportItemStatus.Imported));
                var until = DateTime.UtcNow + beatFor;
                while (DateTime.UtcNow < until)
                {
                    await File.WriteAllTextAsync(IPhoneImportProgressFile.HeartbeatPath(progressPath), DateTime.UtcNow.ToString("O"), cancellationToken);
                    await Task.Delay(150, cancellationToken);
                }

                if (beatFor == TimeSpan.Zero)
                {
                    try
                    {
                        await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        WasCancelled = true;
                        throw;
                    }
                }
            }

            var report = new IPhoneWpdHelperImportReport("session-1", 3, 3, 0, 0, 0, 0, 0, 0, 0, 0, true, [], [], "Done.");
            var result = new IPhoneWpdHelperResult(
                Ok: true, Backend: "WPD", Status: IPhoneWpdHelperStatuses.Completed, ElapsedMs: 1, DeviceCount: 0, Devices: [],
                CandidateCount: 3, Candidates: [], Warnings: [], ErrorCode: null, ErrorMessage: null, DiagnosticLogPath: null,
                ImportSessionId: "session-1", ImportReport: report);
            return new IPhoneWpdHelperRawProcessResult(0, JsonSerializer.Serialize(result, JsonOptions), "", TimedOut: false, Killed: false);
        }
    }

    internal sealed class TestLibrary : IAsyncDisposable
    {
        private readonly bool owned;

        private TestLibrary(LibraryPaths paths, string destination, bool owned = true)
        {
            Paths = paths;
            Destination = destination;
            this.owned = owned;
        }

        public LibraryPaths Paths { get; }

        public string Destination { get; }

        public static async Task<TestLibrary> CreateAsync()
        {
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            var destination = TestLibraryFactory.CreateIPhoneDestination(paths, "From iPhone");
            Directory.CreateDirectory(destination);
            return new TestLibrary(paths, destination);
        }

        /// <summary>A library made elsewhere (T07's large library): used as it is and never deleted.</summary>
        public static TestLibrary Existing(string root)
            => new(LibraryPaths.FromRoot(root), Path.Combine(root, "From iPhone"), owned: false);

        public ValueTask DisposeAsync()
        {
            if (owned)
            {
                TestLibraryFactory.DeleteTempLibrary(Paths.Root);
            }

            return ValueTask.CompletedTask;
        }
    }
}
