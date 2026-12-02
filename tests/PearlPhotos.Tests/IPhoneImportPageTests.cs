using System.Text.RegularExpressions;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// iPhone Import's page (T32b) on a pretend iPhone, through the real scanner and the real import executor (Staging,
/// verification, SHA-256, the duplicate policy): its states in order, the one button of each and why it is disabled,
/// nothing selected after a scan, an incomplete scan blocking the import until "I understand", no import without a
/// folder or without the confirmation, Stop after the current item, and a result that says what failed and what to do.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhoneImportPageTests
{
    [Fact]
    public async Task The_page_goes_from_no_iphone_to_a_scanned_grid_with_one_button_per_state()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;

        Assert.Equal(IPhoneImportState.NotConnected, viewModel.IPhoneImportState);
        Assert.Equal("Check for iPhone", viewModel.IPhoneStartText);
        Assert.True(viewModel.IsIPhoneStartVisible);
        Assert.False(viewModel.IsIPhoneBarVisible);
        Assert.False(viewModel.IsIPhoneDeviceStripVisible);
        Assert.True(viewModel.IPhoneStartCommand.CanExecute(null));

        fixture.Phone.State = FakePhone.Connection.Locked;
        await viewModel.RefreshIPhoneDevicesAsync();
        Assert.Equal(IPhoneImportState.NotReady, viewModel.IPhoneImportState);
        Assert.Equal("Check again", viewModel.IPhoneStartText);
        Assert.Equal("Locked", viewModel.IPhoneDeviceStatusText);
        Assert.False(viewModel.IsIPhoneDeviceReady);
        Assert.True(viewModel.IsIPhoneDeviceStripVisible);

        fixture.Phone.State = FakePhone.Connection.Ready;
        viewModel.IPhoneStartCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.IPhoneImportState == IPhoneImportState.ReadyToScan);
        Assert.Equal("Scan iPhone", viewModel.IPhoneStartText);
        Assert.Equal("Ready", viewModel.IPhoneDeviceStatusText);
        Assert.True(viewModel.IsIPhoneDeviceReady);
        Assert.False(viewModel.IsIPhoneBarVisible);

        // Scanning: the bar with Stop and nothing else; the start's button is gone.
        fixture.Phone.Hold = new TaskCompletionSource();
        var scan = viewModel.ScanIPhoneAsync();
        Assert.Equal(IPhoneImportState.Scanning, viewModel.IPhoneImportState);
        Assert.False(viewModel.IsIPhoneStartVisible);
        Assert.True(viewModel.IsIPhoneBarVisible);
        Assert.StartsWith("Looking at your iPhone…", viewModel.IPhoneScanningTitle, StringComparison.Ordinal);
        Assert.Equal("Nothing is copied while Pearl looks.", viewModel.IPhoneBarText);
        Assert.True(viewModel.StopIPhoneCommand.CanExecute(null));
        fixture.Phone.Hold.SetResult();
        await scan;

        // Reviewed: nothing is chosen for you, and Import says why it can't be used yet.
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        Assert.True(viewModel.IsIPhoneGridVisible);
        Assert.True(viewModel.IsIPhoneBarVisible);
        Assert.Equal(0, viewModel.IPhoneSelectedCount);
        Assert.All(viewModel.IPhoneMediaCandidates, row => Assert.False(row.IsSelected));
        Assert.Equal(0, await SelectedInDatabaseAsync(fixture));
        Assert.False(viewModel.CanImportIPhone);
        Assert.Equal("Select items to import", viewModel.IPhoneImportBlockReason);
        Assert.Equal("Select items to import", viewModel.IPhoneBarText);
        Assert.Equal("Import", viewModel.IPhoneImportButtonText);
        Assert.Equal("Nothing selected", viewModel.IPhonePickerTotalText);
        Assert.Equal("Tick photos, a day or a month", viewModel.IPhonePickerDetailText);
        Assert.False(viewModel.ImportIPhoneCommand.CanExecute(null));

        // When the scan finished; what a scan is (what Windows showed, not Apple Photos or iCloud) is the tooltip (T55, I12).
        Assert.StartsWith("Scanned ", viewModel.IPhoneScanStatusLine, StringComparison.Ordinal);
        Assert.DoesNotContain("what Windows showed", viewModel.IPhoneScanStatusLine, StringComparison.Ordinal);
        Assert.Contains("everything Windows showed Pearl", viewModel.IPhoneScanStatusToolTip, StringComparison.Ordinal);
        // Found counts items as the library does (T34): the Live Photo's two files are one item.
        Assert.Equal(viewModel.IPhoneMediaCandidates.Count - 1, viewModel.IPhoneFoundCount);
        Assert.Contains("everything Windows showed Pearl from this iPhone over USB", viewModel.IPhoneScanStatusToolTip, StringComparison.Ordinal);
        Assert.Contains("iCloud", viewModel.IPhoneScanStatusToolTip, StringComparison.Ordinal);
        Assert.False(viewModel.IsIPhonePartialAcknowledgeVisible);

        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        Assert.Equal("Choose where to save", viewModel.IPhoneImportBlockReason);
        Assert.False(viewModel.CanImportIPhone);

        viewModel.IPhoneDestinationFolderPath = fixture.Destination;
        Assert.Null(viewModel.IPhoneImportBlockReason);
        Assert.True(viewModel.CanImportIPhone);
        Assert.Equal($"Import {viewModel.IPhoneSelectedCount} items", viewModel.IPhoneImportButtonText);
        Assert.StartsWith($"{viewModel.IPhoneSelectedCount} selected · ", viewModel.IPhoneBarText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Filters_and_selection_never_include_what_cannot_be_imported()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        await fixture.ScanAsync();

        var unreadable = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0005.JPG");
        Assert.Equal(IPhoneCandidateCategory.CantImport, unreadable.Category);
        Assert.False(unreadable.IsSelectionEnabled);
        unreadable.IsSelected = true;
        Assert.False(unreadable.IsSelected);
        Assert.True(unreadable.ToolTip.Contains("Can't copy", StringComparison.Ordinal), unreadable.ToolTip);

        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.AllEligible);
        Assert.False(unreadable.IsSelected);
        Assert.DoesNotContain(unreadable.CandidateId, await SelectedIdsAsync(fixture));

        // It can't be read (not an iCloud stub): the filter says "Can't copy", not "Only in iCloud".
        viewModel.SetIPhoneFilter(IPhonePickerFilter.CantCopy, IPhonePickerKind.PhotosAndVideos);
        Assert.Equal([unreadable], Tiles(viewModel));
        Assert.Equal(1, viewModel.IPhoneCantImportCount);
        Assert.Equal("Can't copy", viewModel.IPhoneCantCopyLabel);
        Assert.Equal("Can't copy", unreadable.StateTag);
        viewModel.SetIPhoneFilter(IPhonePickerFilter.New, IPhonePickerKind.PhotosAndVideos);
        Assert.All(Tiles(viewModel), row => Assert.Equal(IPhoneCandidateCategory.New, row.Category));
        // Videos: the plain video only; a Live Photo's motion is part of its photo (T34).
        viewModel.SetIPhoneFilter(IPhonePickerFilter.All, IPhonePickerKind.Videos);
        Assert.Equal(["IMG_0003.MOV"], Tiles(viewModel).Select(row => row.OriginalFilename));
        viewModel.SetIPhoneFilter(IPhonePickerFilter.All, IPhonePickerKind.PhotosAndVideos);
        // Every file has a tile except the Live Photo's motion, which shares its photo's tile.
        Assert.Equal(viewModel.IPhoneMediaCandidates.Count - 1, Tiles(viewModel).Count);
        Assert.Equal(viewModel.IPhoneFoundCount, Tiles(viewModel).Count);
        Assert.Equal($"{viewModel.IPhoneFoundCount} found · {viewModel.IPhoneNewCount} new · 0 already in library · 1 can't copy", viewModel.IPhoneCountsLine);

        // Rows hold as many tiles as fit the width, stretched to fill it.
        viewModel.IPhoneTileSize = 132;
        viewModel.SetIPhoneGridWidth(4 * (132 + LibraryShellViewModel.IPhoneTileGap));
        Assert.All(viewModel.IPhonePickerRows.OfType<IPhonePickerTileRow>().SkipLast(1), row => Assert.Equal(4, row.Tiles.Count));
        Assert.All(viewModel.IPhonePickerRows.OfType<IPhonePickerTileRow>(), row => Assert.Equal(132, row.TileSize));
    }

    [Fact]
    public async Task A_Live_Photo_is_chosen_whole_and_videos_follow_include_videos()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        await fixture.ScanAsync();

        var still = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0002.HEIC");
        var motion = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0002.MOV");
        var video = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0003.MOV");
        Assert.Equal("LIVE", still.Badge);
        Assert.Equal("LIVE", motion.Badge);
        Assert.Equal("Photo and motion are copied together.", still.BadgeToolTip);
        // A video has no badge of its own: its tile has the play mark (and its length when the iPhone tells it).
        Assert.Null(video.Badge);
        Assert.True(video.ShowsVideoPlaceholder);
        Assert.False(still.ShowsVideoPlaceholder);
        Assert.Null(viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0001.JPG").Badge);

        // One tile for the Live Photo (T34): the photo stands for it, the motion has no tile of its own.
        var tiles = Tiles(viewModel);
        Assert.Contains(still, tiles);
        Assert.DoesNotContain(motion, tiles);
        Assert.Equal(viewModel.IPhoneMediaCandidates.Count - 1, tiles.Count);

        // Ticking the photo ticks its motion too (and both are saved as selected); it is one item.
        viewModel.ClickIPhoneTile(still, shift: false);
        Assert.Equal(1, viewModel.IPhoneSelectedCount);
        await viewModel.FlushIPhoneSelectionAsync();
        Assert.True(motion.IsSelected);
        Assert.Equal(new[] { motion.CandidateId, still.CandidateId }.Order(StringComparer.Ordinal), (await SelectedIdsAsync(fixture)).Order(StringComparer.Ordinal));

        // Photos only: the day's box ticks the photos it shows (the Live Photo with its motion), not the plain video.
        viewModel.SetIPhoneFilter(IPhonePickerFilter.All, IPhonePickerKind.Photos);
        var day = viewModel.IPhonePickerRows.OfType<IPhonePickerGroup>().First(group => !group.IsMonth);
        viewModel.ToggleIPhoneGroupCommand.Execute(day);
        Assert.True(still.IsSelected);
        Assert.True(motion.IsSelected);
        Assert.False(video.IsSelected);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        Assert.True(video.IsSelected);
    }

    [Fact]
    public async Task An_incomplete_scan_blocks_the_import_until_I_understand()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        fixture.Phone.Partial = true;
        await fixture.ScanAsync();
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        viewModel.IPhoneDestinationFolderPath = fixture.Destination;

        Assert.True(viewModel.IsIPhoneScanPartial);
        Assert.StartsWith("Scan stopped early ", viewModel.IPhoneScanStatusLine, StringComparison.Ordinal);
        Assert.True(viewModel.IsIPhonePartialAcknowledgeVisible);
        Assert.Contains("Some photos may be missing from this list", viewModel.IPhonePartialText, StringComparison.Ordinal);
        Assert.Equal("Confirm the incomplete scan", viewModel.IPhoneImportBlockReason);
        Assert.False(viewModel.CanImportIPhone);
        Assert.False(viewModel.ImportIPhoneCommand.CanExecute(null));

        // Even called directly, nothing is copied.
        await viewModel.ImportIPhoneAsync();
        Assert.Empty(fixture.Phone.Transferred);
        Assert.Empty(fixture.Confirmations.Asked.Where(asked => asked.Title.StartsWith("Import ", StringComparison.Ordinal)));

        fixture.Confirmations.Answer = false;
        viewModel.AcknowledgePartialIPhoneScanCommand.Execute(null);
        await WaitUntilAsync(() => fixture.Confirmations.Asked.Count > 0 && !viewModel.IsBusy);
        Assert.False(viewModel.IPhonePartialImportAcknowledged);

        fixture.Confirmations.Answer = true;
        viewModel.AcknowledgePartialIPhoneScanCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.IPhonePartialImportAcknowledged);
        Assert.Null(viewModel.IPhoneImportBlockReason);
        Assert.False(viewModel.IsIPhonePartialAcknowledgeVisible);
        Assert.Contains("You chose to import from this incomplete list", viewModel.IPhonePartialText, StringComparison.Ordinal);
        // The question before it, in plain words (T55, I2): why the list is short, never a code.
        var incomplete = fixture.Confirmations.Asked.Last(asked => asked.Title == "Copy from an incomplete list?");
        Assert.Contains(("Copy from this list", ConfirmationKind.Normal), fixture.Confirmations.Verbs);
        Assert.StartsWith("Pearl stopped before it reached every folder on the iPhone.", incomplete.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(viewModel.IPhoneScanTerminationReason!, incomplete.Message, StringComparison.Ordinal);
        Assert.True(viewModel.CanImportIPhone);

        await viewModel.ImportIPhoneAsync();
        var (title, message) = fixture.Confirmations.Asked[^1];
        Assert.StartsWith("Import ", title, StringComparison.Ordinal);
        Assert.Contains("Pearl didn't see everything on this iPhone: only the items you chose are copied", message, StringComparison.Ordinal);
        Assert.DoesNotContain(viewModel.IPhoneScanTerminationReason!, message, StringComparison.Ordinal);
        Assert.Equal(IPhoneImportState.Done, viewModel.IPhoneImportState);
    }

    [Fact]
    public async Task Without_a_folder_or_the_confirmation_nothing_is_copied()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        await fixture.ScanAsync();
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);

        // No folder: no import, no question.
        await viewModel.ImportIPhoneAsync();
        Assert.Empty(fixture.Phone.Transferred);
        Assert.Empty(fixture.Confirmations.Asked);

        // Declined: nothing copied, still choosing.
        viewModel.IPhoneDestinationFolderPath = fixture.Destination;
        fixture.Confirmations.Answer = false;
        await viewModel.ImportIPhoneAsync();
        Assert.Empty(fixture.Phone.Transferred);
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
        Assert.Empty(Directory.EnumerateFiles(fixture.Destination, "*", SearchOption.AllDirectories));

        var (title, message) = fixture.Confirmations.Asked.Single();
        var count = viewModel.IPhoneSelectedCount;
        Assert.Equal($"Import {count} items from Test iPhone?", title);
        // The Pearl dialog (T66): its button imports by name; its lines say what, where, what is skipped, the iPhone untouched.
        Assert.Equal(($"Import {count} items", ConfirmationKind.Normal), fixture.Confirmations.Verbs.Single());
        Assert.StartsWith($"{count} items · ", message, StringComparison.Ordinal);
        Assert.Contains($"To {LibraryShellViewModel.ShortenPathMiddle(fixture.Destination, 60)} · Pearl adds this folder to your library", message, StringComparison.Ordinal);
        Assert.Contains("Already in your library — skipped", message, StringComparison.Ordinal);
        Assert.Contains("Your iPhone is only read, never changed. Each copy is checked before it is added", message, StringComparison.Ordinal);
        foreach (var jargon in new[] { "SHA-256", "staging", "DepthLimit", "Incomplete scan", "Items:", "Save to:" })
        {
            Assert.DoesNotContain(jargon, message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Import_shows_progress_and_ends_with_failures_their_reasons_and_what_to_do()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        await fixture.ScanAsync();
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        viewModel.IPhoneDestinationFolderPath = fixture.Destination;
        var selected = viewModel.IPhoneSelectedCount;

        // While copying: the progress state, Stop, the bar's reminder.
        var states = new List<IPhoneImportState>();
        fixture.Phone.OnTransfer = _ => states.Add(viewModel.IPhoneImportState);
        await viewModel.ImportIPhoneAsync();
        Assert.All(states, state => Assert.Equal(IPhoneImportState.Importing, state));
        Assert.NotEmpty(states);

        Assert.Equal(IPhoneImportState.Done, viewModel.IPhoneImportState);
        Assert.False(viewModel.IsIPhoneBarVisible);
        Assert.True(viewModel.IsIPhoneResultPartial);
        Assert.False(viewModel.IsIPhoneResultFailed);
        var imported = selected - 1;
        // A result with a failure says so (T55, I10): not a green check, the title names the failure, Show which, Scan again.
        Assert.Equal(ImportOutcome.WithProblems, viewModel.IPhoneImportOutcome);
        Assert.False(viewModel.IsIPhoneResultSuccess);
        Assert.True(viewModel.IsIPhoneResultProblem);
        Assert.Equal($"{imported} copied · 1 couldn't be copied", viewModel.IPhoneResultTitle);
        Assert.Equal(
            // T65: the failure is said once, by its figure with Show which; the line under the title only says where to.
            $"Saved to {LibraryShellViewModel.ShortenPathMiddle(fixture.Destination, 40)} · from Test iPhone · your iPhone wasn't changed",
            viewModel.IPhoneResultSubtitle);
        Assert.Equal("Not all copied", viewModel.IPhoneShowcaseStatusText);
        Assert.Equal(IPhoneStatusTone.Wait, viewModel.IPhoneShowcaseStatusTone);
        Assert.StartsWith("Copied today ", viewModel.IPhoneShowcaseLine, StringComparison.Ordinal);
        Assert.Equal(
            [new ImportResultStat($"{imported}", "Copied"), new ImportResultStat("0", "Already in library"), new ImportResultStat("1", "Couldn't copy", IsWarning: true, HasDetails: true)],
            viewModel.IPhoneResultStats);
        Assert.Equal("1 item couldn't be copied.", viewModel.IPhoneFailureText);
        // T133: one line for each reason, with how many and the names.
        Assert.Equal(["May be stored only in iCloud — 1: IMG_0004.JPG"], viewModel.IPhoneImportItemResults);
        Assert.Contains("On the iPhone: Settings › Photos › Download and Keep Originals. Then scan again.", viewModel.IPhoneImportRecoveryActions);
        Assert.True(viewModel.HasIPhoneRecoveryActions);
        // Only in iCloud (I9): how many, and what to do, on a line of their own; not hidden in Show which.
        Assert.Equal("1 item is probably only in iCloud, not on the iPhone. On the iPhone, choose Settings › Photos › Download and Keep Originals, then scan again.", viewModel.IPhoneICloudText);
        Assert.True(viewModel.HasIPhoneICloudText);
        Assert.False(viewModel.HasIPhoneImportWarningBanner);
        Assert.Equal("Scan again", viewModel.IPhoneDoneNextText);
        Assert.Equal(imported, viewModel.IPhoneResultSamples.Count);
        Assert.All(viewModel.IPhoneResultSamples.Cast<ImportPreviewItem>(), item => Assert.StartsWith(fixture.Destination, item.Path, StringComparison.OrdinalIgnoreCase));

        viewModel.ToggleIPhoneResultDetailsCommand.Execute(null);
        Assert.True(viewModel.IsIPhoneResultDetailsOpen);

        // Import more: back to the grid, nothing selected, what was imported is in the library and can't be chosen.
        viewModel.IPhoneImportMoreCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.IPhoneImportState == IPhoneImportState.Reviewed && !viewModel.IsBusy);
        Assert.Equal(0, viewModel.IPhoneSelectedCount);
        var first = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0001.JPG");
        Assert.Equal(IPhoneCandidateCategory.InLibrary, first.Category);
        Assert.False(first.IsSelectionEnabled);
        var failed = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0004.JPG");
        Assert.Equal(IPhoneCandidateCategory.CantImport, failed.Category);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.AllEligible);
        Assert.Equal(0, viewModel.IPhoneSelectedCount);

    }

    [Fact]
    public async Task Stop_during_the_import_finishes_the_current_item_and_keeps_what_was_copied()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        await fixture.ScanAsync();
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        viewModel.IPhoneDestinationFolderPath = fixture.Destination;
        var selected = viewModel.IPhoneSelectedCount;

        // Stop is pressed while the second item is being copied.
        fixture.Phone.OnTransfer = name =>
        {
            if (fixture.Phone.Transferred.Count == 2)
            {
                Assert.True(viewModel.StopIPhoneCommand.CanExecute(null));
                viewModel.StopIPhoneCommand.Execute(null);
                Assert.Equal("Stopping…", viewModel.IPhoneStopText);
                Assert.False(viewModel.StopIPhoneCommand.CanExecute(null));
            }
        };
        await viewModel.ImportIPhoneAsync();

        Assert.Equal(2, fixture.Phone.Transferred.Count);
        Assert.Equal(IPhoneImportState.Done, viewModel.IPhoneImportState);
        // A stop is neutral and says what is left (T55, I4); its way on is Continue (I5).
        var left = selected - 2;
        Assert.Equal($"Import stopped · 2 copied, {left} left", viewModel.IPhoneResultTitle);
        Assert.Equal(ImportOutcome.Stopped, viewModel.IPhoneImportOutcome);
        Assert.True(viewModel.IsIPhoneResultStopped);
        Assert.False(viewModel.IsIPhoneResultSuccess);
        Assert.Equal("Import stopped", viewModel.IPhoneShowcaseStatusText);
        Assert.Equal(IPhoneStatusTone.Off, viewModel.IPhoneShowcaseStatusTone);
        Assert.EndsWith("what is left is still on your iPhone", viewModel.IPhoneResultSubtitle, StringComparison.Ordinal);
        Assert.Contains(new ImportResultStat($"{left}", "Left"), viewModel.IPhoneResultStats);
        Assert.Equal($"Continue ({left} left)", viewModel.IPhoneDoneNextText);
        Assert.DoesNotContain("finished", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, Directory.EnumerateFiles(fixture.Destination, "*", SearchOption.AllDirectories).Count());

        var session = await new ImportSessionRepository(fixture.Paths).GetByIdAsync(viewModel.IPhoneScanImportSessionId);
        Assert.Equal(ImportSessionStatus.Cancelled, session!.Status);
        Assert.Equal(2, session.ImportedCount);

        // What wasn't started is still there to import. The Stop came between the Live Photo's photo (copied) and its
        // motion (not started): the Live Photo counted as imported, and its tile now stands for the motion, which can
        // still be chosen. So one item more than "not imported" is offered: the rest of that Live Photo.
        viewModel.IPhoneImportMoreCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.IPhoneImportState == IPhoneImportState.Reviewed && !viewModel.IsBusy);
        var still = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0002.HEIC");
        var motion = viewModel.IPhoneMediaCandidates.Single(row => row.OriginalFilename == "IMG_0002.MOV");
        Assert.False(still.IsSelectionEnabled);
        Assert.True(motion.IsSelectionEnabled);
        var tiles = Tiles(viewModel);
        Assert.Contains(motion, tiles);
        Assert.DoesNotContain(still, tiles);
        Assert.Equal("LIVE", motion.Badge);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        Assert.True(motion.IsSelected);
        Assert.Equal(selected - 2 + 1, viewModel.IPhoneSelectedCount);
    }

    [Fact]
    public async Task A_scan_that_finds_the_iphone_locked_says_locked_and_how_to_unlock_it()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        fixture.Phone.State = FakePhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync();
        Assert.Equal("Ready", viewModel.IPhoneDeviceStatusText);

        fixture.Phone.DeniesAccess = true;
        await viewModel.ScanIPhoneAsync();

        Assert.Equal(IPhoneImportState.ScanFailed, viewModel.IPhoneImportState);
        Assert.Equal("Locked", viewModel.IPhoneDeviceStatusText);
        Assert.Equal("Your iPhone didn't let Pearl look at its photos.", viewModel.IPhoneScanFailedTitle);
        Assert.Contains("tap Trust and enter its passcode", viewModel.IPhoneScanFailedText, StringComparison.Ordinal);
        Assert.Equal("Scan again", viewModel.IPhoneStartText);

        // Unlocked: the next scan works.
        fixture.Phone.DeniesAccess = false;
        await viewModel.ScanIPhoneAsync();
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
    }

    [Fact]
    public async Task A_pulled_cable_shows_at_once_and_reading_goes_on_by_itself_when_it_is_back()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        fixture.Phone.State = FakePhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync();
        await viewModel.ScanIPhoneAsync();
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        viewModel.IPhoneDestinationFolderPath = fixture.Destination;
        Assert.True(viewModel.CanImportIPhone);

        // Unplugged: the list goes at once and the page asks to connect an iPhone (the owner's call, T73c).
        fixture.Phone.State = FakePhone.Connection.None;
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.False(viewModel.CanImportIPhone);
        Assert.False(viewModel.ImportIPhoneCommand.CanExecute(null));
        Assert.Equal(IPhoneImportState.NotConnected, viewModel.IPhoneImportState);
        Assert.Empty(viewModel.IPhoneMediaCandidates);

        // Plugged in again: seen by itself, no button to press. (This fake saves nothing, so there is no list to bring back:
        // the list and the ticks coming back are in IPhoneFastRescanPageTests.)
        fixture.Phone.State = FakePhone.Connection.Ready;
        await viewModel.CheckIPhoneConnectionAsync();
        Assert.False(viewModel.IsIPhoneConnectionLost);
        await viewModel.IPhoneCheckTask;
        Assert.Equal(IPhoneWait.None, viewModel.IPhoneWaitingFor);
        Assert.Equal("", viewModel.IPhoneNotice);
        Assert.Equal(IPhoneImportState.ReadyToScan, viewModel.IPhoneImportState);
    }

    [Fact]
    public async Task An_iphone_that_shows_its_storage_empty_is_neither_called_empty_nor_locked()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        fixture.Phone.State = FakePhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync();

        // iOS 18 while locked (iPhone XS, T72); an iPhone with no photos looks the same.
        fixture.Phone.ShowsEmptyStorage = true;
        await viewModel.ScanIPhoneAsync();

        Assert.Equal(IPhoneImportState.ScanFailed, viewModel.IPhoneImportState);
        Assert.Equal("Pearl can see your iPhone, but no photos on it.", viewModel.IPhoneScanFailedTitle);
        Assert.Contains("unlock it, keep it unlocked, then scan again", viewModel.IPhoneScanFailedText, StringComparison.Ordinal);
        Assert.Contains("If it has no photos, there's nothing to import.", viewModel.IPhoneScanFailedText, StringComparison.Ordinal);
        // Not "Locked": Pearl can't tell.
        Assert.Equal("Ready", viewModel.IPhoneDeviceStatusText);
        Assert.Equal("Scan again", viewModel.IPhoneStartText);

        fixture.Phone.ShowsEmptyStorage = false;
        await viewModel.ScanIPhoneAsync();
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
    }

    [Fact]
    public async Task A_long_scan_that_keeps_finding_items_shows_the_count_and_is_not_cut_off()
    {
        // The page gives up on a scan after 0.5 s without news; this one takes 1.5 s but reports "found" all along.
        await using var fixture = await PageFixture.CreateAsync(scanTimeout: TimeSpan.FromMilliseconds(500));
        var viewModel = fixture.ViewModel;
        fixture.Phone.State = FakePhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync();
        fixture.Phone.Hold = new TaskCompletionSource();
        var scan = viewModel.ScanIPhoneAsync();
        Assert.Equal("Looking at your iPhone… 0:00", viewModel.IPhoneScanningTitle);

        for (var step = 1; step <= 15; step++)
        {
            await Task.Delay(100);
            viewModel.ReportIPhoneScanFound(step * 89);
        }

        Assert.Equal(IPhoneImportState.Scanning, viewModel.IPhoneImportState);
        Assert.StartsWith($"Looking at your iPhone… Found {1335:N0} · ", viewModel.IPhoneScanningTitle, StringComparison.Ordinal);
        fixture.Phone.Hold.SetResult();
        await scan;
        Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
    }

    [Fact]
    public async Task A_scan_without_news_is_still_ended_by_the_page()
    {
        await using var fixture = await PageFixture.CreateAsync(scanTimeout: TimeSpan.FromMilliseconds(300));
        var viewModel = fixture.ViewModel;
        fixture.Phone.State = FakePhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync();
        fixture.Phone.Hold = new TaskCompletionSource();

        await viewModel.ScanIPhoneAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(IPhoneMediaScanStatuses.TimedOut, viewModel.IPhoneScanResultStatus);
        Assert.Equal(IPhoneImportState.ScanFailed, viewModel.IPhoneImportState);
        fixture.Phone.Hold.TrySetResult();
    }

    [Fact]
    public async Task A_failed_scan_says_so_and_offers_to_scan_again()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        fixture.Phone.State = FakePhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync();
        fixture.Phone.FailScan = true;
        await viewModel.ScanIPhoneAsync();

        Assert.Equal(IPhoneImportState.ScanFailed, viewModel.IPhoneImportState);
        Assert.Equal("Pearl couldn't finish looking at your iPhone.", viewModel.IPhoneScanFailedTitle);
        Assert.StartsWith("Nothing was copied.", viewModel.IPhoneScanFailedText, StringComparison.Ordinal);
        Assert.Equal("Scan again", viewModel.IPhoneStartText);
        Assert.False(viewModel.IsIPhoneBarVisible);
        viewModel.ToggleIPhoneTroubleCommand.Execute(null);
        Assert.True(viewModel.IsIPhoneTroubleOpen);

        // A scan the person stops is not a failure: back to ready, with a note.
        fixture.Phone.FailScan = false;
        fixture.Phone.Hold = new TaskCompletionSource();
        var scan = viewModel.ScanIPhoneAsync();
        viewModel.StopIPhoneCommand.Execute(null);
        fixture.Phone.Hold.TrySetResult();
        await scan;
        Assert.Equal(IPhoneImportState.ReadyToScan, viewModel.IPhoneImportState);
        // One status for it (T34): the showcase's line, instead of "Not scanned yet" next to a separate note.
        Assert.Equal("Last scan: stopped, nothing was copied", viewModel.IPhoneShowcaseLine);
        Assert.False(viewModel.HasIPhoneNotice);
    }

    [Fact]
    public async Task The_showcase_says_who_and_how_on_every_step_and_its_numbers_show_only_while_choosing()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        void Showcase(string name, string status, IPhoneStatusTone tone, string line, bool connected, bool numbers)
        {
            Assert.Equal(name, viewModel.IPhoneShowcaseName);
            Assert.Equal(status, viewModel.IPhoneShowcaseStatusText);
            Assert.Equal(tone, viewModel.IPhoneShowcaseStatusTone);
            Assert.StartsWith(line, viewModel.IPhoneShowcaseLine, StringComparison.Ordinal);
            Assert.Equal(line.Length > 0, viewModel.HasIPhoneShowcaseLine);
            Assert.Equal(connected, viewModel.IsIPhoneShowcaseConnected);
            Assert.Equal(numbers, viewModel.IsIPhoneStatsVisible);
        }

        Showcase("No iPhone connected", "Not connected", IPhoneStatusTone.Off, "", connected: false, numbers: false);
        fixture.Phone.State = FakePhone.Connection.Locked;
        await viewModel.RefreshIPhoneDevicesAsync();
        Showcase("Test iPhone", "Locked", IPhoneStatusTone.Wait, "", connected: true, numbers: false);
        fixture.Phone.State = FakePhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync();
        Showcase("Test iPhone", "Ready", IPhoneStatusTone.Good, "Not scanned yet", connected: true, numbers: false);
        Assert.False(viewModel.HasIPhoneLastImport);

        fixture.Phone.Hold = new TaskCompletionSource();
        var scan = viewModel.ScanIPhoneAsync();
        Showcase("Test iPhone", "Checking", IPhoneStatusTone.Checking, "", connected: true, numbers: false);
        fixture.Phone.Hold.SetResult();
        await scan;
        Showcase("Test iPhone", "Ready", IPhoneStatusTone.Good, "Scanned today ", connected: true, numbers: true);
        Assert.True(viewModel.IsIPhoneShowcaseLineScan);

        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        viewModel.IPhoneDestinationFolderPath = fixture.Destination;
        Assert.Matches(@"^\d+ selected · ", viewModel.IPhonePickerTotalText);
        var states = new List<(string Status, bool Numbers)>();
        fixture.Phone.OnTransfer = _ => states.Add((viewModel.IPhoneShowcaseStatusText, viewModel.IsIPhoneStatsVisible));
        await viewModel.ImportIPhoneAsync();
        Assert.All(states, state => Assert.Equal(("Importing", true), state));
        Showcase("Test iPhone", "Not all copied", IPhoneStatusTone.Wait, "Copied today ", connected: true, numbers: false);
        Assert.False(viewModel.IsIPhoneShowcaseLineScan);

        // After an import, Ready says when the last one from this iPhone was.
        viewModel.IPhoneImportMoreCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.IPhoneImportState == IPhoneImportState.Reviewed && !viewModel.IsBusy);
        await viewModel.RefreshIPhoneDevicesAsync();
        Assert.StartsWith("Last import from this iPhone: ", viewModel.IPhoneLastImportText, StringComparison.Ordinal);
        Assert.EndsWith($" · {viewModel.IPhoneImportImportedCount} items", viewModel.IPhoneLastImportText, StringComparison.Ordinal);
    }

    [Fact]
    public void The_last_import_is_from_this_iPhone_when_its_key_matches_and_otherwise_says_any_iPhone()
    {
        static RecentImportView Session(string type, string? key, int imported, int daysAgo)
            => new($"s-{type}-{key}-{daysAgo}", type, "iPhone", key, ImportSessionStatus.Completed,
                DateTimeOffset.Now.AddDays(-daysAgo), DateTimeOffset.Now.AddDays(-daysAgo), imported, imported, 0, 0);
        // The day in words (D20, T55 I13): "yesterday", "26 October 2026".
        var day = (int ago) =>
        {
            var words = DesktopMetadataFormatter.FormatDayWords(DateTimeOffset.Now.AddDays(-ago), DateTimeOffset.Now);
            return words is "Today" or "Yesterday" ? words.ToLowerInvariant() : words;
        };
        Assert.Equal("yesterday", day(1));
        var sessions = new[]
        {
            Session("IPhone", "phone-a", 840, 3),
            Session("IPhone", "phone-b", 12, 1),
            Session("IPhone", "phone-a", 0, 0), // stopped or found nothing new: not an import
            Session("Folder", "phone-a", 500, 0)
        };

        Assert.Equal($"Last import from this iPhone: {day(3)} · 840 items", LibraryShellViewModel.DescribeLastIPhoneImport(sessions, "phone-a"));
        Assert.Equal($"Last iPhone import: {day(1)} · 12 items", LibraryShellViewModel.DescribeLastIPhoneImport(sessions, "phone-c"));
        Assert.Equal($"Last iPhone import: {day(1)} · 12 items", LibraryShellViewModel.DescribeLastIPhoneImport(sessions, null));
        Assert.Equal("", LibraryShellViewModel.DescribeLastIPhoneImport([Session("Folder", null, 5, 1)], "phone-a"));
    }

    [Fact]
    public void Times_read_as_today_yesterday_or_a_date()
    {
        // The words of the day; the time on Windows' clock (D50), here a 24-hour one (ClockT161Tests has the 12-hour one).
        var now = new DateTimeOffset(2026, 10, 15, 16, 0, 0, TimeSpan.Zero).ToLocalTime();
        var at = now.Date.AddHours(14).AddMinutes(5);
        try
        {
            PearlPhotos.Core.Localization.PearlFormat.ClockOverride = "HH:mm";
            Assert.Equal("today 14:05", LibraryShellViewModel.FormatWhen(at, now));
            Assert.Equal("yesterday 14:05", LibraryShellViewModel.FormatWhen(at.AddDays(-1), now));
            Assert.Equal($"{at.AddDays(-5).ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)} 14:05", LibraryShellViewModel.FormatWhen(at.AddDays(-5), now));
        }
        finally
        {
            PearlPhotos.Core.Localization.PearlFormat.ClockOverride = null;
        }
    }

    [Theory]
    [InlineData(IPhoneImportErrorCodes.PossiblyInICloud, "May be stored only in iCloud.")]
    [InlineData(IPhoneImportErrorCodes.DeviceLocked, "The iPhone didn't let Pearl read it (locked, or not trusted).")]
    [InlineData(IPhoneImportErrorCodes.DeviceDisconnected, "The iPhone was disconnected while it was being copied.")]
    [InlineData(IPhoneImportErrorCodes.UnsupportedCodec, "Pearl can't import this kind of file yet.")]
    [InlineData(IPhoneImportErrorCodes.HashMismatch, "The copy didn't match the original, so it wasn't added.")]
    [InlineData("SOMETHING_NEW", "The copy from the iPhone didn't finish.")]
    public void Failures_are_explained_in_plain_words(string code, string expected)
        => Assert.Equal(expected, LibraryShellViewModel.DescribeIPhoneFailure(code));

    [Fact]
    public void Every_recovery_action_has_a_plain_step()
    {
        var codes = typeof(IPhoneImportErrorCodes).GetFields()
            .Select(field => (string)field.GetValue(null)!)
            .SelectMany(IPhoneImportErrorAdvisor.GetRecoveryActions)
            .DistinctBy(action => action.Code);
        foreach (var action in codes)
        {
            var step = LibraryShellViewModel.DescribeIPhoneRecovery(action);
            Assert.NotEqual(action.Message, step);
            Assert.DoesNotContain("MVP", step, StringComparison.Ordinal);
        }
    }

    private static async Task<int> SelectedInDatabaseAsync(PageFixture fixture) => (await SelectedIdsAsync(fixture)).Length;

    private static async Task<string[]> SelectedIdsAsync(PageFixture fixture)
        => (await new ImportSessionItemRepository(fixture.Paths).ListBySessionIdAsync(fixture.ViewModel.IPhoneScanImportSessionId))
            .Where(item => item.IsSelected)
            .Select(item => item.Id)
            .ToArray();

    // T55 (P10): honest endings and the way on ------------------------------------------------------------------------

    [Fact]
    public async Task Stopping_says_so_and_Continue_copies_what_is_left()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        await fixture.ScanAsync();
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        viewModel.IPhoneDestinationFolderPath = fixture.Destination;
        var selected = viewModel.IPhoneSelectedCount;

        // While it stops: "Stopping…", never "Importing" (I4).
        var whileStopping = new List<(string Chip, IPhoneImportState State)>();
        fixture.Phone.OnTransfer = _ =>
        {
            if (fixture.Phone.Transferred.Count == 2 && viewModel.StopIPhoneCommand.CanExecute(null))
            {
                viewModel.StopIPhoneCommand.Execute(null);
            }

            if (fixture.Phone.Transferred.Count >= 2)
            {
                whileStopping.Add((viewModel.IPhoneShowcaseStatusText, viewModel.IPhoneImportState));
            }
        };
        await viewModel.ImportIPhoneAsync();
        Assert.Contains(("Stopping…", IPhoneImportState.Importing), whileStopping);
        Assert.DoesNotContain(whileStopping, state => state.Chip == "Importing");
        Assert.Equal(ImportOutcome.Stopped, viewModel.IPhoneImportOutcome);
        var left = selected - 2;
        Assert.Equal($"Continue ({left} left)", viewModel.IPhoneDoneNextText);

        // Continue (I5): the items left are chosen again, the usual question is asked, and they are copied.
        fixture.Phone.OnTransfer = null;
        var asked = fixture.Confirmations.Asked.Count;
        Assert.True(viewModel.IPhoneDoneNextCommand.CanExecute(null));
        viewModel.IPhoneDoneNextCommand.Execute(null);
        await WaitUntilAsync(() => fixture.Confirmations.Asked.Count > asked && viewModel.IPhoneImportState == IPhoneImportState.Done && !viewModel.IsBusy);
        Assert.StartsWith("Import ", fixture.Confirmations.Asked[^1].Title, StringComparison.Ordinal);
        Assert.NotEqual(ImportOutcome.Stopped, viewModel.IPhoneImportOutcome);
        // Everything chosen at first is in the folder now, but the item only in iCloud (it can't be copied).
        Assert.True(Directory.EnumerateFiles(fixture.Destination, "*", SearchOption.AllDirectories).Count() > 2);
        Assert.All(viewModel.IPhoneImportItemResults, line => Assert.EndsWith(": IMG_0004.JPG", line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Troubleshooting_says_what_Windows_sees_in_words_and_copies_the_details()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        fixture.Phone.State = FakePhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync();
        fixture.Phone.FailScan = true;
        await viewModel.ScanIPhoneAsync();
        Assert.Equal(IPhoneImportState.ScanFailed, viewModel.IPhoneImportState);

        // I1: a sentence of what Windows sees; never the helper's raw line, never "ready for import" after a failed scan.
        // T65: what to do is on the card above; Troubleshooting does not say it again.
        var summary = viewModel.IPhoneTroubleSummary;
        Assert.Equal("Windows sees your iPhone; the last scan didn't finish.", summary);
        Assert.DoesNotContain(viewModel.IPhoneScanFailedTitle, summary, StringComparison.Ordinal);
        foreach (var raw in new[] { "Backend", "termination", "Exhausted", "WPD", "ready for import" })
        {
            Assert.DoesNotContain(raw, summary, StringComparison.OrdinalIgnoreCase);
        }

        var view = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Views", "IPhoneImportView.xaml"));
        var trouble = view[view.IndexOf("x:Name=\"IPhoneTroubleshooting\"", StringComparison.Ordinal)..];
        trouble = trouble[..trouble.IndexOf("</Border>", StringComparison.Ordinal)];
        foreach (var raw in new[] { "IPhoneBackendStatus", "IPhoneWpdDiagnosticsSummary", "IPhoneDetectionSummary", "WPD diagnostics" })
        {
            Assert.DoesNotContain(raw, trouble, StringComparison.Ordinal);
        }

        // The technical details go to Pearl's support with Copy details.
        string? copied = null;
        viewModel.CopyTextToClipboard = text => copied = text;
        viewModel.CopyIPhoneTroubleDetailsCommand.Execute(null);
        Assert.NotNull(copied);
        Assert.Contains("State: ScanFailed", copied, StringComparison.Ordinal);
        Assert.Contains("Scan:", copied, StringComparison.Ordinal);
        Assert.StartsWith("Copied.", viewModel.IPhoneTroubleCopiedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_selected_says_0_selected_without_Unknown()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        await fixture.ScanAsync();
        Assert.Equal(0, viewModel.IPhoneSelectedCount);
        Assert.Equal("", viewModel.IPhoneSelectedSizeDisplay);
        Assert.Equal("Nothing selected", viewModel.IPhonePickerTotalText);
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
        Assert.Matches(@"^\d+ selected · .+ (B|KB|MB)$", viewModel.IPhonePickerTotalText);
        Assert.DoesNotContain("Unknown", viewModel.IPhonePickerTotalText, StringComparison.Ordinal);
        Assert.DoesNotContain("Unknown", viewModel.IPhoneBarText, StringComparison.Ordinal);
    }

    /// <summary>The picker's tiles as shown, in order.</summary>
    private static List<IPhoneMediaCandidateRowViewModel> Tiles(LibraryShellViewModel viewModel)
        => viewModel.IPhonePickerRows.OfType<IPhonePickerTileRow>().SelectMany(row => row.Tiles).ToList();

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class RecordingConfirmations : IUserConfirmationService
    {
        public bool Answer { get; set; } = true;

        public List<(string Title, string Message)> Asked { get; } = [];

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            Asked.Add((title, message));
            return Answer;
        }
    }

    /// <summary>
    /// A pretend iPhone: its connection, its media (a JPEG, a Live Photo, a video, one only in iCloud when copied,
    /// one unreadable, and a few more), and the copy from it.
    /// </summary>
    internal sealed class FakePhone : IIPhoneDeviceDetector, IWindowsIPhoneMediaEnumerator, IIPhoneMediaTransferService
    {
        public enum Connection
        {
            None,
            Locked,
            Ready
        }

        public Connection State { get; set; } = Connection.None;

        public bool Partial { get; set; }

        public bool FailScan { get; set; }

        /// <summary>Listed as connected, but shows no storage (locked, or Trust not tapped): what the WPD layer reports.</summary>
        public bool DeniesAccess { get; set; }

        /// <summary>Shows Internal Storage with nothing in it: iOS 18 while locked, or an iPhone with no photos (T72).</summary>
        public bool ShowsEmptyStorage { get; set; }

        public TaskCompletionSource? Hold { get; set; }

        public Action<string>? OnTransfer { get; set; }

        public List<string> Transferred { get; } = [];

        private static readonly string[] Names =
        [
            "IMG_0001.JPG", "IMG_0002.HEIC", "IMG_0002.MOV", "IMG_0003.MOV", "IMG_0004.JPG", "IMG_0005.JPG",
            "IMG_0006.JPG", "IMG_0007.JPG", "IMG_0008.JPG", "IMG_0009.JPG"
        ];

        public Task<IPhoneDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<IPhoneDeviceView> devices = State switch
            {
                Connection.None => [],
                Connection.Locked => [Device(IPhoneDeviceAccessStatus.Locked)],
                _ => [Device(IPhoneDeviceAccessStatus.Accessible)]
            };
            return Task.FromResult(new IPhoneDetectionResult(DateTimeOffset.UtcNow, devices, []));
        }

        private static IPhoneDeviceView Device(IPhoneDeviceAccessStatus status)
            => new(
                "fake-iphone",
                "Test iPhone",
                DeviceImportBackendKind.Wpd,
                status,
                status == IPhoneDeviceAccessStatus.Accessible,
                DateTimeOffset.UtcNow,
                IPhoneDeviceStatusMessages.GetUserMessage(status),
                IPhoneDeviceStatusMessages.GetRecommendedAction(status),
                StableDeviceHash: "fake");

        public async Task<WindowsIPhoneMediaEnumerationResult> ListMediaObjectsAsync(IPhoneDeviceView device, CancellationToken cancellationToken = default)
        {
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (FailScan)
            {
                throw new IOException("The pretend iPhone stopped answering.");
            }

            if (DeniesAccess)
            {
                return WindowsIPhoneMediaEnumerationResult.Unavailable(
                    DiagnosticEventCodes.IPhoneWpdAccessDenied,
                    IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.Locked),
                    IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.Locked),
                    "FakeWPD");
            }

            if (ShowsEmptyStorage)
            {
                return WindowsIPhoneMediaEnumerationResult.StorageShownEmpty(1, "FakeWPD");
            }

            var date = new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);
            var objects = Names.Select((name, index) => new WindowsIPhoneMediaObject(
                    $"o{index}",
                    name,
                    SourcePath: $"\\Internal Storage\\DCIM\\100APPLE\\{name}",
                    ParentPath: "\\Internal Storage\\DCIM\\100APPLE",
                    FileSize: 1000 + index,
                    CreatedAtUtc: date.AddMinutes(index),
                    ModifiedAtUtc: date.AddMinutes(index),
                    IsAccessible: name != "IMG_0005.JPG"))
                .ToArray();
            return new WindowsIPhoneMediaEnumerationResult(
                IsAvailable: true,
                Objects: objects,
                BackendName: "FakeWPD",
                ScanStatus: Partial ? IPhoneMediaScanStatuses.Partial : IPhoneMediaScanStatuses.Completed,
                ObjectsVisited: objects.Length,
                FoldersVisited: 1,
                TerminationReason: Partial ? IPhoneScanTerminationReasons.DepthLimit : IPhoneScanTerminationReasons.Exhausted,
                DepthLimitReached: Partial);
        }

        public async Task<IPhoneTransferResult> TransferToStagingAsync(
            LibraryPaths libraryPaths,
            IPhoneMediaCandidate candidate,
            string importSessionId,
            CancellationToken cancellationToken = default)
        {
            Transferred.Add(candidate.OriginalFilename);
            OnTransfer?.Invoke(candidate.OriginalFilename);
            var started = DateTimeOffset.UtcNow;
            if (candidate.OriginalFilename == "IMG_0004.JPG")
            {
                return new IPhoneTransferResult(candidate.CandidateId, false, null, null, 0, started, DateTimeOffset.UtcNow,
                    IPhoneImportErrorCodes.PossiblyInICloud, "The original is not on the iPhone.");
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes($"pretend {candidate.OriginalFilename}");
            var stagingPath = new StagingPathService().GetCandidateStagingPath(libraryPaths, importSessionId, candidate.CandidateId, candidate.OriginalFilename);
            Directory.CreateDirectory(Path.GetDirectoryName(stagingPath)!);
            await File.WriteAllBytesAsync(stagingPath, bytes, cancellationToken);
            return new IPhoneTransferResult(candidate.CandidateId, true, stagingPath, bytes.LongLength, bytes.LongLength, started, DateTimeOffset.UtcNow);
        }
    }

    // T139, T141, T142: the red bar, the help, the card before the first import ------------------------------------------

    [Fact]
    public async Task A_short_list_puts_a_red_bar_with_the_steps_on_the_page_and_readies_the_help_on_its_point()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        await fixture.ScanAsync();
        Assert.False(viewModel.IsIPhoneProblemBannerVisible);
        Assert.False(viewModel.IsIPhoneHelpOpen);

        // The iPhone shows fewer folders than Pearl has seen.
        viewModel.ShowIPhoneHiddenForCapture(["DCIM/101APPLE"], shown: 3);
        Assert.True(viewModel.IsIPhoneProblemBannerVisible);
        Assert.False(viewModel.IsIPhoneProblemICloud);
        Assert.Equal("The iPhone didn't show Pearl every photo", viewModel.IPhoneProblemTitle);
        Assert.StartsWith("Shown: 3 of about 4", viewModel.IPhoneProblemShownText, StringComparison.Ordinal);
        Assert.Equal(
            ["1. Unplug the cable.", "2. Lock the iPhone (side button).", "3. Wait 5 seconds.", "4. Unlock the iPhone.",
             "5. Plug the cable in again and keep the iPhone unlocked.", "6. Wait a few seconds, then click Scan again."],
            viewModel.IPhoneProblemSteps);
        // T161: the bar says the steps, so the help stays one line (it repeated them, and on a low screen left no room
        // for the list); a click opens it on "The iPhone showed only part of its list".
        Assert.False(viewModel.IsIPhoneHelpOpen);
        Assert.Equal([false, true, false, false], viewModel.IPhoneHelpItems.Select(item => item.IsExpanded));
        viewModel.ToggleIPhoneHelpCommand.Execute(null);
        Assert.True(viewModel.IsIPhoneHelpOpen);

        // The photo counts, when Media knows them, are said instead of the folders.
        viewModel.SetIPhonePhotoCounts(650, 1000);
        Assert.StartsWith("Shown: 650 of about 1", viewModel.IPhoneProblemShownText, StringComparison.Ordinal);

        // Likely iCloud (T140): the bar says that, not reconnecting; the help goes to iCloud.
        viewModel.IPhoneICloudSuspected = true;
        Assert.True(viewModel.IsIPhoneProblemICloud);
        Assert.Equal("Some photos seem to be only in iCloud", viewModel.IPhoneProblemTitle);
        Assert.Equal(4, viewModel.IPhoneProblemSteps.Count);
        Assert.Contains("Download and Keep Originals", viewModel.IPhoneProblemSteps[1], StringComparison.Ordinal);
        Assert.Equal([true, false, false, false], viewModel.IPhoneHelpItems.Select(item => item.IsExpanded));
        // Opened by the person, it stays open.
        Assert.True(viewModel.IsIPhoneHelpOpen);

        // It stays while the problem is there; the problem gone, the bar goes.
        viewModel.IPhoneICloudSuspected = false;
        viewModel.ShowIPhoneHiddenForCapture([], shown: 4);
        Assert.False(viewModel.IsIPhoneProblemBannerVisible);
    }

    [Fact]
    public async Task The_help_has_the_four_reasons_with_how_to_tell_what_to_do_and_their_buttons()
    {
        await using var fixture = await PageFixture.CreateAsync();
        var viewModel = fixture.ViewModel;
        var opened = new List<string>();
        viewModel.OpenLink = opened.Add;

        var items = viewModel.IPhoneHelpItems;
        Assert.Equal(["icloud", "list", "copies", "windows"], items.Select(item => item.Key));
        Assert.All(items, item => Assert.False(string.IsNullOrWhiteSpace(item.Tell)));
        Assert.All(items, item => Assert.NotEmpty(item.Steps));
        Assert.Equal("Scan again", items[0].ActionText);
        Assert.Same(viewModel.ScanIPhoneCommand, items[1].Action);
        Assert.False(items[2].HasAction);
        items[3].Action!.Execute(null);
        Assert.Equal([LibraryShellViewModel.AppleDevicesStoreLink], opened);
        Assert.Equal(4, viewModel.IPhoneHelpCompareLines.Count);

        // Always there, closed until a signal or the person opens it; JPEG copies (T133) and Windows (T136) open their points.
        Assert.False(viewModel.IsIPhoneHelpOpen);
        viewModel.ToggleIPhoneHelpCommand.Execute(null);
        Assert.True(viewModel.IsIPhoneHelpOpen);
        viewModel.IsIPhoneHelpOpen = false;
        viewModel.IPhoneJpegCopiesSuspected = true;
        Assert.True(viewModel.IsIPhoneHelpOpen);
        Assert.True(items[2].IsExpanded);
        viewModel.IPhoneJpegCopiesSuspected = false;
        viewModel.IPhoneWindowsBlindSuspected = true;
        Assert.True(items[3].IsExpanded);

        // In Russian, the owner's words.
        PearlPhotos.Core.Localization.PearlLanguage.Apply(PearlPhotos.Core.Localization.UiLanguage.Russian);
        try
        {
            Assert.Equal("Не все снимки? Что проверить", PearlPhotos.Core.Localization.Strings.IPhoneHelp_Title);
            Assert.Equal("6. Подождите несколько секунд и нажмите «Проверить снова».", viewModel.IPhoneProblemSteps[5]);
        }
        finally
        {
            PearlPhotos.Core.Localization.PearlLanguage.Apply(PearlPhotos.Core.Localization.UiLanguage.English);
        }
    }

    [Fact]
    public async Task A_new_iPhone_gets_the_card_before_its_first_scan_once_and_skipping_is_remembered()
    {
        var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await using (var fixture = await PageFixture.CreateAsync(settingsFile: settingsFile))
        {
            var viewModel = fixture.ViewModel;
            Assert.False(viewModel.IsIPhoneFirstTipsVisible);
            fixture.Phone.State = FakePhone.Connection.Ready;
            await viewModel.RefreshIPhoneDevicesAsync();
            await WaitUntilAsync(() => viewModel.IPhoneImportState == IPhoneImportState.ReadyToScan);
            // Pearl has no saved list of it: new; before its first scan. Its Done is the one main button meanwhile.
            Assert.True(viewModel.IsIPhoneFirstTipsVisible);
            Assert.False(viewModel.IsIPhoneStartButtonVisible);

            // Skip: gone, and remembered for this iPhone.
            viewModel.IPhoneFirstTipsSkipCommand.Execute(null);
            Assert.False(viewModel.IsIPhoneFirstTipsVisible);
            Assert.True(viewModel.IsIPhoneStartButtonVisible);
            await viewModel.SettingsSave;

            // Again from the help, on request.
            viewModel.ShowIPhoneFirstTipsCommand.Execute(null);
            Assert.True(viewModel.IsIPhoneFirstTipsVisible);
            // Done — scan the iPhone: the card goes and the scan runs.
            viewModel.IPhoneFirstTipsDoneCommand.Execute(null);
            Assert.False(viewModel.IsIPhoneFirstTipsVisible);
            await WaitUntilAsync(() => viewModel.IPhoneImportState == IPhoneImportState.Reviewed);
        }

        var stored = await new AppSettingsService(settingsFile).LoadAsync();
        Assert.Single(stored.IPhoneFirstTipsDismissed);

        // The same iPhone in another session: no card (skipped); a known iPhone (Media says so): no card either.
        await using (var again = await PageFixture.CreateAsync(settingsFile: settingsFile))
        {
            again.Phone.State = FakePhone.Connection.Ready;
            await again.ViewModel.RefreshIPhoneDevicesAsync();
            await WaitUntilAsync(() => again.ViewModel.IPhoneImportState == IPhoneImportState.ReadyToScan);
            Assert.False(again.ViewModel.IsIPhoneFirstTipsVisible);
        }

        await using (var known = await PageFixture.CreateAsync())
        {
            known.Phone.State = FakePhone.Connection.Ready;
            await known.ViewModel.RefreshIPhoneDevicesAsync();
            await WaitUntilAsync(() => known.ViewModel.IPhoneImportState == IPhoneImportState.ReadyToScan);
            Assert.True(known.ViewModel.IsIPhoneFirstTipsVisible);
            known.ViewModel.IPhoneIsNewForTips = false;
            Assert.False(known.ViewModel.IsIPhoneFirstTipsVisible);
        }
    }

    private sealed class PageFixture : IAsyncDisposable
    {
        private PageFixture(string root, LibraryShellViewModel viewModel, FakePhone phone, RecordingConfirmations confirmations)
        {
            Root = root;
            ViewModel = viewModel;
            Phone = phone;
            Confirmations = confirmations;
        }

        public string Root { get; }

        public LibraryPaths Paths => LibraryPaths.FromRoot(Path.Combine(Root, "Library"));

        public string Destination => Path.Combine(Root, "Photos from iPhone");

        public LibraryShellViewModel ViewModel { get; }

        public FakePhone Phone { get; }

        public RecordingConfirmations Confirmations { get; }

        public static async Task<PageFixture> CreateAsync(TimeSpan? scanTimeout = null, string? settingsFile = null)
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            Directory.CreateDirectory(Path.Combine(root, "Photos from iPhone"));
            var phone = new FakePhone();
            var scanner = new WindowsIPhoneMediaScanner(phone, phone);
            var coordinator = new DesktopLibraryCoordinator(
                iphoneDeviceDetector: phone,
                iphoneMediaScanner: scanner,
                iphoneImportExecutor: new IPhoneImportExecutor(scanner, phone));
            var confirmations = new RecordingConfirmations();
            // Settings of its own (T138): nothing here reads or writes the person's settings.
            var settings = new AppSettingsService(settingsFile ?? Path.Combine(root, "settings.json"));
            var viewModel = new LibraryShellViewModel(coordinator: coordinator, confirmationService: confirmations, iphoneScanTimeout: scanTimeout, appSettingsService: settings);
            await viewModel.OpenLibraryAsync(Path.Combine(root, "Library"));
            viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
            return new PageFixture(root, viewModel, phone, confirmations);
        }

        public async Task ScanAsync()
        {
            Phone.State = FakePhone.Connection.Ready;
            await ViewModel.RefreshIPhoneDevicesAsync();
            await ViewModel.ScanIPhoneAsync();
            Assert.Equal(IPhoneImportState.Reviewed, ViewModel.IPhoneImportState);
        }

        public async ValueTask DisposeAsync()
        {
            await ViewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(Root);
        }
    }
}
