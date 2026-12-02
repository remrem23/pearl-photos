using System.Diagnostics;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// The fast rescan on the iPhone page (T73b, D22), on a fake iPhone whose object numbers change on every reconnect: a
/// known iPhone's saved list at once, reading that goes on by itself after a pulled cable or a lock, "New since last
/// time", copying that goes on by itself after a pulled cable without a file under another's name, thumbnails found by
/// file after a reconnect, and Forget this iPhone.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhoneFastRescanPageTests(ITestOutputHelper output)
{
    private const string Newest = "202610__";

    [Fact]
    public async Task A_known_iphone_shows_its_saved_list_at_once_then_new_since_last_time_and_imports_only_that()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 6);
        var clock = new IPhoneFastRescanTests.StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await using (var first = await Page.OpenAsync(library, phone, clock))
        {
            await first.ViewModel.RefreshIPhoneDevicesAsync();
            await first.ViewModel.ScanIPhoneAsync();
            await first.ViewModel.IPhoneCheckTask;
            Assert.Equal(6000, first.ViewModel.IPhoneMediaCandidates.Count);
            Assert.False(first.ViewModel.HasIPhoneNewItems);
        }

        // Next day: Pearl was closed, two videos were shot, the iPhone is plugged in again (new numbers).
        clock.Now = clock.Now.AddDays(1);
        var videoA = phone.Add(Newest, "IMG_9001.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 1), clock.Now.AddHours(-2));
        var videoB = phone.Add(Newest, "IMG_9002.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 2), clock.Now.AddHours(-1));
        phone.Reconnect();
        await using var page = await Page.OpenAsync(library, phone, clock);
        var viewModel = page.ViewModel;
        var timer = Stopwatch.StartNew();
        await viewModel.RefreshIPhoneDevicesAsync();
        var listed = timer.Elapsed;

        // At once: the saved list, honestly marked as being checked; nothing ticked.
        // The second it may take is held by IPhoneSavedListTimingTests, away from the other tests' load.
        output.WriteLine($"Saved list of 6,000 on screen in {listed.TotalMilliseconds:0} ms");
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        Assert.True(viewModel.IPhoneMediaCandidates.Count >= 6000);
        Assert.Equal(0, viewModel.IPhoneSelectedCount);

        // While Pearl checks nothing can be ticked (T73d). The grid can keep the same file's tile at the top when the checked
        // list replaces the saved one (it finds it in the new list).
        var ticked = viewModel.IPhoneMediaCandidates.First(row => row.OriginalFilename == "IMG_00100.JPG");
        viewModel.ClickIPhoneTile(ticked, shift: false);
        Assert.False(ticked.IsSelected);
        await viewModel.IPhoneCheckTask;
        var sameFile = viewModel.FindIPhoneTileOfSameFile(ticked);
        Assert.NotNull(sameFile);
        Assert.NotSame(ticked, sameFile);
        Assert.Equal("IMG_00100.JPG", sameFile.OriginalFilename);
        Assert.Equal(6002, viewModel.IPhoneMediaCandidates.Count);
        viewModel.ClickIPhoneTile(sameFile, shift: false);
        Assert.True(viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_00100.JPG").IsSelected);
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);

        // New since last time: the two videos, nothing else, nothing ticked for you.
        Assert.True(viewModel.HasIPhoneNewItems);
        Assert.Equal(["IMG_9001.MOV", "IMG_9002.MOV"], viewModel.IPhoneNewItems.Select(row => row.OriginalFilename).Order());
        Assert.StartsWith("2 new videos since your last visit", viewModel.IPhoneNewTitle, StringComparison.Ordinal);

        // Import new: exactly these two are copied, each the right file.
        viewModel.IPhoneDestinationFolderPath = library.Destination;
        await viewModel.ImportIPhoneNewAsync();
        Assert.Equal(IPhoneImportState.Done, viewModel.IPhoneImportState);
        Assert.Equal(2, viewModel.IPhoneImportImportedCount);
        AssertCopiedExactly(library.Destination, [videoA, videoB]);
    }

    [Fact]
    public async Task Import_new_while_scan_again_reads_the_older_months_copies_the_new_files_and_reading_goes_on_after()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3);
        var clock = new IPhoneFastRescanTests.StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await using (var first = await Page.OpenAsync(library, phone, clock))
        {
            await first.ViewModel.RefreshIPhoneDevicesAsync();
            await first.ViewModel.ScanIPhoneAsync();
            await first.ViewModel.IPhoneCheckTask;
        }

        clock.Now = clock.Now.AddDays(1);
        var video = phone.Add(Newest, "IMG_9001.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 1), clock.Now.AddHours(-2));
        phone.Reconnect();
        phone.ColdReadCost = TimeSpan.FromMilliseconds(2);
        await using var page = await Page.OpenAsync(library, phone, clock);
        var viewModel = page.ViewModel;
        viewModel.IPhoneDestinationFolderPath = library.Destination;
        await viewModel.RefreshIPhoneDevicesAsync();
        await WaitUntilAsync(() => viewModel.HasIPhoneNewItems);
        await viewModel.IPhoneCheckTask;
        await viewModel.ScanIPhoneAsync();
        Assert.True(viewModel.IsIPhoneChecking);

        // While it reads, the block waits and nothing is imported (T73d). Stop opens it, with what was read.
        Assert.False(viewModel.HasIPhoneNewItems);
        Assert.False(viewModel.ImportIPhoneNewCommand.CanExecute(null));
        await viewModel.ImportIPhoneNewAsync();
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        viewModel.StopIPhoneCheckCommand.Execute(null);
        await viewModel.IPhoneCheckTask;
        Assert.True(viewModel.HasIPhoneNewItems);

        await viewModel.ImportIPhoneNewAsync();

        Assert.Equal(IPhoneImportState.Done, viewModel.IPhoneImportState);
        Assert.Equal(ImportOutcome.Copied, viewModel.IPhoneImportOutcome);
        Assert.Equal(1, viewModel.IPhoneImportImportedCount);
        AssertCopiedExactly(library.Destination, [video]);
    }

    [Fact]
    public async Task The_same_iphone_plugged_in_again_goes_from_not_connected_straight_to_its_saved_list()
    {
        // The page never offers Scan, or scans, on the way to the list: a click on it would read everything again.
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 4);
        phone.DisconnectAfterObjectReads = 2000;
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        Assert.Equal(IPhoneImportState.NotConnected, viewModel.IPhoneImportState);

        var seen = new List<IPhoneImportState>();
        viewModel.PropertyChanged += (_, _) =>
        {
            lock (seen)
            {
                seen.Add(viewModel.IPhoneImportState);
            }
        };
        phone.DisconnectAfterObjectReads = null;
        phone.Connected = true;
        phone.Reconnect();
        phone.ListCost = TimeSpan.FromMilliseconds(30);
        var hold = phone.HoldListing = new TaskCompletionSource();
        await viewModel.CheckIPhoneConnectionAsync();

        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        Assert.Equal(2000, viewModel.IPhoneMediaCandidates.Count);
        hold.SetResult();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(4000, viewModel.IPhoneMediaCandidates.Count);
        lock (seen)
        {
            Assert.Contains(IPhoneImportState.Reviewed, seen);
            Assert.DoesNotContain(IPhoneImportState.ReadyToScan, seen);
            Assert.DoesNotContain(IPhoneImportState.Scanning, seen);
            Assert.DoesNotContain(IPhoneImportState.ScanFailed, seen);
        }
    }

    [Fact]
    public async Task A_look_whose_answer_comes_after_check_for_iphone_was_pressed_does_not_take_the_iphone_in_as_well()
    {
        // In the app a look and the page's own check can only cross like this: the button pressed while a look waits for Windows.
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 4);
        phone.DisconnectAfterObjectReads = 2000;
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();

        phone.DisconnectAfterObjectReads = null;
        phone.Connected = true;
        phone.Reconnect();
        phone.ListCost = TimeSpan.FromMilliseconds(200);
        var lookupsBefore = phone.Lookups;
        var look = viewModel.CheckIPhoneConnectionAsync();
        await Task.Delay(50);
        var refresh = viewModel.RefreshIPhoneDevicesAsync();
        await Task.WhenAll(look, refresh);

        // The look's one question and the button's detection, two questions: the look doesn't go on to take the iPhone in too (6 did).
        Assert.Equal(3, phone.Lookups - lookupsBefore);
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        await viewModel.IPhoneCheckTask;
        Assert.Equal(4000, viewModel.IPhoneMediaCandidates.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_look_that_crosses_another_look_or_a_refresh_changes_nothing(bool withRefresh)
    {
        // Two things asking about the iPhone at once, as a look and the page opening can: one takes the iPhone in, once.
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 4);
        phone.DisconnectAfterObjectReads = 2000;
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();

        phone.DisconnectAfterObjectReads = null;
        phone.Connected = true;
        phone.Reconnect();
        phone.ListCost = TimeSpan.FromMilliseconds(40);
        var before = phone.ColdObjectReads;
        await Task.WhenAll(
            viewModel.CheckIPhoneConnectionAsync(),
            withRefresh ? viewModel.RefreshIPhoneDevicesAsync() : viewModel.CheckIPhoneConnectionAsync());
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        await viewModel.IPhoneCheckTask;

        Assert.Equal(4000, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        // Only what wasn't read and the newest month: never all of it again.
        Assert.Equal(2000 + 1000, phone.ColdObjectReads - before);
    }

    [Fact]
    public async Task A_look_that_ends_after_a_scan_began_leaves_the_scan_alone()
    {
        // The look's answer comes after the button was pressed: it says nothing about what runs now.
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 2);
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        phone.ListCost = TimeSpan.FromMilliseconds(100);
        phone.Connected = false;
        var look = viewModel.CheckIPhoneConnectionAsync();
        await Task.Delay(20);
        phone.Connected = true;
        var scan = viewModel.ScanIPhoneAsync();
        phone.Connected = false;
        await look;
        phone.Connected = true;
        await scan;
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        Assert.Equal(2000, viewModel.IPhoneMediaCandidates.Count);
    }

    [Fact]
    public async Task A_cable_pulled_while_reading_keeps_what_was_read_and_reading_goes_on_by_itself()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 10);
        phone.DisconnectAfterObjectReads = 6000;
        // The test takes the presence watch's looks itself, one at a time, as the watch does.
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();

        // The iPhone is gone, and so is its list: the page asks to connect one (the owner's call). What was read is saved.
        Assert.Equal(IPhoneImportState.NotConnected, viewModel.IPhoneImportState);
        Assert.Empty(viewModel.IPhoneMediaCandidates);
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.Equal("Not connected", viewModel.IPhoneShowcaseStatusText);
        Assert.Equal("No iPhone connected", viewModel.IPhoneShowcaseName);

        // Plugged in again (new numbers): the saved list at once, and Pearl goes on by itself, reading only what it hadn't (and the newest month).
        phone.DisconnectAfterObjectReads = null;
        phone.Connected = true;
        phone.Reconnect();
        var before = phone.ColdObjectReads;
        // Reading waits here, so what is looked at is the saved list and not how far reading got meanwhile.
        var hold = phone.HoldListing = new TaskCompletionSource();
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        Assert.Equal(6000, viewModel.IPhoneMediaCandidates.Count);
        hold.SetResult();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(10_000, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.Equal(4000 + 1000, phone.ColdObjectReads - before);
        Assert.Equal(IPhoneMediaScanStatuses.Completed, viewModel.IPhoneScanResultStatus);

        // All read: what to compare with the iPhone's own count, so Windows can't hide files unnoticed.
        Assert.True(viewModel.HasIPhoneAboutCompare);
        Assert.Contains("Settings › General › About", viewModel.IPhoneAboutCompareText, StringComparison.Ordinal);
        Assert.Contains("0 videos", viewModel.IPhoneAboutCompareText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_month_deleted_from_the_iphone_leaves_quietly_and_memory_keeps_it_for_when_it_comes_back()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3);
        var clock = new IPhoneFastRescanTests.StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await using var page = await Page.OpenAsync(library, phone, clock, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        var deleted = phone.Items.Min(item => item.Folder)!;

        // Three months on: that month isn't on the iPhone, and the listing is whole. No line, no tiles, no button, nothing new.
        clock.Now = clock.Now.AddDays(90);
        phone.HiddenFolders.Add(deleted);
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.False(viewModel.HasIPhoneHiddenFolders);
        Assert.Equal("", viewModel.IPhoneHiddenText);
        Assert.False(viewModel.RemoveIPhoneHiddenCommand.CanExecute(null));
        Assert.Equal(2000, viewModel.IPhoneMediaCandidates.Count);
        Assert.DoesNotContain(viewModel.IPhoneMediaCandidates, row => row.IsNotShownOnIPhone);
        Assert.NotEqual("Not all shown", viewModel.IPhoneShowcaseStatusText);
        Assert.False(viewModel.HasIPhoneNewItems);
        Assert.DoesNotContain("not shown", viewModel.IPhoneAboutCompareText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(IPhoneMediaScanStatuses.Completed, viewModel.IPhoneScanResultStatus);

        // Memory is whole: every row of the month is there and none is taken for gone.
        var store = new IPhoneMemoryStore(library.Paths);
        var device = (await store.ListDevicesAsync()).Single();
        var everything = await store.ListFilesAsync(device.Id, includeGone: true);
        Assert.Equal(3000, everything.Count);
        Assert.All(everything, file => Assert.Null(file.GoneSinceUtc));
        Assert.Contains(await store.ListFoldersAsync(device.Id), folder => folder.Path.EndsWith(deleted, StringComparison.Ordinal) && folder.AbsentSinceUtc is not null && folder.MissingSinceUtc is null);

        // The saved list of the next connection doesn't show it either, not even for a moment.
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.ColdReadCost = TimeSpan.FromMilliseconds(2);
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.Equal(2000, viewModel.IPhoneMediaCandidates.Count);
        await viewModel.IPhoneCheckTask;

        // It comes back: shown, the same files, none of them new, and not read again for it.
        phone.ColdReadCost = TimeSpan.Zero;
        clock.Now = clock.Now.AddDays(1);
        phone.HiddenFolders.Clear();
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(3000, viewModel.IPhoneMediaCandidates.Count);
        Assert.False(viewModel.HasIPhoneHiddenFolders);
        Assert.False(viewModel.HasIPhoneNewItems);
        Assert.Empty(await store.ListNewSinceLastVisitAsync((await store.ListDevicesAsync()).Single()));
        Assert.Null((await store.ListFoldersAsync(device.Id)).Single(folder => folder.Path.EndsWith(deleted, StringComparison.Ordinal)).AbsentSinceUtc);
    }

    [Fact]
    public async Task A_listing_that_can_not_be_checked_is_not_taken_for_whole_a_month_left_out_stays_marked_and_nothing_stops()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3, objectIdPrefix: "x");
        var clock = new IPhoneFastRescanTests.StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await using var page = await Page.OpenAsync(library, phone, clock, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        var leftOut = phone.Items.Min(item => item.Folder)!;

        // No id is a number, so nothing can say whether the month is gone: it stays, marked, as for a short listing. It isn't
        // one: no asking to plug in again, and what is shown is read and saved as usual.
        clock.Now = clock.Now.AddDays(1);
        phone.HiddenFolders.Add(leftOut);
        var fresh = phone.Add(phone.Items.Max(item => item.Folder)!, "IMG_9001.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 1), clock.Now.AddHours(-1));
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.Equal("", viewModel.IPhoneNotice);
        Assert.True(viewModel.HasIPhoneHiddenFolders);
        Assert.Equal(3001, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(1000, viewModel.IPhoneMediaCandidates.Count(row => row.IsNotShownOnIPhone));
        Assert.Equal("Not all shown", viewModel.IPhoneShowcaseStatusText);
        Assert.Contains(viewModel.IPhoneMediaCandidates, row => row.OriginalFilename == fresh.Name && !row.IsNotShownOnIPhone);

        var store = new IPhoneMemoryStore(library.Paths);
        var device = (await store.ListDevicesAsync()).Single();
        var folder = (await store.ListFoldersAsync(device.Id)).Single(folder => folder.Path.EndsWith(leftOut, StringComparison.Ordinal));
        Assert.NotNull(folder.MissingSinceUtc);
        Assert.Null(folder.AbsentSinceUtc);
        Assert.All(await store.ListFoldersAsync(device.Id), other => Assert.True(other.IsRead, other.Path));

        // It is shown again: nothing marked, and nothing new but what really is.
        clock.Now = clock.Now.AddDays(1);
        phone.HiddenFolders.Clear();
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.False(viewModel.HasIPhoneHiddenFolders);
        Assert.DoesNotContain(viewModel.IPhoneMediaCandidates, row => row.IsNotShownOnIPhone);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Among_many_holes_that_answer_nothing_a_short_listing_is_still_caught(bool blockAnswers)
    {
        // As in a whole listing on the XS: hundreds of dead numbers, scattered. Between them lies one month, not listed: the
        // numbers of its files, one run, about 5% of all holes, answer when it is really on the iPhone.
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone { MonthFolders = true };
        var day = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        void Fill(string folder, int count)
        {
            for (var index = 0; index < count; index++)
            {
                phone.Add(folder, $"{folder[..6]}_{index:00000}.JPG", RealisticFakeIPhone.Jpeg(index), day.AddMinutes(index));
            }
        }

        Fill("202601__", 400);
        Fill("202602__", 23);
        Fill("202603__", 400);
        foreach (var item in phone.Items.Where(item => item.Folder != "202602__").Where((_, index) => index % 2 == 0).ToList())
        {
            phone.Remove(item.Name);
        }

        var block = phone.Items.Where(item => item.Folder == "202602__").Select(item => item.ObjectId).ToHashSet(StringComparer.Ordinal);
        var asked = new List<string>();
        phone.AnswersOutsideListing = ids =>
        {
            asked.AddRange(ids);
            return blockAnswers && ids.Any(block.Contains);
        };
        phone.HiddenFolders.Add("202602__");
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        Assert.Equal(IPhoneListingNumbers.Sample, asked.Count);
        if (blockAnswers)
        {
            Assert.Equal(IPhoneWait.Replug, viewModel.IPhoneWaitingFor);
            Assert.Empty(await new IPhoneMemoryStore(library.Paths).ListDevicesAsync());
        }
        else
        {
            Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
            Assert.Equal(400, viewModel.IPhoneMediaCandidates.Count);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Numbers_are_asked_evenly_over_all_holes_so_one_run_of_a_twentieth_of_them_is_always_hit(int where)
    {
        // 813 scattered dead numbers, as on the XS, then a run placed at the start, the middle or the end of the holes.
        const int scattered = 813;
        var run = (int)Math.Ceiling((scattered + (scattered / 19)) / 20.0) + 1;
        var listed = new List<string>();
        var inRun = new HashSet<string>(StringComparer.Ordinal);
        var number = 16L;
        var placed = false;
        void Hole() => listed.Add("o" + (number += 2).ToString("X"));
        void Run()
        {
            for (var index = 0; index < run; index++)
            {
                inRun.Add("o" + (number + 1 + index).ToString("X"));
            }

            number += run;
            placed = true;
        }

        listed.Add("o" + number.ToString("X"));
        for (var hole = 0; hole < scattered; hole++)
        {
            if (!placed && hole == where * (scattered / 2))
            {
                Run();
                listed.Add("o" + (++number).ToString("X"));
            }

            Hole();
        }

        var numbers = IPhoneListingNumbers.OutsideOf(listed);

        Assert.Equal(IPhoneListingNumbers.Sample, numbers.Count);
        Assert.Contains(numbers, inRun.Contains);
        Assert.Equal(numbers.Count, numbers.Distinct().Count());
        Assert.DoesNotContain(numbers, listed.Contains);
    }

    [Fact]
    public void Picking_the_numbers_costs_next_to_nothing()
    {
        var listed = Enumerable.Range(2, 20_400).Where(number => number % 25 != 0).Select(number => "o" + number.ToString("X")).ToList();
        var timer = Stopwatch.StartNew();
        var numbers = IPhoneListingNumbers.OutsideOf(listed);
        timer.Stop();
        output.WriteLine($"{listed.Count:N0} ids, {IPhoneListingNumbers.Sample} numbers picked in {timer.Elapsed.TotalMilliseconds:0.0} ms");
        Assert.Equal(IPhoneListingNumbers.Sample, numbers.Count);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(1), $"{timer.Elapsed.TotalMilliseconds:0} ms");
    }

    [Theory]
    [InlineData(new[] { "o2", "o3" }, true)]
    [InlineData(new[] { "folder-a", "o1F" }, true)]
    [InlineData(new[] { "folder-a", "n2x1", "x12" }, false)]
    [InlineData(new string[0], false)]
    public void A_listing_can_be_checked_when_an_id_is_a_number(string[] listed, bool can)
        => Assert.Equal(can, IPhoneListingNumbers.HasNumbers(listed));

    [Fact]
    public async Task On_a_short_listing_tiles_already_in_the_library_are_counted_so_and_ticks_come_back_after_a_normal_connection()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3);
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        viewModel.IPhoneDestinationFolderPath = library.Destination;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        var oldest = phone.Items.Min(item => item.Folder)!;
        var inOldest = viewModel.IPhoneMediaCandidates.Where(row => row.Candidate.ParentPath!.EndsWith(oldest, StringComparison.Ordinal)).ToList();

        // Three files of the month are imported, then one more is ticked.
        foreach (var row in inOldest.Take(3))
        {
            viewModel.ClickIPhoneTile(row, shift: false);
        }

        await viewModel.ImportIPhoneAsync();
        Assert.Equal(3, viewModel.IPhoneImportImportedCount);
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(3, viewModel.IPhoneInLibraryCount);
        var tickedName = inOldest[10].OriginalFilename;
        viewModel.ClickIPhoneTile(viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == tickedName), shift: false);

        // A short listing twice: that month isn't shown. What is in the library stays counted so; the tick can't stand now.
        phone.HiddenFolders.Add(oldest);
        phone.ListsPartly = true;
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.True(viewModel.HasIPhoneHiddenFolders);
        Assert.Equal(3, viewModel.IPhoneInLibraryCount);
        Assert.Equal(0, viewModel.IPhoneSelectedCount);
        Assert.Equal("Not shown now", viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == tickedName).StateTag);

        // A normal connection: the month is back, and so is the tick.
        phone.HiddenFolders.Clear();
        phone.ListsPartly = false;
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.False(viewModel.HasIPhoneHiddenFolders);
        Assert.Equal(1, viewModel.IPhoneSelectedCount);
        Assert.True(viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == tickedName).IsSelected);
    }

    [Fact]
    public async Task One_month_not_shown_is_said_in_the_singular()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3);
        await using var page = await Page.OpenAsync(library, phone);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        viewModel.ShowIPhoneHiddenForCapture([viewModel.IPhoneMediaCandidates[0].Candidate.ParentPath!], shown: 2);

        Assert.Contains("The other one stays in the list", viewModel.IPhoneHiddenText, StringComparison.Ordinal);
        Assert.Equal("Forget this month", viewModel.IPhoneForgetHiddenText);
        Assert.Equal("Pearl forgets it in this list. Nothing is deleted from your iPhone or this computer.", viewModel.IPhoneForgetHiddenCaption);
        Assert.EndsWith("may bring it back.", viewModel.IPhoneHiddenText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_connection_reads_only_what_changed_and_scan_again_reads_every_month()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3);
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        // Plugged in again: the newest month is read, the older ones aren't, and that is the end of it.
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.Connected = true;
        phone.Reconnect();
        var before = phone.ColdObjectReads;
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(1000, phone.ColdObjectReads - before);
        Assert.False(viewModel.IsIPhoneChecking);

        // Scan again, asked for: all of them.
        phone.Reconnect();
        before = phone.ColdObjectReads;
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.True(phone.ColdObjectReads - before >= 3000, $"{phone.ColdObjectReads - before}");
        Assert.False(viewModel.IsIPhoneChecking);
        Assert.Equal(3000, viewModel.IPhoneMediaCandidates.Count);
    }

    [Fact]
    public async Task Another_iphone_plugged_in_takes_the_place_of_the_list_on_screen()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 2);
        // The test takes the presence watch's looks itself, one at a time, as the watch does.
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        var firstPhoneFiles = viewModel.IPhoneMediaCandidates.Select(row => row.OriginalFilename).ToHashSet();
        var ticked = viewModel.IPhoneMediaCandidates[0];
        viewModel.ClickIPhoneTile(ticked, shift: false);

        // The cable is pulled and the same iPhone is back: its list at once, with the tick.
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.Empty(viewModel.IPhoneMediaCandidates);
        Assert.Equal(0, viewModel.IPhoneSelectedCount);
        Assert.Equal(IPhoneImportState.NotConnected, viewModel.IPhoneImportState);
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.True(viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == ticked.OriginalFilename).IsSelected);
        Assert.Equal(1, viewModel.IPhoneSelectedCount);
        await viewModel.IPhoneCheckTask;
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();

        // An iPhone Pearl doesn't know: no tick of the first one, nothing reads by itself, it waits for Scan.
        phone.SwapForAnotherIPhone();
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.Empty(viewModel.IPhoneMediaCandidates);
        Assert.Equal(0, viewModel.IPhoneSelectedCount);
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.Equal(IPhoneImportState.ReadyToScan, viewModel.IPhoneImportState);
        Assert.False(viewModel.IsIPhoneChecking);

        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.DoesNotContain(viewModel.IPhoneMediaCandidates, row => firstPhoneFiles.Contains(row.OriginalFilename));

        // The first iPhone again: its own saved list at once, being checked.
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.DeviceId = RealisticFakeIPhone.DeviceIdA;
        phone.ColdReadCost = TimeSpan.FromMilliseconds(2);
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.True(firstPhoneFiles.SetEquals(viewModel.IPhoneMediaCandidates.Select(row => row.OriginalFilename)));
        Assert.True(viewModel.IsIPhoneChecking);
        await viewModel.IPhoneCheckTask;
    }

    [Fact]
    public async Task Months_a_short_listing_leaves_out_stay_marked_are_said_once_and_are_back_when_it_shows_them()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 6);
        var clock = new IPhoneFastRescanTests.StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await using var page = await Page.OpenAsync(library, phone, clock, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        // The next day a short listing shows only 4 of the 6 months, twice in a row: what it shows is read, nothing stops.
        clock.Now = clock.Now.AddDays(1);
        var months = phone.Items.Select(item => item.Folder).Distinct().Order().ToList();
        phone.HiddenFolders.UnionWith(months.Take(2));
        phone.ListsPartly = true;
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.False(viewModel.HasIPhoneHiddenFolders);
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.True(viewModel.HasIPhoneHiddenFolders);
        Assert.StartsWith("Your iPhone shows 4 of the 6 months", viewModel.IPhoneHiddenText, StringComparison.Ordinal);
        Assert.Contains("plugging it in again may bring them back", viewModel.IPhoneHiddenText, StringComparison.Ordinal);
        Assert.Equal("Not all shown", viewModel.IPhoneShowcaseStatusText);

        // Their files stay listed, marked, and can't be ticked or imported; they aren't in the count to compare.
        Assert.Equal(6000, viewModel.IPhoneMediaCandidates.Count);
        var hiddenRows = viewModel.IPhoneMediaCandidates.Where(row => row.IsNotShownOnIPhone).ToList();
        Assert.Equal(2000, hiddenRows.Count);
        Assert.All(hiddenRows, row => Assert.False(row.IsSelectionEnabled));
        Assert.Equal("Not shown now", hiddenRows[0].StateTag);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        Assert.Equal(4000, viewModel.IPhoneSelectedCount);
        Assert.Contains("4,000 photos", viewModel.IPhoneAboutCompareText.Replace('\u00a0', ','), StringComparison.Ordinal);
        // T167: the comparison says "usually very close", not "on this connection … if they don't match".
        Assert.Contains("usually very close", viewModel.IPhoneAboutCompareText, StringComparison.Ordinal);

        // Another visit, still hidden: said, not asked again.
        clock.Now = clock.Now.AddDays(1);
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.True(viewModel.HasIPhoneHiddenFolders);
        Assert.DoesNotContain("plugging it in again", viewModel.IPhoneHiddenText, StringComparison.Ordinal);

        // Shown again: nothing marked, importable, not new.
        clock.Now = clock.Now.AddDays(1);
        phone.HiddenFolders.Clear();
        phone.ListsPartly = false;
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.False(viewModel.HasIPhoneHiddenFolders);
        Assert.DoesNotContain(viewModel.IPhoneMediaCandidates, row => row.IsNotShownOnIPhone);
        Assert.False(viewModel.HasIPhoneNewItems);
    }

    [Fact]
    public async Task Forgetting_months_of_a_short_listing_clears_only_the_record_and_they_come_back_not_new()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3);
        var clock = new IPhoneFastRescanTests.StepClock(new DateTimeOffset(2026, 10, 29, 20, 0, 0, TimeSpan.Zero));
        await using var page = await Page.OpenAsync(library, phone, clock);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        clock.Now = clock.Now.AddDays(1);
        phone.HiddenFolders.Add(phone.Items.Min(item => item.Folder)!);
        phone.ListsPartly = true;
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.True(viewModel.HasIPhoneHiddenFolders);
        Assert.Equal("Forget this month", viewModel.IPhoneForgetHiddenText);
        Assert.Equal("Pearl forgets it in this list. Nothing is deleted from your iPhone or this computer.", viewModel.IPhoneForgetHiddenCaption);

        await viewModel.RemoveIPhoneHiddenAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Contains(page.Confirmations.Asked, question => question.StartsWith("Forget 1 month", StringComparison.Ordinal));
        Assert.False(viewModel.HasIPhoneHiddenFolders);
        Assert.Equal(2000, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(3000, phone.Items.Count);

        // It really was there: it comes back by itself the next time, and its old files aren't new.
        clock.Now = clock.Now.AddDays(1);
        phone.HiddenFolders.Clear();
        phone.ListsPartly = false;
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(3000, viewModel.IPhoneMediaCandidates.Count);
        Assert.False(viewModel.HasIPhoneNewItems);
    }

    [Fact]
    public async Task Two_iphones_of_the_same_name_can_be_told_apart_in_settings()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 1);
        await using var page = await Page.OpenAsync(library, phone);
        var store = new IPhoneMemoryStore(library.Paths);
        await store.BeginVisitAsync("iphone-aaaaaaaa1111", "Apple iPhone", "Apple iPhone", DateTimeOffset.UtcNow.AddDays(-3));
        await store.BeginVisitAsync("iphone-bbbbbbbb2222", "Apple iPhone", "Apple iPhone", DateTimeOffset.UtcNow.AddDays(-1));

        await page.ViewModel.RefreshKnownIPhonesAsync();

        Assert.Equal(2, page.ViewModel.KnownIPhones.Count);
        Assert.Contains("ID 1111", page.ViewModel.KnownIPhones[1].Details, StringComparison.Ordinal);
        Assert.Contains("ID 2222", page.ViewModel.KnownIPhones[0].Details, StringComparison.Ordinal);
        Assert.NotEqual(page.ViewModel.KnownIPhones[0].Details, page.ViewModel.KnownIPhones[1].Details);
    }

    [Fact]
    public async Task The_count_to_compare_takes_edited_copies_of_any_name_as_one_and_a_lone_video_as_a_video()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone { MonthFolders = true };
        var at = new DateTimeOffset(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);
        phone.Add(Newest, "IMG_0001.HEIC", RealisticFakeIPhone.Jpeg(1), at);
        phone.Add(Newest, "IMG_E0001.JPG", RealisticFakeIPhone.Jpeg(2), at);
        phone.Add(Newest, "ABCD0002.HEIC", RealisticFakeIPhone.Jpeg(3), at.AddMinutes(1));
        phone.Add(Newest, "ABCDE0002.JPG", RealisticFakeIPhone.Jpeg(4), at.AddMinutes(1));
        phone.Add(Newest, "IMG_0003.HEIC", RealisticFakeIPhone.Jpeg(5), at.AddMinutes(2));
        phone.Add(Newest, "IMG_0003.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 1), at.AddMinutes(2));
        phone.Add(Newest, "IMG_0004.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 2), at.AddMinutes(3));
        phone.Add(Newest, "IMG_E0004.MOV", IPhoneImportSpeedTests.Movie(4096, seed: 3), at.AddMinutes(3));
        // An E with no original is a photo of its own.
        phone.Add(Newest, "IMG_E0009.JPG", RealisticFakeIPhone.Jpeg(6), at.AddMinutes(4));
        await using var page = await Page.OpenAsync(library, phone);
        await page.ViewModel.RefreshIPhoneDevicesAsync();
        await page.ViewModel.ScanIPhoneAsync();
        await page.ViewModel.IPhoneCheckTask;

        // T167: the comparison says a few items of difference are normal.
        Assert.StartsWith("The iPhone showed Pearl 4 photos and 1 videos.", page.ViewModel.IPhoneAboutCompareText, StringComparison.Ordinal);
        Assert.Contains("A difference of a few is normal", page.ViewModel.IPhoneAboutCompareText, StringComparison.Ordinal);
        Assert.True(page.ViewModel.HasIPhoneAboutCompare);
    }

    [Fact]
    public async Task A_listing_with_real_objects_outside_it_is_said_nothing_is_saved_and_plugging_in_again_goes_on()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 4);
        phone.HiddenFolders.UnionWith(phone.Items.Select(item => item.Folder).Distinct().Order().Skip(1).Take(2));
        phone.ListsPartly = true;
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();

        // A first scan: nothing to show and nothing saved; the page says what to do, and it isn't called an empty iPhone.
        Assert.Equal(IPhoneWait.Replug, viewModel.IPhoneWaitingFor);
        Assert.Equal(IPhoneImportState.ScanFailed, viewModel.IPhoneImportState);
        Assert.StartsWith("Your iPhone showed only part", viewModel.IPhoneScanFailedTitle, StringComparison.Ordinal);
        Assert.Empty(await new IPhoneMemoryStore(library.Paths).ListDevicesAsync());
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneWait.Replug, viewModel.IPhoneWaitingFor);

        // Plugged in again, all shown: reading goes on by itself.
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.HiddenFolders.Clear();
        phone.ListsPartly = false;
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.Equal(4000, viewModel.IPhoneMediaCandidates.Count);
    }

    [Fact]
    public async Task A_short_listing_on_a_known_iphone_loses_nothing_from_the_saved_list()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3);
        await using var page = await Page.OpenAsync(library, phone);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        var folders = phone.Items.Select(item => item.Folder).Distinct().Order().ToList();

        phone.Reconnect();
        phone.HiddenFolders.Add(folders[1]);
        phone.ListsPartly = true;
        await viewModel.ScanIPhoneAsync();

        Assert.Equal(IPhoneWait.Replug, viewModel.IPhoneWaitingFor);
        Assert.Equal(3000, viewModel.IPhoneMediaCandidates.Count);
        Assert.Contains(viewModel.IPhoneMediaCandidates, row => row.IsSelectionEnabled);
        Assert.StartsWith("It looks like your iPhone showed only part", viewModel.IPhoneCheckLine, StringComparison.Ordinal);
        Assert.Equal("Not all shown", viewModel.IPhoneShowcaseStatusText);
        var store = new IPhoneMemoryStore(library.Paths);
        var device = Assert.Single(await store.ListDevicesAsync());
        Assert.Equal(3000, (await store.ListFilesAsync(device.Id, includeGone: true)).Count(file => file.GoneSinceUtc is null));
        Assert.All(await store.ListFoldersAsync(device.Id), folder => Assert.Null(folder.MissingSinceUtc));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("", " ", true)]
    [InlineData("IMG_0001.HEIC", null, false)]
    [InlineData(null, "IMG_0001", false)]
    public void An_answer_without_a_name_is_an_object_that_did_not_answer(string? original, string? name, bool nothing)
        => Assert.Equal(nothing, WpdPortableDeviceApi.AnsweredNothing(original, name));

    [Fact]
    public async Task Many_files_that_answer_nothing_at_a_busy_moment_are_not_taken_for_gone_and_come_back_as_they_were()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 2);
        await using var page = await Page.OpenAsync(library, phone);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        // Scattered, about a quarter of what the iPhone holds: the size of what the iPhone XS did.
        var scattered = phone.Items.Where((_, index) => index % 4 == 0).Select(item => item.Name).ToList();
        phone.UnreadableNames.UnionWith(scattered);
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        var store = new IPhoneMemoryStore(library.Paths);
        var device = Assert.Single(await store.ListDevicesAsync());
        Assert.DoesNotContain(await store.ListFilesAsync(device.Id, includeGone: true), file => file.GoneSinceUtc is not null);
        Assert.DoesNotContain(viewModel.IPhoneMediaCandidates, row => string.IsNullOrEmpty(row.Date) && !row.IsSelectionEnabled);

        phone.UnreadableNames.Clear();
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(2000, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(2000, (await store.ListFilesAsync(device.Id, includeGone: true)).Count);
    }

    [Fact]
    public async Task Files_that_answer_nothing_are_not_a_locked_iphone_and_nothing_saved_is_taken_for_gone()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 2);
        var at = new DateTimeOffset(2026, 9, 2, 9, 0, 0, TimeSpan.Zero);
        phone.Add(Newest, "IMG_7001.HEIC", RealisticFakeIPhone.Jpeg(7001), at);
        phone.Add(Newest, "IMG_7002.HEIC", RealisticFakeIPhone.Jpeg(7002), at.AddMinutes(1));
        await using var page = await Page.OpenAsync(library, phone);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(2002, viewModel.IPhoneMediaCandidates.Count);

        // Two files stop answering: the iPhone isn't locked, and the two aren't gone.
        phone.UnreadableNames.UnionWith(["IMG_7001.HEIC", "IMG_7002.HEIC"]);
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.Equal(IPhoneMediaScanStatuses.Completed, viewModel.IPhoneScanResultStatus);
        Assert.Equal(2002, viewModel.IPhoneMediaCandidates.Count);
        Assert.Contains("2 files on the iPhone didn't answer", viewModel.IPhoneAboutCompareText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IMG_0001.HEIC", null, true)] // A photo.
    [InlineData("IMG_0001.MOV", null, true)] // A video.
    [InlineData("202509__", "folder", true)] // A month folder.
    [InlineData("100APPLE", "folder", true)] // An older iPhone's photo folder.
    [InlineData("DCIM", "folder", false)] // Its parent, a real object in a hole, isn't a missing photo.
    [InlineData("Internal Storage", "folder", false)]
    [InlineData("IMG_0001.AAE", null, false)] // Not a photo or a video.
    public void Only_a_photo_a_video_or_a_photo_folder_shows_a_listing_is_short(string name, string? kind, bool counts)
    {
        var info = new WpdObjectInfo(
            "device",
            "o99",
            "o1",
            name,
            OriginalFilename: name,
            ContentType: kind == "folder" ? WpdConstants.ContentTypeFolder : null,
            IsReadable: true);

        Assert.Equal(counts, IPhoneListingNumbers.CountsAsMissing(info, new SupportedMediaTypePolicy()));
        Assert.False(IPhoneListingNumbers.CountsAsMissing(info with { IsReadable = false }, new SupportedMediaTypePolicy()));
    }

    [Fact]
    public async Task A_photo_taken_while_the_listing_ran_is_no_alarm()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 2);
        phone.ListsPartly = true; // Whatever a number answers: with no hole nothing is asked.
        await using var page = await Page.OpenAsync(library, phone);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.Equal(2000, viewModel.IPhoneMediaCandidates.Count);
    }

    [Fact]
    public async Task Short_again_after_plugging_in_again_is_no_dead_end_what_it_shows_is_listed_and_nothing_is_taken_for_gone()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 4);
        var hidden = phone.Items.Select(item => item.Folder).Distinct().Order().Skip(1).Take(2).ToList();
        await using var page = await Page.OpenAsync(library, phone, presence: TimeSpan.Zero);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        // Short: asked to plug in again, nothing else.
        phone.HiddenFolders.UnionWith(hidden);
        phone.ListsPartly = true;
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneWait.Replug, viewModel.IPhoneWaitingFor);
        Assert.StartsWith("It looks like", viewModel.IPhoneCheckLine, StringComparison.Ordinal);

        // Plugged in again: the same. It doesn't ask for ever: the list is there, what isn't shown stays and is marked.
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;

        Assert.StartsWith("Your iPhone showed only part of its photos again", viewModel.IPhoneCheckLine, StringComparison.Ordinal);
        Assert.Equal(4000, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(2000, viewModel.IPhoneMediaCandidates.Count(row => row.IsNotShownOnIPhone));
        Assert.Contains(viewModel.IPhoneMediaCandidates, row => row.IsSelectionEnabled);
        var store = new IPhoneMemoryStore(library.Paths);
        var device = Assert.Single(await store.ListDevicesAsync());
        Assert.DoesNotContain(await store.ListFilesAsync(device.Id, includeGone: true), file => file.GoneSinceUtc is not null);

        // Plugged in again, all shown now: back to normal.
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.HiddenFolders.Clear();
        phone.ListsPartly = false;
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.DoesNotContain(viewModel.IPhoneMediaCandidates, row => row.IsNotShownOnIPhone);
        Assert.Equal(IPhoneMediaScanStatuses.Completed, viewModel.IPhoneScanResultStatus);
    }

    [Theory]
    [InlineData(new[] { "o2", "o3", "o4" }, 0)] // Whole: nothing is asked, also not past the highest (a photo just taken lands there).
    [InlineData(new[] { "o2", "o3", "o40" }, 20)] // A hole: some of its numbers.
    [InlineData(new[] { "o2", "o4" }, 1)]
    [InlineData(new[] { "folder-a", "n2x1" }, 0)] // No numbers: nothing to ask.
    public void Which_numbers_are_asked_about_a_listing(string[] listed, int asked)
    {
        var numbers = IPhoneListingNumbers.OutsideOf(listed);

        Assert.Equal(asked, numbers.Count);
        Assert.DoesNotContain(numbers, listed.Contains);
    }

    [Fact]
    public async Task A_lock_while_reading_waits_and_reading_goes_on_once_it_is_unlocked()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 5);
        phone.LockAfterObjectReads = 3000;
        await using var page = await Page.OpenAsync(library, phone);
        var viewModel = page.ViewModel;
        viewModel.IPhoneLockedRetry = TimeSpan.Zero;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();

        Assert.Equal(3000, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(IPhoneWait.Locked, viewModel.IPhoneWaitingFor);
        Assert.Equal("Unlock your iPhone and Pearl goes on", viewModel.IPhoneCheckLine);

        // Still locked: a look changes nothing, the list stays.
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(3000, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(IPhoneWait.Locked, viewModel.IPhoneWaitingFor);

        phone.LockAfterObjectReads = null;
        phone.Locked = false;
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(5000, viewModel.IPhoneMediaCandidates.Count);
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
    }

    [Fact]
    public async Task A_cable_pulled_while_copying_goes_on_by_itself_and_every_file_is_copied_under_its_own_name()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone { MonthFolders = true };
        var start = new DateTimeOffset(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);
        var files = Enumerable.Range(1, 12)
            .Select(number => phone.Add(Newest, $"IMG_{number:0000}.JPG", RealisticFakeIPhone.Jpeg(1000 + number), start.AddMinutes(number)))
            .ToList();
        await using var page = await Page.OpenAsync(library, phone);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        viewModel.IPhoneDestinationFolderPath = library.Destination;
        Assert.Equal(12, viewModel.IPhoneSelectedCount);

        // The cable goes after four files; the import waits, Stop stays, and nothing has to be pressed.
        phone.DisconnectAfterCopies = 4;
        var import = viewModel.ImportIPhoneAsync();
        await WaitUntilAsync(() => viewModel.IsIPhoneImportWaiting);
        Assert.Equal(IPhoneImportState.Importing, viewModel.IPhoneImportState);
        Assert.StartsWith("iPhone disconnected — copying goes on by itself", viewModel.IPhoneImportProgressTitle, StringComparison.Ordinal);
        Assert.True(viewModel.StopIPhoneCommand.CanExecute(null));

        // Plugged in again: every file has another number now (T73a); copying goes on from where it stopped.
        phone.Connected = true;
        phone.Reconnect();
        await import;
        Assert.Equal(IPhoneImportState.Done, viewModel.IPhoneImportState);
        Assert.Equal(ImportOutcome.Copied, viewModel.IPhoneImportOutcome);
        Assert.Equal(12, viewModel.IPhoneImportImportedCount);
        AssertCopiedExactly(library.Destination, files);
    }

    [Fact]
    public async Task After_a_reconnect_each_thumbnail_is_the_files_own_not_the_one_its_old_number_names_now()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone { MonthFolders = true };
        var start = new DateTimeOffset(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);
        for (var number = 1; number <= 10; number++)
        {
            phone.Add(Newest, $"IMG_{number:0000}.JPG", RealisticFakeIPhone.Jpeg(2000 + number), start.AddMinutes(number));
        }

        var scan = await phone.Pipeline(new IPhoneRememberingScanner(phone)).Scanner.ScanFirstAvailableAsync(library.Paths);
        phone.Reconnect();
        var output = IPhoneThumbnailCache.SessionDirectory(scan.ImportSessionId!);
        try
        {
            var request = new IPhoneHelperThumbnailRequest(
                IPhoneHelperThumbnailRequest.CurrentSchemaVersion,
                scan.ImportSessionId!,
                scan.Candidates.Select(candidate => candidate.CandidateId).ToList(),
                output,
                StopFilePath: null,
                MaxBytesPerItem: 0,
                TimeoutSeconds: 30);
            var result = await new IPhonePreviewThumbnailFetcher(new ThumbnailsByFile(phone)).FetchAsync(library.Paths, request);

            Assert.True(result.Ok);
            foreach (var candidate in scan.Candidates)
            {
                var item = phone.Items.Single(entry => entry.Name == candidate.OriginalFilename);
                Assert.Equal(item.Bytes, File.ReadAllBytes(IPhoneThumbnailCache.FileFor(output, candidate.CandidateId)));
            }
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Forget_this_iphone_in_settings_forgets_only_its_list()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 2);
        await using var page = await Page.OpenAsync(library, phone);
        var viewModel = page.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        await viewModel.RefreshKnownIPhonesAsync();
        var row = Assert.Single(viewModel.KnownIPhones);
        Assert.Contains("2,000 files remembered", row.Details.Replace(' ', ','), StringComparison.Ordinal);

        await viewModel.ForgetIPhoneAsync(row);
        Assert.Empty(viewModel.KnownIPhones);
        Assert.Contains(page.Confirmations.Asked, question => question.StartsWith("Forget ", StringComparison.Ordinal));
        Assert.Empty(await new IPhoneMemoryStore(library.Paths).ListDevicesAsync());
        Assert.Equal(2, phone.Items.Select(item => item.Folder).Distinct().Count());
    }

    [Fact]
    public void Two_parts_of_one_import_add_up_and_a_file_copied_in_the_second_part_counts_once()
    {
        var at = DateTimeOffset.UtcNow;
        IPhoneImportItemResult Item(string id, IPhoneImportItemStatus status)
            => new(id, $"{id}.JPG", MediaType.Photo, 10, status);
        var first = new IPhoneImportExecutionResult(
            "s", 5, 2, 0, 0, 0, 0, 0, true, at, at, ["a1", "a2"], [],
            ItemResults: [Item("1", IPhoneImportItemStatus.Imported), Item("2", IPhoneImportItemStatus.Imported)],
            Stopped: true, NotStartedCount: 3, StopReason: IPhoneImportStopReasons.DeviceDisconnected);
        var second = new IPhoneImportExecutionResult(
            "s", 3, 3, 0, 0, 0, 0, 0, true, at, at, ["a3", "a4", "a5"], [],
            ItemResults: [Item("3", IPhoneImportItemStatus.Imported), Item("4", IPhoneImportItemStatus.Imported), Item("5", IPhoneImportItemStatus.Imported)]);

        var merged = LibraryShellViewModel.MergeIPhoneImports(first, second);

        Assert.Equal((5, 5, false, 0), (merged.TotalItems, merged.ImportedCount, merged.Stopped, merged.NotStartedCount));
        Assert.Equal(5, merged.ItemResults!.Count);
        Assert.Equal(5, merged.ImportedAssetIds.Count);
    }

    private static void AssertCopiedExactly(string destination, IReadOnlyList<RealisticFakeIPhone.FakeItem> expected)
    {
        var copied = Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories)
            .Where(path => !Path.GetFileName(path).StartsWith('.'))
            .ToList();
        Assert.Equal(expected.Count, copied.Count);
        foreach (var item in expected)
        {
            var path = Assert.Single(copied, path => string.Equals(Path.GetFileName(path), item.Name, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(item.Bytes, File.ReadAllBytes(path));
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(20), "Timed out waiting.");
            await Task.Delay(20);
        }
    }

    /// <summary>The fake iPhone's "thumbnails" (a file's own bytes), found the way the WPD reader finds them: by file.</summary>
    private sealed class ThumbnailsByFile(RealisticFakeIPhone phone) : IIPhoneThumbnailReader
    {
        public Task<IIPhoneThumbnailSession?> OpenAsync(string? deviceKey, string? deviceName, CancellationToken cancellationToken = default)
            => Task.FromResult<IIPhoneThumbnailSession?>(new Session(phone, phone.OpenReadSession(phone.DeviceId)));

        private sealed class Session(RealisticFakeIPhone phone, IWpdReadSession files) : IIPhoneThumbnailSession
        {
            public byte[]? Read(string objectId, int maxBytes, CancellationToken cancellationToken = default)
                => phone.Items.SingleOrDefault(item => item.ObjectId == objectId)?.Bytes;

            public string? Locate(string? objectId, IPhoneMediaCandidate file, CancellationToken cancellationToken = default)
                => WpdIPhoneMediaTransferService.FindScannedFileAsync(files, objectId ?? "", file, cancellationToken).GetAwaiter().GetResult();

            public void Dispose() => files.Dispose();
        }
    }

    internal sealed class Yes : IUserConfirmationService
    {
        public List<string> Asked { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            Asked.Add(title);
            return true;
        }
    }

    internal sealed class Page : IAsyncDisposable
    {
        private Page(LibraryShellViewModel viewModel, Yes confirmations)
        {
            ViewModel = viewModel;
            Confirmations = confirmations;
        }

        public LibraryShellViewModel ViewModel { get; }

        public Yes Confirmations { get; }

        public static async Task<Page> OpenAsync(IPhoneCampaignStageATests.TestLibrary library, RealisticFakeIPhone phone, TimeProvider? clock = null, TimeSpan? presence = null)
        {
            var (scanner, executor) = phone.Pipeline(new IPhoneRememberingScanner(phone, timeProvider: clock));
            var coordinator = new DesktopLibraryCoordinator(
                iphoneDeviceDetector: new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(phone)),
                iphoneMediaScanner: scanner,
                iphoneImportExecutor: executor);
            var confirmations = new Yes();
            var viewModel = new LibraryShellViewModel(coordinator: coordinator, confirmationService: confirmations)
            {
                IPhonePresenceInterval = presence ?? TimeSpan.FromMilliseconds(50)
            };
            await viewModel.OpenLibraryAsync(library.Paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
            return new Page(viewModel, confirmations);
        }

        public async ValueTask DisposeAsync() => await ViewModel.ShutdownAsync();
    }
}

