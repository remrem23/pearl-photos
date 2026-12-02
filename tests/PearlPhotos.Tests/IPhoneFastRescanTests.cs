using System.Diagnostics;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// The fast rescan (T73b, D22) on a fake iPhone of 20 000 files in 20 month folders, whose first read of an object in a
/// connection is what costs (as T73a measured) and whose object numbers change on every reconnect. What was read is
/// never lost and never read again unless its month changed.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhoneFastRescanTests(ITestOutputHelper output)
{
    private const int Months = 20;
    private const int PerMonth = 1000;

    [Fact]
    public async Task A_first_scan_reads_every_month_once_newest_first_and_saves_them()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll();
        var progress = new WpdOperationProgress();
        var clock = Stopwatch.StartNew();

        var scan = await Scan(library, phone, progress: progress);

        output.WriteLine($"First scan of {Months * PerMonth:N0}: {clock.Elapsed.TotalSeconds:0.0} s, {phone.ColdObjectReads:N0} first reads");
        Assert.Equal(IPhoneMediaScanStatuses.Completed, scan.ScanStatus);
        Assert.Equal(Months * PerMonth, scan.TotalFound);
        Assert.Equal(Months * PerMonth, phone.ColdObjectReads);
        Assert.False(string.IsNullOrWhiteSpace(scan.ImportSessionId));
        var snapshot = progress.Snapshot();
        Assert.Equal((Months, Months, Months * PerMonth), (snapshot.FoldersRead, snapshot.FoldersTotal, snapshot.FilesKnown));
        // Every file remembers its month folder, so an import later finds it by folder, name and size (T75).
        Assert.All(scan.Candidates, candidate => Assert.StartsWith("Internal Storage/20", candidate.ParentPath, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cable_pulled_at_60_percent_keeps_what_was_read_and_the_next_scan_reads_only_the_rest()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll();
        phone.DisconnectAfterObjectReads = 12_000;

        var cut = await Scan(library, phone);

        // Not "nothing found": the 12 months read before the cable went (newest first) are the list.
        Assert.Equal(IPhoneMediaScanStatuses.Partial, cut.ScanStatus);
        Assert.Equal(IPhoneScanTerminationReasons.DeviceDisconnected, cut.TerminationReason);
        Assert.Equal(12 * PerMonth, cut.TotalFound);
        Assert.Contains("Everything read so far is saved", cut.UserMessage, StringComparison.Ordinal);
        Assert.All(cut.Candidates, candidate => Assert.True(string.CompareOrdinal(candidate.ParentPath, "Internal Storage/202409__") >= 0, candidate.ParentPath));

        // Plugged in again: new object numbers, and only the 8 months not read yet are read (plus the newest, always).
        phone.DisconnectAfterObjectReads = null;
        phone.Connected = true;
        phone.Reconnect();
        var coldBefore = phone.ColdObjectReads;
        var resumed = await Scan(library, phone);

        Assert.Equal(IPhoneMediaScanStatuses.Completed, resumed.ScanStatus);
        Assert.Equal(Months * PerMonth, resumed.TotalFound);
        Assert.Equal(8 * PerMonth + PerMonth, phone.ColdObjectReads - coldBefore);
    }

    [Fact]
    public async Task After_a_restart_the_saved_list_is_there_at_once_without_asking_the_iphone()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll();
        var first = await Scan(library, phone);
        var reads = phone.ObjectReads;
        phone.Connected = false;

        var clock = Stopwatch.StartNew();
        var saved = await new IPhoneRememberingScanner(phone).PlanSavedAsync(library.Paths, first.Device!);
        clock.Stop();

        output.WriteLine($"Saved list of {Months * PerMonth:N0} planned in {clock.ElapsedMilliseconds} ms, no iPhone");
        Assert.NotNull(saved);
        Assert.Equal(Months * PerMonth, saved.TotalFound);
        Assert.Equal(reads, phone.ObjectReads);
        Assert.False(string.IsNullOrWhiteSpace(saved.ImportSessionId));
    }

    [Fact]
    public async Task Two_new_videos_the_next_day_are_found_by_reading_only_the_newest_month()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll();
        var clock = new StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await Scan(library, phone, clock);

        // Next day: two videos in this month, the iPhone plugged in again.
        clock.Now = clock.Now.AddDays(1);
        var newest = phone.Items.Max(item => item.Folder)!;
        phone.Add(newest, "IMG_9001.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 1), clock.Now.AddHours(-2));
        phone.Add(newest, "IMG_9002.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 2), clock.Now.AddHours(-1));
        phone.Reconnect();
        var coldBefore = phone.ColdObjectReads;
        var scan = await Scan(library, phone, clock);

        Assert.Equal(PerMonth + 2, phone.ColdObjectReads - coldBefore);
        Assert.Equal(Months * PerMonth + 2, scan.TotalFound);
        var store = new IPhoneMemoryStore(library.Paths);
        var device = (await store.FindDeviceAsync(scan.Device!.DeviceId))!;
        var fresh = (await store.ListFilesAsync(device.Id)).Where(file => file.FirstSeenUtc > device.PreviousVisitUtc).Select(file => file.Facts.Name);
        Assert.Equal(["IMG_9001.MOV", "IMG_9002.MOV"], fresh.Order());
    }

    [Fact]
    public async Task A_month_with_its_count_unchanged_is_read_once_after_it_ended_and_a_photo_swapped_in_it_is_found()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll(months: 3);
        var ended = phone.Items.Max(item => item.Folder)!;
        // Read while its month was still going.
        var clock = new StepClock(new DateTimeOffset(2026, 10, 15, 20, 0, 0, TimeSpan.Zero));
        await Scan(library, phone, clock);

        // The month goes on: one photo deleted, one taken, the count the same. The next connection is in November.
        var deleted = phone.Items.First(item => item.Folder == ended);
        phone.Remove(deleted.Name);
        phone.Add(ended, "IMG_9001.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 1), clock.Now.AddDays(10));
        phone.Add("202611__", "IMG_9002.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 2), clock.Now.AddDays(20));
        clock.Now = clock.Now.AddDays(21);
        phone.Reconnect();
        var scan = await Scan(library, phone, clock);
        Assert.Contains(scan.Candidates, candidate => candidate.OriginalFilename == "IMG_9001.MOV");
        Assert.DoesNotContain(scan.Candidates, candidate => candidate.OriginalFilename == deleted.Name);

        // Once: now it was read after its end, and the next connection doesn't read it again.
        clock.Now = clock.Now.AddDays(1);
        phone.Reconnect();
        var coldBefore = phone.ColdObjectReads;
        await Scan(library, phone, clock);
        Assert.Equal(1, phone.ColdObjectReads - coldBefore);
    }

    [Fact]
    public async Task Old_months_read_for_the_first_time_the_next_day_are_not_new_but_a_real_new_file_is()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll(months: 10);
        phone.DisconnectAfterObjectReads = 3000;
        var clock = new StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await Scan(library, phone, clock);

        // The next day: the old months are read for the first time, and two videos were really shot.
        clock.Now = clock.Now.AddDays(1);
        phone.DisconnectAfterObjectReads = null;
        phone.Connected = true;
        var newest = phone.Items.Max(item => item.Folder)!;
        phone.Add(newest, "IMG_9001.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 1), clock.Now.AddHours(-2));
        phone.Add("202611__", "IMG_9002.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 2), clock.Now.AddHours(-1));
        phone.Reconnect();
        var scan = await Scan(library, phone, clock);

        Assert.Equal(10 * PerMonth + 2, scan.TotalFound);
        Assert.Equal(["IMG_9001.MOV", "IMG_9002.MOV"], await NewNamesAsync(library, scan));
    }

    [Fact]
    public async Task A_folder_that_was_hidden_and_appears_is_not_new()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll(months: 4);
        var clock = new StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        phone.HiddenFolders.Add(phone.Items.Min(item => item.Folder)!);
        await Scan(library, phone, clock);

        clock.Now = clock.Now.AddDays(1);
        phone.HiddenFolders.Clear();
        phone.Reconnect();
        var scan = await Scan(library, phone, clock);

        Assert.Equal(4 * PerMonth, scan.TotalFound);
        Assert.Empty(await NewNamesAsync(library, scan));
    }

    [Fact]
    public async Task On_the_first_visit_a_file_that_comes_within_the_visit_is_new()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll(months: 2);
        var clock = new StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await Scan(library, phone, clock);

        // Five minutes later, the same visit: one video shot, plugged in again.
        clock.Now = clock.Now.AddMinutes(5);
        phone.Add(phone.Items.Max(item => item.Folder)!, "IMG_9001.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 1), clock.Now.AddMinutes(-1));
        phone.Reconnect();
        var scan = await Scan(library, phone, clock);

        Assert.Equal(["IMG_9001.MOV"], await NewNamesAsync(library, scan));
    }

    [Fact]
    public async Task A_new_photo_with_a_reused_name_and_size_in_a_read_month_is_new()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll(months: 2);
        var clock = new StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await Scan(library, phone, clock);
        var old = phone.Items.First(item => item.Folder == phone.Items.Max(entry => entry.Folder));

        clock.Now = clock.Now.AddDays(1);
        phone.Remove(old.Name);
        phone.Add(old.Folder, old.Name, old.Bytes, clock.Now.AddHours(-1));
        phone.Reconnect();
        var scan = await Scan(library, phone, clock);

        Assert.Equal([old.Name], await NewNamesAsync(library, scan));
    }

    private static async Task<IReadOnlyList<string>> NewNamesAsync(IPhoneCampaignStageATests.TestLibrary library, IPhoneMediaScanResult scan)
    {
        var keys = await new PearlPhotos.Desktop.DesktopLibraryCoordinator().GetIPhoneNewSinceLastVisitAsync(library.Paths, scan.Device!.DeviceId);
        return scan.Candidates
            .Where(candidate => keys.Contains(IPhoneMemoryKeys.File(candidate.ParentPath, candidate.OriginalFilename, candidate.FileSize, candidate.CreatedAtUtc)))
            .Select(candidate => candidate.OriginalFilename)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public async Task An_iphone_with_another_hash_is_known_by_its_model_and_its_folders_and_a_different_one_is_not()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var store = new IPhoneMemoryStore(library.Paths);
        var counts = new Dictionary<string, int> { ["Internal Storage/202501__"] = 3, ["Internal Storage/202502__"] = 4, ["Internal Storage/202503__"] = 5, ["Internal Storage/202504__"] = 6 };
        var now = new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero);
        var device = await store.BeginVisitAsync("iphone-old", "Apple iPhone", "iPhone15,2", now);
        await store.SaveListingAsync(device.Id, counts, now);

        var same = await store.FindByListingAsync("iPhone15,2", counts);
        Assert.Equal(device.Id, same?.Id);
        await store.RekeyAsync(device.Id, "iphone-new");
        Assert.Equal(device.Id, (await store.FindDeviceAsync("iphone-new"))?.Id);
        Assert.Null(await store.FindDeviceAsync("iphone-old"));

        // Another model, or other counts, or too few folders: not taken for it.
        Assert.Null(await store.FindByListingAsync("iPhone10,6", counts));
        Assert.Null(await store.FindByListingAsync("iPhone15,2", counts.ToDictionary(pair => pair.Key, pair => pair.Value + 1)));
        Assert.Null(await store.FindByListingAsync("iPhone15,2", counts.Take(2).ToDictionary(pair => pair.Key, pair => pair.Value)));
    }

    [Theory]
    [InlineData(0, 1u, false)]
    [InlineData(1, 1u, false)] // S_FALSE with an object: that object still counts.
    [InlineData(1, 0u, true)]
    [InlineData(0, 0u, true)]
    public void An_object_that_comes_with_the_last_answer_is_not_lost(int hresult, uint fetched, bool end)
        => Assert.Equal(end, WpdPortableDeviceApi.IsEnumerationEnd(hresult, fetched));

    [Fact]
    public async Task A_deleted_file_changes_its_months_count_so_that_month_is_read_and_the_file_goes()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll();
        await Scan(library, phone);
        var oldMonth = phone.Items.Min(item => item.Folder)!;
        var deleted = phone.Items.First(item => item.Folder == oldMonth).Name;

        phone.Remove(deleted);
        phone.Reconnect();
        var coldBefore = phone.ColdObjectReads;
        var scan = await Scan(library, phone);

        // The newest month and the one whose count went down; nothing else.
        Assert.Equal(2 * PerMonth - 1, phone.ColdObjectReads - coldBefore);
        Assert.Equal(Months * PerMonth - 1, scan.TotalFound);
        Assert.DoesNotContain(scan.Candidates, candidate => candidate.OriginalFilename == deleted);
    }

    [Fact]
    public async Task An_edited_live_photo_is_changed_on_the_phone_not_new_and_the_background_check_finds_it()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll();
        await Scan(library, phone);
        var oldMonth = phone.Items.Min(item => item.Folder)!;
        var photo = phone.Items.First(item => item.Folder == oldMonth);

        // iOS delivers the edited photo as HEIC now: same name stem and date, other extension and size, same count.
        phone.Remove(photo.Name);
        phone.Add(photo.Folder, Path.ChangeExtension(photo.Name, ".HEIC"), RealisticFakeIPhone.Jpeg(4242), photo.Created);
        phone.Reconnect();
        var quick = await Scan(library, phone);
        Assert.Contains(quick.Candidates, candidate => candidate.OriginalFilename == photo.Name);

        var checkedAll = await Scan(library, phone, options: new IPhoneRememberOptions(RecheckUnchanged: true));

        Assert.DoesNotContain(checkedAll.Candidates, candidate => candidate.OriginalFilename == photo.Name);
        var store = new IPhoneMemoryStore(library.Paths);
        var device = (await store.FindDeviceAsync(checkedAll.Device!.DeviceId))!;
        var edited = (await store.ListFilesAsync(device.Id)).Single(file => file.Facts.Name == Path.ChangeExtension(photo.Name, ".HEIC"));
        Assert.NotNull(edited.ChangedOnPhoneUtc);
    }

    [Fact]
    public async Task Forgetting_the_iphone_makes_the_next_scan_read_it_all_again()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll(months: 3);
        var first = await Scan(library, phone);
        var store = new IPhoneMemoryStore(library.Paths);
        var device = (await store.FindDeviceAsync(first.Device!.DeviceId))!;

        await store.ForgetAsync(device.Id);
        Assert.Null(await new IPhoneRememberingScanner(phone).PlanSavedAsync(library.Paths, first.Device!));
        phone.Reconnect();
        var coldBefore = phone.ColdObjectReads;
        await Scan(library, phone);

        Assert.Equal(3 * PerMonth, phone.ColdObjectReads - coldBefore);
    }

    [Fact]
    public async Task A_time_limit_ends_with_what_was_saved()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll(months: 4);
        var clock = new StepClock(DateTimeOffset.UtcNow);

        // The deadline has passed before the second month: the first is saved and is the list.
        var scanner = new IPhoneRememberingScanner(phone, timeProvider: clock) { Options = new IPhoneRememberOptions(ReadUntilUtc: clock.Now.AddMinutes(1)) };
        clock.AfterSave = () => clock.Now = clock.Now.AddMinutes(2);
        var scan = await phone.Pipeline(scanner).Scanner.ScanFirstAvailableAsync(library.Paths);

        Assert.Equal(IPhoneScanTerminationReasons.TimedOut, scan.TerminationReason);
        Assert.Equal(PerMonth, scan.TotalFound);
    }

    [Fact]
    public async Task A_later_step_of_the_same_check_does_not_read_the_newest_month_again()
    {
        // T133: before, every step of a check began with the newest month, so a large one ate each step's time and a check
        // of 14 000 files ended "partly read" step after step.
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = CameraRoll(months: 3);
        var checkStarted = DateTimeOffset.UtcNow.AddMinutes(-1);

        var first = await Scan(library, phone, options: new IPhoneRememberOptions(FreshSinceUtc: checkStarted));
        Assert.Equal(IPhoneMediaScanStatuses.Completed, first.ScanStatus);

        var before = phone.ObjectReads;
        var nextStep = await Scan(library, phone, options: new IPhoneRememberOptions(FreshSinceUtc: checkStarted));
        Assert.Equal(IPhoneMediaScanStatuses.Completed, nextStep.ScanStatus);
        Assert.Equal(3 * PerMonth, nextStep.TotalFound);
        Assert.Equal(0, phone.ObjectReads - before);

        // A new check (a new connection, Scan again) reads the newest month again, as always.
        before = phone.ObjectReads;
        await Scan(library, phone);
        Assert.Equal(PerMonth, phone.ObjectReads - before);
    }

    private static Task<IPhoneMediaScanResult> Scan(
        IPhoneCampaignStageATests.TestLibrary library,
        RealisticFakeIPhone phone,
        StepClock? clock = null,
        WpdOperationProgress? progress = null,
        IPhoneRememberOptions? options = null)
    {
        var scanner = new IPhoneRememberingScanner(phone, progress, timeProvider: clock) { Options = options ?? new IPhoneRememberOptions() };
        return phone.Pipeline(scanner).Scanner.ScanFirstAvailableAsync(library.Paths);
    }

    /// <summary>Months of 1 000 photos each in iOS 18 month folders, the newest in October 2026.</summary>
    internal static RealisticFakeIPhone CameraRoll(int months = Months, string objectIdPrefix = "o")
    {
        var phone = new RealisticFakeIPhone { MonthFolders = true, ColdReadCost = TimeSpan.FromTicks(500), ObjectIdPrefix = objectIdPrefix };
        var start = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero).AddMonths(1 - months);
        for (var month = 0; month < months; month++)
        {
            var first = start.AddMonths(month);
            var folder = $"{first:yyyyMM}__";
            for (var index = 0; index < PerMonth; index++)
            {
                var number = month * PerMonth + index;
                phone.Add(folder, $"IMG_{number:00000}.JPG", BitConverter.GetBytes(number), first.AddMinutes(index));
            }
        }

        return phone;
    }

    /// <summary>A clock the test moves (visits, deadlines).</summary>
    internal sealed class StepClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        /// <summary>Called whenever the scanner reads the time (it does after each saved folder).</summary>
        public Action? AfterSave { get; set; }

        private int reads;

        public override DateTimeOffset GetUtcNow()
        {
            // The scanner reads the time when it starts, after listing, when it saves each folder, and before each
            // folder after the first (a scan reads one folder at least).
            if (++reads > 3)
            {
                AfterSave?.Invoke();
            }

            return Now;
        }
    }
}
