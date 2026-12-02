using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;

namespace PearlPhotos.Tests;

/// <summary>
/// The check of the iPhone (T73d): a bar instead of a line, in five states, and nothing ticked or imported from a list that
/// isn't finished. Looking, filters and the tiles' size always work. And it never stays locked: every way out is here.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhoneCheckBarTests
{
    private const string Locks = "Import opens when the check ends";

    [Fact]
    public void The_share_is_of_files_and_never_goes_back_when_a_later_run_reads_the_newest_month_again()
    {
        var tally = new IPhoneCheckTally();
        Assert.False(tally.HasFigures);

        // A month of 3 files and one of 532: by months this bar would jump to a half at once.
        tally.Observe(535, 3, 2, 1);
        Assert.Equal(3 / 535d, tally.Share, 6);
        tally.Observe(535, 412, 2, 1);
        Assert.Equal(412, tally.Done);
        Assert.Equal(1, tally.MonthsDone);

        // The next run starts with the newest month again and has what is left after it: the bar holds, then goes on.
        tally.Observe(126, 0, 2, 0);
        Assert.Equal(412, tally.Done);
        tally.Observe(126, 3, 2, 1);
        Assert.Equal(412, tally.Done);
        tally.Observe(126, 100, 2, 1);
        Assert.Equal(535 - 26, tally.Done);
        tally.Observe(126, 126, 2, 2);
        Assert.Equal(1, tally.Share);

        // Scan again's older months: a further pass adds its files; the files read stay read.
        tally.BeginNextPass();
        tally.Observe(100, 0, 3, 0);
        Assert.Equal(535, tally.Done);
        Assert.Equal(635, tally.Total);
        Assert.Equal(5, tally.MonthsTotal);

        tally.Reset();
        Assert.False(tally.HasFigures);
        Assert.Equal(0, tally.Share);
    }

    [Fact]
    public void The_progress_counts_files_inside_a_month_as_they_are_read()
    {
        var progress = new WpdOperationProgress();
        progress.Folders(IPhoneRememberingScanner.PhaseReading, 0, 118, 0, 12_000, 535, 0, 2, 0);
        Assert.Equal(0, progress.Snapshot().FilesRead);
        progress.Mark(WpdOperationProgress.ReadingObjectsStage, "o1", 412);
        var inMonth = progress.Snapshot();
        Assert.Equal((535, 412, 2, 0), (inMonth.FilesToRead, inMonth.FilesRead, inMonth.FoldersToRead, inMonth.FoldersReadNow));

        // The month is done: its files are counted once, not again with the last count of the objects.
        progress.Folders(IPhoneRememberingScanner.PhaseReading, 1, 118, 500, 12_000, 535, 500, 2, 1);
        Assert.Equal(500, progress.Snapshot().FilesRead);
        progress.Mark(WpdOperationProgress.ReadingObjectsStage, "o2", 12);
        Assert.Equal(512, progress.Snapshot().FilesRead);
    }

    [Fact]
    public async Task The_files_of_this_run_reach_the_desktop_through_the_helper_s_progress_file()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"pearl-t73d-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "progress.json");
        var progress = new WpdOperationProgress();
        using var stop = new CancellationTokenSource();
        var reporter = IPhoneScanProgressFile.ReportAsync(path, progress, stop.Token, TimeSpan.FromMilliseconds(20));
        try
        {
            progress.Folders(IPhoneRememberingScanner.PhaseReading, 0, 118, 0, 12_000, 535, 0, 2, 0);
            progress.Mark(WpdOperationProgress.ReadingObjectsStage, "o1", 412);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            IPhoneScanProgress? read = null;
            while (DateTime.UtcNow < deadline && read?.FilesRead != 412)
            {
                await Task.Delay(20);
                read = IPhoneScanProgressFile.TryRead(path);
            }

            Assert.NotNull(read);
            Assert.Equal((535, 412, 2, 0), (read.FilesToRead, read.FilesRead, read.FoldersToRead, read.FoldersReadNow));
        }
        finally
        {
            stop.Cancel();
            await reporter;
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task The_scanner_says_how_many_files_this_run_has_to_read_and_nothing_else_changes()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3);
        var progress = new WpdOperationProgress();
        var scanner = new IPhoneRememberingScanner(phone, progress);
        var device = (await new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(phone)).DetectAsync()).Devices[0];

        await scanner.ScanAsync(library.Paths, device);
        var first = progress.Snapshot();
        Assert.Equal((3000, 3000, 3, 3), (first.FilesToRead, first.FilesRead, first.FoldersToRead, first.FoldersReadNow));

        // Nothing changed: only the newest month is read, and the bar says that, not the whole iPhone.
        phone.Reconnect();
        await scanner.ScanAsync(library.Paths, device);
        var again = progress.Snapshot();
        Assert.Equal((1000, 1000, 1, 1), (again.FilesToRead, again.FilesRead, again.FoldersToRead, again.FoldersReadNow));
    }

    [Fact]
    public async Task While_the_check_runs_nothing_can_be_ticked_or_imported_ticks_stay_and_looking_works_then_all_opens()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 2);
        var viewModel = fixture.ViewModel;
        var tiles = viewModel.IPhonePicker.Shown.Take(3).ToList();
        viewModel.ClickIPhoneTile(tiles[0], shift: false);
        viewModel.ClickIPhoneTile(tiles[1], shift: false);
        await viewModel.FlushIPhoneSelectionAsync();
        var names = new[] { tiles[0].OriginalFilename, tiles[1].OriginalFilename };

        await fixture.PlugInAgainWithAHeldCheckAsync();

        // 1. Not ready yet: a bar without a share; the saved list shows, the ticks too.
        Assert.Equal(IPhoneCheckPhase.Preparing, viewModel.IPhoneCheckPhase);
        Assert.True(viewModel.IsIPhoneCheckBarVisible);
        Assert.True(viewModel.IsIPhoneCheckBarRunning);
        Assert.Equal("Checking", viewModel.IPhoneShowcaseStatusText);
        Assert.Equal(IPhoneStatusTone.Checking, viewModel.IPhoneShowcaseStatusTone);
        Assert.Equal("Waiting for your iPhone to get ready", viewModel.IPhoneCheckBarTitle);
        Assert.Equal("Nothing is read yet", viewModel.IPhoneCheckBarFigures);
        Assert.True(viewModel.StopIPhoneCheckCommand.CanExecute(null));
        Assert.Equal(2, viewModel.IPhoneSelectedCount);
        Assert.Equal($"2 selected · {Locks}", viewModel.IPhonePickerTotalText);
        Assert.Equal("Your ticks stay", viewModel.IPhonePickerDetailText);
        Assert.Equal("Import", viewModel.IPhoneImportButtonText);
        Assert.False(viewModel.IsIPhonePickerDetailWarning);

        // Nothing can be ticked or imported, by any way.
        var tile = viewModel.IPhonePicker.Shown.First(row => !row.IsSelected && row.IsSelectionEnabled);
        var ticked = viewModel.IPhonePicker.Shown.First(row => row.IsSelected);
        viewModel.ClickIPhoneTile(tile, shift: false);
        viewModel.ClickIPhoneTile(ticked, shift: false);
        viewModel.ClickIPhoneTile(tile, shift: true);
        viewModel.MoveIPhoneCurrent(1, 0, extend: true);
        viewModel.ToggleIPhoneGroupCommand.Execute(viewModel.IPhonePicker.Months[0]);
        Assert.False(viewModel.ToggleIPhoneGroupCommand.CanExecute(viewModel.IPhonePicker.Months[0]));
        Assert.False(viewModel.SelectAllIPhoneNewCommand.CanExecute(null));
        Assert.False(viewModel.SelectAllIPhoneWithDuplicatesCommand.CanExecute(null));
        Assert.False(viewModel.ClearIPhoneSelectionCommand.CanExecute(null));
        Assert.False(viewModel.ToggleIPhoneDuplicatesCommand.CanExecute(null));
        Assert.True(viewModel.IsIPhonePickLocked);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        Assert.Equal(2, viewModel.IPhoneSelectedCount);
        Assert.Equal(names.Order(), viewModel.IPhonePicker.Items.Where(row => row.IsSelected).Select(row => row.OriginalFilename).Order());
        Assert.False(viewModel.CanImportIPhone);
        Assert.False(viewModel.ImportIPhoneCommand.CanExecute(null));
        Assert.False(viewModel.ImportIPhoneNewCommand.CanExecute(null));
        Assert.Equal(Locks, viewModel.IPhoneImportBlockReason);

        // Looking works: filters, kinds and the tiles' size.
        viewModel.SetIPhoneFilter(IPhonePickerFilter.New, IPhonePickerKind.Photos);
        Assert.Equal(IPhonePickerFilter.New, viewModel.IPhoneFilter);
        viewModel.SetIPhoneFilter(IPhonePickerFilter.All, IPhonePickerKind.PhotosAndVideos);
        viewModel.IPhoneTileSize = 150;
        viewModel.SetIPhoneGridWidth(1000);
        Assert.Equal(150, viewModel.IPhoneTileSize);

        // 2. Reading: the real share of files, with the month.
        viewModel.ReportIPhoneCheckProgress(new IPhoneScanProgress(0, DateTimeOffset.UtcNow, IPhoneRememberingScanner.PhaseReading, FilesToRead: 535, FilesRead: 412, FoldersToRead: 2, FoldersReadNow: 0));
        Assert.Equal(IPhoneCheckPhase.Reading, viewModel.IPhoneCheckPhase);
        Assert.False(viewModel.IsIPhoneCheckBarRunning);
        Assert.Equal("Checking what changed", viewModel.IPhoneCheckBarTitle);
        Assert.Equal(412 / 535d, viewModel.IPhoneCheckProgressValue, 6);
        Assert.Matches("^412 of 535 files · (month|folder) 1 of 2$", viewModel.IPhoneCheckBarFigures);

        // 3. Done: no bar, Ready, all open, the ticks as they were and nothing else ticked.
        await fixture.ReleaseCheckAsync();
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
        Assert.False(viewModel.IsIPhoneCheckBarVisible);
        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.Equal("Ready", viewModel.IPhoneShowcaseStatusText);
        Assert.Equal(names.Order(), viewModel.IPhoneMediaCandidates.Where(row => row.IsSelected).Select(row => row.OriginalFilename).Order());
        Assert.True(viewModel.SelectAllIPhoneNewCommand.CanExecute(null));
        viewModel.IPhoneDestinationFolderPath = fixture.Library.Destination;
        Assert.True(viewModel.CanImportIPhone);
        Assert.Equal("Import 2 items", viewModel.IPhoneImportButtonText);
        viewModel.ClickIPhoneTile(viewModel.IPhonePicker.Shown.First(row => !row.IsSelected && row.IsSelectionEnabled), shift: false);
        Assert.Equal(3, viewModel.IPhoneSelectedCount);
    }

    [Fact]
    public async Task With_nothing_ticked_the_bottom_says_the_list_can_be_looked_through()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 1);
        await fixture.PlugInAgainWithAHeldCheckAsync();
        Assert.Equal(Locks, fixture.ViewModel.IPhonePickerTotalText);
        Assert.Equal("You can look through the list now", fixture.ViewModel.IPhonePickerDetailText);
        await fixture.ReleaseCheckAsync();
        Assert.Equal("Nothing selected", fixture.ViewModel.IPhonePickerTotalText);
    }

    [Fact]
    public async Task Way_out_Stop_while_reading_opens_all_and_says_the_list_may_miss_files_and_the_next_connection_reads_on()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 2);
        var viewModel = fixture.ViewModel;
        await fixture.PlugInAgainWithAHeldCheckAsync();
        viewModel.ReportIPhoneCheckProgress(new IPhoneScanProgress(0, DateTimeOffset.UtcNow, IPhoneRememberingScanner.PhaseReading, FilesToRead: 535, FilesRead: 100, FoldersToRead: 2));

        viewModel.StopIPhoneCheckCommand.Execute(null);
        await viewModel.IPhoneCheckTask;

        // 5. Stopped: no bar, the words, and ticking and importing open.
        Assert.Equal(IPhoneCheckPhase.Stopped, viewModel.IPhoneCheckPhase);
        Assert.False(viewModel.IsIPhoneCheckBarVisible);
        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.Equal("Stopped", viewModel.IPhoneShowcaseStatusText);
        Assert.Equal(IPhoneStatusTone.Wait, viewModel.IPhoneShowcaseStatusTone);
        Assert.Equal("The check didn't finish, so this list may be missing new files", viewModel.IPhoneScanStatusLine);
        viewModel.IPhoneDestinationFolderPath = fixture.Library.Destination;
        viewModel.ClickIPhoneTile(viewModel.IPhonePicker.Shown.First(row => row.IsSelectionEnabled), shift: false);
        Assert.Equal(1, viewModel.IPhoneSelectedCount);
        Assert.True(viewModel.CanImportIPhone);
        Assert.Null(viewModel.IPhoneImportBlockReason);

        // A look at the iPhone doesn't start it again; plugging it in does.
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneCheckPhase.Stopped, viewModel.IPhoneCheckPhase);
        fixture.Phone.HoldListing = null;
        fixture.Phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
        fixture.Phone.Connected = true;
        fixture.Phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
        Assert.Equal("Ready", viewModel.IPhoneShowcaseStatusText);
    }

    [Fact]
    public async Task Way_out_a_lock_holds_the_bar_goes_on_by_itself_and_Stop_ends_the_wait()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 5);
        phone.LockAfterObjectReads = 3000;
        await using var fixture = await Fixture.OpenAsync(library, phone);
        var viewModel = fixture.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        // 4. Waiting: the bar holds where it was, the words say what to do, the lock stays, Stop is there.
        Assert.Equal(IPhoneCheckPhase.Waiting, viewModel.IPhoneCheckPhase);
        Assert.True(viewModel.IsIPhoneCheckWaiting);
        Assert.True(viewModel.IsIPhoneCheckBarVisible);
        Assert.False(viewModel.IsIPhoneCheckBarRunning);
        Assert.Equal("Waiting", viewModel.IPhoneShowcaseStatusText);
        Assert.Equal("Unlock your iPhone and Pearl goes on", viewModel.IPhoneCheckBarTitle);
        Assert.True(viewModel.IsIPhoneCheckUnfinished);
        Assert.False(viewModel.SelectAllIPhoneNewCommand.CanExecute(null));
        Assert.True(viewModel.StopIPhoneCheckCommand.CanExecute(null));

        // Still locked: a quiet try changes nothing on screen, and nothing opens meanwhile.
        fixture.Phone.HoldListing = new TaskCompletionSource();
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.Equal(IPhoneCheckPhase.Waiting, viewModel.IPhoneCheckPhase);
        Assert.Equal("Unlock your iPhone and Pearl goes on", viewModel.IPhoneCheckBarTitle);
        Assert.True(viewModel.IsIPhoneCheckUnfinished);
        fixture.Phone.HoldListing.SetResult();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneCheckPhase.Waiting, viewModel.IPhoneCheckPhase);

        // Stop ends the wait: all opens, with what was read.
        viewModel.StopIPhoneCheckCommand.Execute(null);
        Assert.Equal(IPhoneCheckPhase.Stopped, viewModel.IPhoneCheckPhase);
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.True(viewModel.SelectAllIPhoneNewCommand.CanExecute(null));
    }

    [Fact]
    public async Task Way_out_unlocking_goes_on_by_itself_to_the_end()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 5);
        phone.LockAfterObjectReads = 3000;
        await using var fixture = await Fixture.OpenAsync(library, phone);
        var viewModel = fixture.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneCheckPhase.Waiting, viewModel.IPhoneCheckPhase);

        phone.LockAfterObjectReads = null;
        phone.Locked = false;
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;

        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
        Assert.Equal(5000, viewModel.IPhoneMediaCandidates.Count);
        Assert.False(viewModel.IsIPhoneCheckUnfinished);
    }

    [Fact]
    public async Task Way_out_reads_that_keep_failing_end_the_check_instead_of_locking_for_good()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 1);
        var viewModel = fixture.ViewModel;
        fixture.Phone.ListingFails = true;
        await fixture.PlugInAgainAsync();
        await viewModel.IPhoneCheckTask;

        // The first failures wait and try again, with Stop there.
        Assert.Equal(IPhoneCheckPhase.Waiting, viewModel.IPhoneCheckPhase);
        Assert.Contains("Pearl couldn't read your iPhone", viewModel.IPhoneCheckBarTitle, StringComparison.Ordinal);
        Assert.True(viewModel.StopIPhoneCheckCommand.CanExecute(null));
        for (var tries = 1; tries < LibraryShellViewModel.IPhoneCheckFailuresAllowed; tries++)
        {
            await viewModel.CheckIPhoneConnectionAsync();
            await viewModel.IPhoneCheckTask;
        }

        Assert.Equal(IPhoneCheckPhase.Stopped, viewModel.IPhoneCheckPhase);
        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.True(viewModel.SelectAllIPhoneNewCommand.CanExecute(null));
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
    }

    [Fact]
    public async Task Way_out_the_cable_pulled_during_the_check_ends_it_and_nothing_stays_locked()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 2);
        var viewModel = fixture.ViewModel;
        await fixture.PlugInAgainWithAHeldCheckAsync();
        Assert.True(viewModel.IsIPhoneCheckUnfinished);

        fixture.Phone.Connected = false;
        fixture.Phone.HoldListing!.SetResult();
        await viewModel.IPhoneCheckTask;
        await viewModel.CheckIPhoneConnectionAsync();

        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
        Assert.Equal(IPhoneImportState.NotConnected, viewModel.IPhoneImportState);
    }

    [Fact]
    public async Task Way_out_another_iphone_starts_its_own_check_and_the_last_ones_end_early_does_not_carry_over()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 2);
        var viewModel = fixture.ViewModel;
        await fixture.PlugInAgainWithAHeldCheckAsync();
        viewModel.StopIPhoneCheckCommand.Execute(null);
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneCheckPhase.Stopped, viewModel.IPhoneCheckPhase);

        fixture.Phone.HoldListing = null;
        fixture.Phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        fixture.Phone.SwapForAnotherIPhone();
        fixture.Phone.Connected = true;
        fixture.Phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;

        // An iPhone Pearl doesn't know waits for Scan: nothing is locked, nothing says "stopped".
        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
        Assert.NotEqual("Stopped", viewModel.IPhoneShowcaseStatusText);
    }

    [Fact]
    public async Task Way_out_leaving_the_page_and_coming_back_changes_nothing_and_the_check_ends_as_usual()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 2);
        var viewModel = fixture.ViewModel;
        await fixture.PlugInAgainWithAHeldCheckAsync();

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        Assert.True(viewModel.IsIPhoneCheckUnfinished);
        await fixture.ReleaseCheckAsync();
        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);

        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
        Assert.True(viewModel.SelectAllIPhoneNewCommand.CanExecute(null));
    }

    [Fact]
    public async Task Way_out_a_first_scan_has_the_same_bar_and_Stop_and_ends_unlocked()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        await using var fixture = await Fixture.OpenAsync(library, IPhoneFastRescanTests.CameraRoll(months: 1));
        var viewModel = fixture.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        fixture.Phone.HoldListing = new TaskCompletionSource();

        var scan = viewModel.ScanIPhoneAsync();

        Assert.Equal(IPhoneImportState.Scanning, viewModel.IPhoneImportState);
        Assert.Equal(IPhoneCheckPhase.Preparing, viewModel.IPhoneCheckPhase);
        Assert.True(viewModel.IsIPhoneCheckBarVisible);
        Assert.Equal("Checking", viewModel.IPhoneShowcaseStatusText);
        Assert.True(viewModel.IsIPhoneCheckUnfinished);
        Assert.True(viewModel.StopIPhoneCheckCommand.CanExecute(null));

        // The scan's report gives it the same figures.
        viewModel.ReportIPhoneScanDetail(new IPhoneScanProgress(0, DateTimeOffset.UtcNow, IPhoneRememberingScanner.PhaseReading, FilesToRead: 1000, FilesRead: 250, FoldersToRead: 1));
        Assert.Equal(IPhoneCheckPhase.Reading, viewModel.IPhoneCheckPhase);
        Assert.Equal("250 of 1,000 files".Replace(",", PearlPhotos.Core.Localization.PearlFormat.Culture.NumberFormat.NumberGroupSeparator, StringComparison.Ordinal), viewModel.IPhoneCheckBarFigures);

        viewModel.StopIPhoneCheckCommand.Execute(null);
        await scan;

        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
        Assert.Equal(IPhoneImportState.ReadyToScan, viewModel.IPhoneImportState);
    }

    [Fact]
    public async Task A_short_listing_locks_until_plugging_in_again_and_the_second_short_one_opens_all()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 4);
        var viewModel = fixture.ViewModel;
        var phone = fixture.Phone;
        phone.HiddenFolders.UnionWith(phone.Items.Select(item => item.Folder).Distinct().Order().Skip(1).Take(2));
        phone.ListsPartly = true;
        phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;

        // Asked to plug in again: the check isn't over.
        Assert.Equal(IPhoneWait.Replug, viewModel.IPhoneWaitingFor);
        Assert.True(viewModel.IsIPhoneCheckUnfinished);
        Assert.Equal(IPhoneCheckPhase.Waiting, viewModel.IPhoneCheckPhase);
        Assert.StartsWith("It looks like", viewModel.IPhoneCheckBarTitle, StringComparison.Ordinal);
        Assert.False(viewModel.SelectAllIPhoneNewCommand.CanExecute(null));

        // No Stop, no bar, no figures; the chip says it; ticks and Import closed; nothing is asked of the iPhone (T80).
        Assert.True(viewModel.IsIPhoneShortListingWait);
        Assert.False(viewModel.StopIPhoneCheckCommand.CanExecute(null));
        Assert.False(viewModel.ScanIPhoneCommand.CanExecute(null));
        Assert.False(viewModel.IsIPhoneCheckBarProgressVisible);
        Assert.Equal("", viewModel.IPhoneCheckBarFigures);
        Assert.Equal("Not all shown", viewModel.IPhoneShowcaseStatusText);
        Assert.True(viewModel.IsIPhonePickLocked);
        Assert.True(viewModel.IPhoneThumbnails.IsPaused);
        viewModel.IPhoneDestinationFolderPath = fixture.Library.Destination;
        var tile = viewModel.IPhonePicker.Shown.First(row => row.IsSelectionEnabled);
        viewModel.ClickIPhoneTile(tile, shift: false);
        Assert.False(viewModel.CanImportIPhone);
        Assert.Equal("Import opens after you plug it in again", viewModel.IPhoneImportBlockReason);

        // Short again: what it gave is shown, and that was the check: all open, the tiles marked.
        phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        phone.Connected = true;
        phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;

        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
        Assert.True(viewModel.IsIPhoneCheckStripVisible);
        Assert.StartsWith("Your iPhone showed only part of its photos again", viewModel.IPhoneCheckLine, StringComparison.Ordinal);
        Assert.Contains(viewModel.IPhoneMediaCandidates, row => row.IsNotShownOnIPhone);
        Assert.True(viewModel.SelectAllIPhoneNewCommand.CanExecute(null));
        Assert.False(viewModel.IsIPhoneShortListingWait);
        Assert.True(viewModel.IsIPhoneCheckBarProgressVisible);
        Assert.False(viewModel.IPhoneThumbnails.IsPaused);
        viewModel.ClickIPhoneTile(viewModel.IPhonePicker.Shown.First(row => row.IsSelectionEnabled), shift: false);
        Assert.True(viewModel.CanImportIPhone);
    }

    [Fact]
    public async Task A_short_listing_has_no_Stop_and_plugging_in_again_with_a_whole_list_goes_on_as_usual()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 4);
        var viewModel = fixture.ViewModel;
        fixture.Phone.HiddenFolders.UnionWith(fixture.Phone.Items.Select(item => item.Folder).Distinct().Order().Skip(1).Take(2));
        fixture.Phone.ListsPartly = true;
        fixture.Phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.True(viewModel.IsIPhoneCheckUnfinished);
        Assert.False(viewModel.StopIPhoneCheckCommand.CanExecute(null));

        // Another page is always open, and coming back it is the same.
        viewModel.NavigateToPage(LibraryShellViewModel.LibraryPage);
        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
        for (var wait = 0; wait < 200 && viewModel.IsBusy; wait++)
        {
            await Task.Delay(20);
        }

        Assert.True(viewModel.IsIPhoneShortListingWait);
        Assert.True(viewModel.IPhoneThumbnails.IsPaused);

        fixture.Phone.ListsPartly = false;
        fixture.Phone.HiddenFolders.Clear();
        fixture.Phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        fixture.Phone.Connected = true;
        fixture.Phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;

        Assert.False(viewModel.IsIPhoneShortListingWait);
        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.False(viewModel.IPhoneThumbnails.IsPaused);
    }

    [Fact]
    public async Task Waiting_for_an_unlock_keeps_its_Stop_and_its_bar_with_or_without_figures()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 2);
        var viewModel = fixture.ViewModel;
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Waiting, 0, 0, 0, 0, []);
        Assert.Equal(IPhoneCheckPhase.Waiting, viewModel.IPhoneCheckPhase);
        Assert.True(viewModel.IsIPhoneCheckWaiting);
        Assert.False(viewModel.IsIPhoneShortListingWait);
        Assert.True(viewModel.IsIPhoneCheckBarProgressVisible);
        Assert.True(viewModel.StopIPhoneCheckCommand.CanExecute(null));
    }

    [Fact]
    public void A_copied_file_reported_twice_is_one_picture_in_the_result()
    {
        // Seen on the 15 Pro (T73e): 5 different files copied, the result showed the same picture twice.
        var paths = new List<string>();
        foreach (var path in new[] { "a.avif", "b.avif", "b.avif", "B.AVIF", "c.avif" })
        {
            LibraryShellViewModel.AddIPhoneResultFile(paths, path);
        }

        Assert.Equal(["a.avif", "b.avif", "c.avif"], paths);
    }

    [Fact]
    public async Task Plugging_in_a_known_iphone_never_says_the_scan_failed_on_the_way_to_its_list()
    {
        // Seen on the 15 Pro (T73e): "Scan failed" for a moment before the saved list came.
        await using var fixture = await Fixture.ScannedAsync(months: 2);
        var viewModel = fixture.ViewModel;
        fixture.Phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();

        var seen = new List<IPhoneImportState>();
        viewModel.PropertyChanged += (_, _) => seen.Add(viewModel.IPhoneImportState);
        fixture.Phone.Connected = true;
        fixture.Phone.Reconnect();
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;

        Assert.Contains(IPhoneImportState.Reviewed, seen);
        Assert.DoesNotContain(IPhoneImportState.ScanFailed, seen);
    }

    [Fact]
    public async Task Thumbnails_wait_while_pearl_waits_for_an_unlock_so_the_next_try_is_not_kept_behind_them()
    {
        // Seen on the 15 Pro (T73e): after an unlock thumbnails came, and the next try at reading waited 84 s behind them.
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = IPhoneFastRescanTests.CameraRoll(months: 3);
        phone.LockAfterObjectReads = 1000;
        await using var fixture = await Fixture.OpenAsync(library, phone);
        var viewModel = fixture.ViewModel;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneWait.Locked, viewModel.IPhoneWaitingFor);
        Assert.True(viewModel.IPhoneThumbnails.IsPaused);

        // A quiet try runs: thumbnails still wait.
        fixture.Phone.HoldListing = new TaskCompletionSource();
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.True(viewModel.IPhoneThumbnails.IsPaused);
        fixture.Phone.HoldListing.SetResult();
        await viewModel.IPhoneCheckTask;

        // Unlocked, and read to the end: their turn.
        phone.LockAfterObjectReads = null;
        phone.Locked = false;
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.False(viewModel.IPhoneThumbnails.IsPaused);
    }

    [Fact]
    public async Task Stop_ends_scan_again_for_good_and_the_next_connection_reads_only_what_changed()
    {
        // Seen on the 15 Pro (T73e): Stop, plug in again, and after the quick check every month was being read once more.
        await using var fixture = await Fixture.ScannedAsync(months: 3);
        var viewModel = fixture.ViewModel;
        fixture.Phone.ColdReadCost = TimeSpan.FromMilliseconds(1);
        fixture.Phone.Reconnect();
        await viewModel.ScanIPhoneAsync();
        Assert.True(viewModel.IsIPhoneCheckUnfinished);
        viewModel.StopIPhoneCheckCommand.Execute(null);
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneCheckPhase.Stopped, viewModel.IPhoneCheckPhase);

        fixture.Phone.Connected = false;
        await viewModel.CheckIPhoneConnectionAsync();
        fixture.Phone.ColdReadCost = TimeSpan.Zero;
        fixture.Phone.Connected = true;
        fixture.Phone.Reconnect();
        var before = fixture.Phone.ColdObjectReads;
        await viewModel.CheckIPhoneConnectionAsync();
        await viewModel.IPhoneCheckTask;

        Assert.Equal(1000, fixture.Phone.ColdObjectReads - before);
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
    }

    [Fact]
    public async Task Scan_again_over_a_list_stays_locked_through_its_older_months_with_no_line_about_the_background()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 3);
        var viewModel = fixture.ViewModel;
        await viewModel.ScanIPhoneAsync();
        var seen = new List<bool>();
        viewModel.PropertyChanged += (_, _) => seen.Add(viewModel.IsIPhoneCheckUnfinished || viewModel.IPhoneImportState != IPhoneImportState.Reviewed);
        Assert.True(viewModel.IsIPhoneCheckUnfinished);
        Assert.DoesNotContain("older months", viewModel.IPhoneCheckLine, StringComparison.Ordinal);
        await viewModel.IPhoneCheckTask;
        Assert.False(viewModel.IsIPhoneCheckUnfinished);
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);

        var source = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "ViewModels", "LibraryShellViewModel.IPhoneMemory.cs"));
        Assert.DoesNotContain("Checking older months in the background\"", source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_copy_that_runs_keeps_its_own_bar_and_is_not_interrupted()
    {
        await using var fixture = await Fixture.ScannedAsync(months: 1);
        var viewModel = fixture.ViewModel;
        viewModel.IPhoneDestinationFolderPath = fixture.Library.Destination;
        viewModel.ClickIPhoneTile(viewModel.IPhonePicker.Shown.First(row => row.IsSelectionEnabled), shift: false);
        await viewModel.ImportIPhoneAsync();

        Assert.Equal(IPhoneImportState.Done, viewModel.IPhoneImportState);
        Assert.Equal(1, viewModel.IPhoneImportImportedCount);
        Assert.Equal(IPhoneCheckPhase.None, viewModel.IPhoneCheckPhase);
    }

    [Fact]
    public void The_page_has_one_bar_with_Stop_on_the_scan_and_over_the_list_and_Select_all_follows_the_lock()
    {
        var view = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Views", "IPhoneImportView.xaml"));
        Assert.Equal(2, view.Split("ContentTemplate=\"{StaticResource IPhoneCheckBarTemplate}\"").Length - 1);
        Assert.Contains("IsHeld=\"{Binding IsIPhoneCheckWaiting, Mode=OneWay}\"", view, StringComparison.Ordinal);
        Assert.Contains("IsIndeterminate=\"{Binding IsIPhoneCheckBarRunning, Mode=OneWay}\"", view, StringComparison.Ordinal);
        Assert.Contains("IsEnabled=\"{Binding IsIPhonePickOpen}\"", view, StringComparison.Ordinal);
        Assert.Contains("DataContext.IsIPhonePickLocked", view, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "PearlPhotos.Desktop")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private IPhoneCampaignStageATests.TestLibrary? owned;

        private Fixture(IPhoneCampaignStageATests.TestLibrary library, RealisticFakeIPhone phone, LibraryShellViewModel viewModel)
        {
            Library = library;
            Phone = phone;
            ViewModel = viewModel;
        }

        public IPhoneCampaignStageATests.TestLibrary Library { get; }

        public RealisticFakeIPhone Phone { get; }

        public LibraryShellViewModel ViewModel { get; }

        public static async Task<Fixture> OpenAsync(IPhoneCampaignStageATests.TestLibrary library, RealisticFakeIPhone phone)
        {
            var (scanner, executor) = phone.Pipeline(new IPhoneRememberingScanner(phone));
            var coordinator = new DesktopLibraryCoordinator(
                iphoneDeviceDetector: new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(phone)),
                iphoneMediaScanner: scanner,
                iphoneImportExecutor: executor);
            var viewModel = new LibraryShellViewModel(coordinator: coordinator, confirmationService: new Yes())
            {
                // The test takes the presence watch's looks itself, one at a time.
                IPhonePresenceInterval = TimeSpan.Zero,
                IPhoneLockedRetry = TimeSpan.Zero
            };
            await viewModel.OpenLibraryAsync(library.Paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
            return new Fixture(library, phone, viewModel);
        }

        /// <summary>A page with a list on it, the check finished.</summary>
        public static async Task<Fixture> ScannedAsync(int months)
        {
            var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
            var phone = IPhoneFastRescanTests.CameraRoll(months);
            var fixture = await OpenAsync(library, phone);
            fixture.owned = library;
            await fixture.ViewModel.RefreshIPhoneDevicesAsync();
            await fixture.ViewModel.ScanIPhoneAsync();
            await fixture.ViewModel.IPhoneCheckTask;
            Assert.False(fixture.ViewModel.IsIPhoneCheckUnfinished);
            return fixture;
        }

        /// <summary>The cable out and in: the saved list at once, with its ticks, and the check starts (held by the phone's HoldListing).</summary>
        public async Task PlugInAgainAsync()
        {
            var failing = Phone.ListingFails;
            Phone.ListingFails = false;
            Phone.Connected = false;
            await ViewModel.CheckIPhoneConnectionAsync();
            Phone.Connected = true;
            Phone.Reconnect();
            Phone.ListingFails = failing;
            await ViewModel.CheckIPhoneConnectionAsync();
        }

        public async Task PlugInAgainWithAHeldCheckAsync()
        {
            Phone.HoldListing = new TaskCompletionSource();
            await PlugInAgainAsync();
            Assert.False(ViewModel.IPhoneCheckTask.IsCompleted);
        }

        public async Task ReleaseCheckAsync()
        {
            Phone.HoldListing!.SetResult();
            Phone.HoldListing = null;
            await ViewModel.IPhoneCheckTask;
        }

        public async ValueTask DisposeAsync()
        {
            Phone.HoldListing?.TrySetResult();
            Phone.HoldListing = null;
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