[CollectionDefinition("Saved list timing", DisableParallelization = true)]
public sealed class SavedListTimingCollection;

/// <summary>
/// D22's promise: a known iPhone's saved list is on screen within a second, 6,000 files or not. Measured away from load:
/// this collection runs with no other test at the same time, the best of up to five tries counts, and around each try
/// the test measures how much the computer is slowing a fixed piece of work right now (other programs, other checks).
/// So the limit is one second of a free computer: on a free computer exactly one second, on a computer running three
/// times slower three seconds. Code that became slower, or that waits, misses it on every try.
/// </summary>
[Collection("Saved list timing")]
public sealed class IPhoneSavedListTimingTests(ITestOutputHelper output)
{
    private const int Tries = 5;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SpinWork = TimeSpan.FromMilliseconds(100);

    [Trait("Category", "Slow")]
    [Trait("Category", "Timing")]
    [Fact]
    public async Task A_known_iphone_of_6000_files_shows_its_saved_list_within_a_second()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 6);
        await using (var first = await IPhoneFastRescanPageTests.Page.OpenAsync(library, phone))
        {
            await first.ViewModel.RefreshIPhoneDevicesAsync();
            await first.ViewModel.ScanIPhoneAsync();
            await first.ViewModel.IPhoneCheckTask;
        }

        var tries = new List<string>();
        var within = false;
        var load = MachineLoad.Start();
        while (tries.Count < Tries && !within)
        {
            phone.Reconnect();
            await using var page = await IPhoneFastRescanPageTests.Page.OpenAsync(library, phone);
            var before = HowMuchSlowerThanFree();
            var timer = Stopwatch.StartNew();
            await page.ViewModel.RefreshIPhoneDevicesAsync();
            var elapsed = timer.Elapsed;
            var slower = Math.Max(before, HowMuchSlowerThanFree());
            Assert.Equal(IPhoneImportState.Reviewed, page.ViewModel.IPhoneImportState);
            Assert.True(page.ViewModel.IPhoneMediaCandidates.Count >= 6000);
            within = elapsed < Limit * slower;
            tries.Add($"{elapsed.TotalMilliseconds:0} ms with the computer {slower:0.0}x slower");
            await page.ViewModel.IPhoneCheckTask;
        }

        output.WriteLine($"Saved list of 6,000 on screen: {string.Join("; ", tries)}");
        Assert.True(within, $"Every try missed the second of a free computer: {string.Join("; ", tries)}. {load.Describe()}");
    }

    /// <summary>The clock time a fixed amount of this thread's processor time takes, against that amount; at least 1.</summary>
    private static double HowMuchSlowerThanFree()
    {
        var thread = GetCurrentThread();
        var start = ThreadCpu(thread);
        var clock = Stopwatch.StartNew();
        while (ThreadCpu(thread) - start < SpinWork)
        {
            Thread.SpinWait(200);
        }

        return Math.Max(1, clock.Elapsed / (ThreadCpu(thread) - start));
    }

    private static TimeSpan ThreadCpu(IntPtr thread)
    {
        GetThreadTimes(thread, out _, out _, out var kernel, out var user);
        return TimeSpan.FromTicks(kernel + user);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);
}
