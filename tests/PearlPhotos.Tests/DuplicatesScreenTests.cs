using System.Text.RegularExpressions;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// The Duplicates screen (T13c), on synthetic libraries only: the summary and the sidebar counter, filters, sort and
/// pages of 100, the copy to keep (a copy that can't be kept is refused), Keep all, the Pearl confirmation (the folder
/// choice only with folder copies, the Recycle Bin off with Windows' reason, favorites and albums moved by default), the
/// results, refusals and incidents, the group and summary updated in place, the check's progress, and the keys. Every
/// action goes through the coordinator with a pretend Recycle Bin (<see cref="FakeRecycleBin"/>); nothing is removed
/// without the confirmation.
/// </summary>
[Trait("Category", "Slow")]
public sealed class DuplicatesScreenTests
{
    private static readonly byte[] PairA = DuplicateTestFiles.Content(1500, 11);
    private static readonly byte[] TripleB = DuplicateTestFiles.Content(2500, 12);

    [Fact]
    public async Task The_summary_counts_groups_extra_copies_and_space_and_the_filters_and_sort_reload_the_list()
    {
        await using var screen = await ScreenFixture.CreateAsync();
        var viewModel = screen.ViewModel;

        Assert.Equal(3, viewModel.DuplicateSummary.Groups);
        Assert.Equal(5, viewModel.DuplicateSummary.ExtraCopies);
        Assert.Equal(3, viewModel.DuplicateGroupCount);
        Assert.True(viewModel.HasDuplicateGroupCount);
        Assert.Equal("3 groups of exact copies", viewModel.DuplicatesHeroTitle);
        Assert.Equal(3, viewModel.DuplicateGroups.Count);
        Assert.Equal(1, viewModel.DuplicateSummary.GroupsWithPearlCopy);
        Assert.Equal(2, viewModel.DuplicateSummary.GroupsOnlyInLibraryFolders);
        Assert.Equal("1", viewModel.DuplicateFilterPearlCopyCount);
        Assert.Equal("2", viewModel.DuplicateFilterFoldersOnlyCount);
        // Space: the copies other than the suggested one (one Shared copy in Pearl Originals, the rest in the folder).
        Assert.Equal(DuplicateTestFiles.Shared.Length, viewModel.DuplicateSummary.ExtraBytesInOriginals);
        Assert.Equal(DuplicateTestFiles.Shared.Length + PairA.Length + 2L * TripleB.Length, viewModel.DuplicateSummary.ExtraBytesInLibraryFolders);
        Assert.Equal(DesktopMetadataFormatter.FormatFileSize(viewModel.DuplicateSummary.ExtraBytes), viewModel.DuplicateFreeableText);
        Assert.False(viewModel.IsDuplicateChecking);
        Assert.False(viewModel.IsDuplicateEmptyVisible);

        viewModel.IsDuplicateFilterPearlCopy = true;
        await viewModel.DuplicateListLoad;
        var withPearl = Assert.Single(viewModel.DuplicateGroups);
        Assert.Contains(withPearl.Copies, copy => copy.IsInPearlOriginals);

        viewModel.IsDuplicateFilterFoldersOnly = true;
        await viewModel.DuplicateListLoad;
        Assert.Equal(2, viewModel.DuplicateGroups.Count);
        Assert.All(viewModel.DuplicateGroups, group => Assert.All(group.Copies, copy => Assert.True(copy.IsInLibraryFolder)));

        viewModel.IsDuplicateFilterAll = true;
        await viewModel.DuplicateListLoad;
        viewModel.SelectedDuplicateSort = DuplicateSortOption.All.Single(option => option.Sort == DuplicateGroupSort.MostCopies);
        await viewModel.DuplicateListLoad;
        Assert.Equal(3, viewModel.DuplicateGroups[0].Copies.Count);
        Assert.Equal(3, viewModel.DuplicateGroups.Count);

        // The sort list's null (while its items change) keeps the sort.
        viewModel.SelectedDuplicateSort = null!;
        Assert.Equal(DuplicateGroupSort.MostCopies, viewModel.SelectedDuplicateSort.Sort);
    }

    [Fact]
    public async Task Groups_load_in_pages_of_100()
    {
        await using var screen = await ScreenFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 105; index++)
            {
                var content = DuplicateTestFiles.Content(300 + index, 100 + index);
                DuplicateTestFiles.Write(root, $"g{index:000}.jpg", content);
                DuplicateTestFiles.Write(root, $"Copy/g{index:000}.jpg", content);
            }
        }, importShared: false);
        var viewModel = screen.ViewModel;

        Assert.Equal(105, viewModel.DuplicateSummary.Groups);
        Assert.Equal(LibraryShellViewModel.DuplicateGroupPageSize, viewModel.DuplicateGroups.Count);
        Assert.True(viewModel.HasMoreDuplicateGroups);

        await viewModel.LoadMoreDuplicateGroupsAsync();

        Assert.Equal(105, viewModel.DuplicateGroups.Count);
        Assert.False(viewModel.HasMoreDuplicateGroups);
        Assert.Equal(105, viewModel.DuplicateGroups.Select(group => group.Sha256).Distinct().Count());
    }

    [Fact]
    public async Task A_copy_that_cannot_be_kept_is_refused_as_the_keeper_and_says_why()
    {
        await using var screen = await ScreenFixture.CreateAsync(importShared: false);
        var second = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            DuplicateTestFiles.Write(second, "on-usb-drive.jpg", PairA);
            var folder = await new LibraryFolderService().AddOrReactivateAsync(screen.Paths, second);
            await new LibraryRootReconciler().ReconcileAsync(screen.Paths, folder.Id);
            await new HashBackfillRunner(screen.Paths).RunAsync();
            Directory.Move(second, second + "-offline");
            await new LibraryRootReconciler().ReconcileAsync(screen.Paths, folder.Id);
            await screen.ViewModel.RefreshDuplicatesCoreAsync(CancellationToken.None);

            var group = screen.ViewModel.DuplicateGroups.Single(candidate => candidate.Copies.Count == 3 && candidate.Copies.Any(copy => !copy.Copy.IsRootAvailable));
            var offline = group.Copies.Single(copy => !copy.Copy.IsRootAvailable);
            var keeper = group.Keeper;
            Assert.NotNull(keeper);
            Assert.NotEqual(offline, keeper);
            Assert.Equal("Drive offline", offline.PlaceTag);
            Assert.Equal(DuplicatePlaceTone.Warning, offline.PlaceTone);
            Assert.Equal("Can't keep a copy on a drive that isn't connected.", offline.KeepBlockedReason);
            Assert.Contains("Can't keep a copy on a drive that isn't connected.", offline.ToolTip, StringComparison.Ordinal);

            Assert.False(group.SelectKeeper(offline));
            screen.ViewModel.SelectDuplicateKeeperCommand.Execute(offline);
            Assert.Same(keeper, group.Keeper);
            Assert.False(offline.IsKeeper);

            // The other copy in the folder can be kept; the group can't be resolved at once while a copy is offline.
            var other = group.Copies.Single(copy => copy != keeper && copy != offline);
            Assert.True(group.SelectKeeper(other));
            Assert.True(other.IsKeeper);
            Assert.False(keeper!.IsKeeper);
            Assert.False(group.CanKeepSelected);
            Assert.Contains("isn't on this PC now", group.KeepSelectedBlockedReason, StringComparison.Ordinal);
            Assert.Equal(group.KeepSelectedBlockedReason, group.HintText);
            Assert.False(offline.CanRemove);

            // Nothing was asked and nothing changed.
            Assert.Empty(screen.Dialogs.Asked);
            Assert.Equal(0, screen.Bin.Calls);
        }
        finally
        {
            if (Directory.Exists(second + "-offline"))
            {
                Directory.Move(second + "-offline", second);
            }

            TestLibraryFactory.DeleteTempLibrary(second);
        }
    }

    [Fact]
    public async Task Keep_all_hides_the_group_without_asking_or_touching_files_and_the_summary_follows()
    {
        await using var screen = await ScreenFixture.CreateAsync();
        var viewModel = screen.ViewModel;
        var before = LibraryRootIndexingTests.SnapshotFiles(screen.SourceRoot);
        var group = viewModel.DuplicateGroups.First(candidate => candidate.Copies.Count == 2);
        var others = viewModel.DuplicateGroups.Where(candidate => candidate != group).ToList();

        await viewModel.KeepAllDuplicatesAsync(group);

        Assert.DoesNotContain(group, viewModel.DuplicateGroups);
        Assert.Equal(others, viewModel.DuplicateGroups);
        Assert.Equal(2, viewModel.DuplicateSummary.Groups);
        Assert.Equal(2, viewModel.DuplicateGroupCount);
        Assert.Equal(DuplicateResultTone.Done, viewModel.DuplicateResult!.Tone);
        Assert.Equal("Kept all 2 copies", viewModel.DuplicateResult.Title);
        Assert.Contains("unless another copy", viewModel.DuplicateResult.Detail, StringComparison.Ordinal);
        Assert.Empty(screen.Dialogs.Asked);
        Assert.Equal(0, screen.Bin.Calls);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(screen.SourceRoot));
    }

    [Fact]
    public async Task Cancelling_the_confirmation_removes_nothing()
    {
        await using var screen = await ScreenFixture.CreateAsync();
        var viewModel = screen.ViewModel;
        var before = LibraryRootIndexingTests.SnapshotFiles(screen.SourceRoot);
        var group = viewModel.DuplicateGroups.Single(candidate => candidate.Copies.Any(copy => copy.IsInPearlOriginals));
        screen.Dialogs.Answer = false;

        Assert.Null(await viewModel.KeepSelectedDuplicatesAsync(group));
        Assert.Null(await viewModel.RemoveDuplicateCopyAsync(group.Copies.Last()));
        viewModel.HandleDuplicatesKey(Key.Down);
        Assert.True(viewModel.HandleDuplicatesKey(Key.Delete));

        Assert.Equal(3, screen.Dialogs.Asked.Count);
        Assert.Equal(0, screen.Bin.Calls);
        Assert.Null(viewModel.DuplicateResult);
        Assert.Equal(3, viewModel.DuplicateSummary.Groups);
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(screen.SourceRoot));
        Assert.Empty(await new TrashService().ListTrashAsync(screen.Paths));
    }

    [Fact]
    public async Task The_confirmation_offers_the_folder_choice_only_for_folder_copies_with_the_Recycle_Bin_first_and_transfer_on()
    {
        await using var screen = await ScreenFixture.CreateAsync();
        var group = screen.ViewModel.DuplicateGroups.Single(candidate => candidate.Copies.Any(copy => copy.IsInPearlOriginals));
        var folderKeeper = group.Copies.First(copy => copy.IsInLibraryFolder);
        group.SelectKeeper(folderKeeper);
        screen.Dialogs.Answer = false;

        await screen.ViewModel.KeepSelectedDuplicatesAsync(group);
        var all = Assert.Single(screen.Dialogs.Asked);
        Assert.Equal("Keep 1 copy, remove 2", all.Title);
        Assert.Equal("Remove 2 copies", all.ConfirmText);
        Assert.Same(folderKeeper, all.Keep);
        Assert.True(all.HasLibraryFolderCopies);
        Assert.True(all.CanUseRecycleBin);
        Assert.Equal(DuplicateRemovalMode.WindowsRecycleBin, all.Mode);
        Assert.True(all.TransferMemberships);
        Assert.True(all.HasOriginalsCopies);
        Assert.Equal("Pearl checks both copies byte for byte again right before removing anything.", all.RecheckNote);
        Assert.Equal(["Keep:", "Remove:", "Remove:"], all.Lines.Select(line => line.Label));
        Assert.Contains(all.Lines, line => line.Destination == "→ Trash");
        Assert.Contains(all.Lines, line => line.Destination == "→ Windows Recycle Bin");
        // Each line as on the copy's card: the place and its tag, the path inside it; the full path is the tooltip.
        Assert.All(all.Lines, line =>
        {
            Assert.Equal(line.Copy.FullPath, line.Path);
            Assert.Equal(line.Copy.ShortPath, line.CompactPath);
        });
        Assert.Contains(all.Lines, line => line.Copy.PlaceTag == "Pearl Originals");
        // A long path is shortened in the middle: the place's start and the file name stay.
        var compact = DuplicateRemovalLine.ShortenMiddle(@"Phone backup\DCIM\100APPLE\2024\September\Trip to the mountains\Day 3\IMG_2024_0501_122742.JPG", DuplicateRemovalLine.CompactPathLength);
        Assert.True(compact.Length <= DuplicateRemovalLine.CompactPathLength);
        Assert.StartsWith(@"Phone backup\DCIM", compact, StringComparison.Ordinal);
        Assert.EndsWith(@"\IMG_2024_0501_122742.JPG", compact, StringComparison.Ordinal);
        Assert.Contains("…", compact, StringComparison.Ordinal);
        all.Mode = DuplicateRemovalMode.PearlTrashOnly;
        Assert.Equal(DuplicateRemovalMode.PearlTrashOnly, all.Mode);
        Assert.Contains(all.Lines, line => line.Destination == "→ stays on disk, removed from Pearl");

        // Only the copy in Pearl Originals: no folder choice (it goes to Pearl Trash only).
        await screen.ViewModel.RemoveDuplicateCopyAsync(group.Copies.Single(copy => copy.IsInPearlOriginals));
        var originals = screen.Dialogs.Asked[1];
        Assert.Equal("Remove this copy", originals.Title);
        Assert.Equal("Remove 1 copy", originals.ConfirmText);
        Assert.False(originals.HasLibraryFolderCopies);
        Assert.Equal(DuplicateRemovalMode.PearlTrashOnly, originals.Mode);
        Assert.Equal(0, screen.Bin.Calls);
    }

    [Fact]
    public async Task Where_Windows_has_no_Recycle_Bin_the_option_is_off_with_its_reason_and_Pearl_only_is_chosen()
    {
        await using var screen = await ScreenFixture.CreateAsync(bin: new FakeRecycleBin { Availability = RecycleBinAvailability.Unavailable("This drive is removable.") });
        var group = screen.ViewModel.DuplicateGroups.Single(candidate => candidate.Copies.Count == 2 && candidate.Copies.All(copy => copy.IsInLibraryFolder));
        screen.Dialogs.Answer = false;

        await screen.ViewModel.KeepSelectedDuplicatesAsync(group);

        var dialog = Assert.Single(screen.Dialogs.Asked);
        Assert.True(dialog.HasLibraryFolderCopies);
        Assert.False(dialog.CanUseRecycleBin);
        Assert.Equal("This drive is removable.", dialog.RecycleBinUnavailableReason);
        Assert.Equal(DuplicateRemovalMode.PearlTrashOnly, dialog.Mode);
        dialog.Mode = DuplicateRemovalMode.WindowsRecycleBin;
        Assert.Equal(DuplicateRemovalMode.PearlTrashOnly, dialog.Mode);
    }

    [Fact]
    public async Task Keep_selected_removes_the_others_and_the_result_says_where_each_went_and_the_list_updates_in_place()
    {
        await using var screen = await ScreenFixture.CreateAsync();
        var viewModel = screen.ViewModel;
        var group = viewModel.DuplicateGroups.Single(candidate => candidate.Copies.Any(copy => copy.IsInPearlOriginals));
        var keep = group.Copies.First(copy => copy.IsInLibraryFolder);
        group.SelectKeeper(keep);
        var folderCopy = group.Copies.Single(copy => copy.IsInLibraryFolder && copy != keep);
        var others = viewModel.DuplicateGroups.Where(candidate => candidate != group).ToList();
        screen.Dialogs.Answer = true;

        var result = await viewModel.KeepSelectedDuplicatesAsync(group);

        Assert.NotNull(result);
        Assert.True(result!.Succeeded, result.Message);
        Assert.Equal([folderCopy.FullPath], screen.Bin.Recycled);
        Assert.False(File.Exists(folderCopy.FullPath));
        Assert.True(File.Exists(keep.FullPath));
        Assert.Equal(DuplicateResultTone.Done, viewModel.DuplicateResult!.Tone);
        Assert.Equal($"Removed 2 copies · {DesktopMetadataFormatter.FormatFileSize(2L * DuplicateTestFiles.Shared.Length)}", viewModel.DuplicateResult.Title);
        Assert.Contains("1 copy is in Trash — you can restore it there", viewModel.DuplicateResult.Detail, StringComparison.Ordinal);
        Assert.Contains("1 file is in the Windows Recycle Bin — you can restore it from Windows.", viewModel.DuplicateResult.Detail, StringComparison.Ordinal);

        // The group left the list; the other cards are the same objects (no full reload); the summary follows.
        Assert.Equal(others, viewModel.DuplicateGroups);
        Assert.Equal(2, viewModel.DuplicateSummary.Groups);
        Assert.Equal(2, viewModel.DuplicateGroupCount);
    }

    [Fact]
    public async Task Remove_from_Pearl_only_leaves_the_file_and_says_so()
    {
        await using var screen = await ScreenFixture.CreateAsync();
        var viewModel = screen.ViewModel;
        var group = viewModel.DuplicateGroups.Single(candidate => candidate.Copies.Count == 3 && candidate.Copies.All(copy => copy.IsInLibraryFolder));
        var copy = group.Copies.Last();
        screen.Dialogs.Answer = true;
        screen.Dialogs.Choose = dialog => dialog.Mode = DuplicateRemovalMode.PearlTrashOnly;

        var result = await viewModel.RemoveDuplicateCopyAsync(copy);

        Assert.True(result!.Succeeded, result.Message);
        Assert.True(File.Exists(copy.FullPath));
        Assert.Equal(0, screen.Bin.Calls);
        Assert.Equal("Removed 1 copy · " + DesktopMetadataFormatter.FormatFileSize(TripleB.Length), viewModel.DuplicateResult!.Title);
        Assert.Contains("1 file stays in your folder; Pearl no longer shows it", viewModel.DuplicateResult.Detail, StringComparison.Ordinal);

        // The group is still a group (two copies left): its card is updated in place.
        var updated = viewModel.DuplicateGroups.Single(candidate => candidate.Sha256 == group.Sha256);
        Assert.Equal(2, updated.Copies.Count);
        Assert.Equal(3, viewModel.DuplicateSummary.Groups);
        Assert.Equal(4, viewModel.DuplicateSummary.ExtraCopies);
    }

    [Fact]
    public async Task A_refusal_says_in_one_sentence_why_nothing_was_done()
    {
        await using var screen = await ScreenFixture.CreateAsync();
        var viewModel = screen.ViewModel;
        var group = viewModel.DuplicateGroups.Single(candidate => candidate.Copies.Count == 2);
        var before = File.ReadAllBytes(group.Copies[1].FullPath);
        screen.Dialogs.Answer = true;
        // The file changes after Pearl looked at it, before the action checks it again.
        screen.Dialogs.Choose = dialog => File.AppendAllText(dialog.Remove[0].FullPath, "changed");

        var result = await viewModel.KeepSelectedDuplicatesAsync(group);

        Assert.False(result!.Succeeded);
        Assert.Equal(DuplicateResultTone.Refused, viewModel.DuplicateResult!.Tone);
        Assert.Equal("Nothing was removed", viewModel.DuplicateResult.Title);
        Assert.Equal("A file changed after Pearl checked it, so Pearl changed nothing. Check again, then try once more.", viewModel.DuplicateResult.Detail);
        Assert.Equal(0, screen.Bin.Calls);
        Assert.True(File.Exists(group.Copies[1].FullPath));
        Assert.True(File.ReadAllBytes(group.Copies[1].FullPath).Length > before.Length);
        Assert.Empty(await new TrashService().ListTrashAsync(screen.Paths));
    }

    [Fact]
    public async Task A_file_that_leaves_its_folder_without_reaching_the_Recycle_Bin_is_shown_as_an_incident()
    {
        await using var screen = await ScreenFixture.CreateAsync(bin: new FakeRecycleBin { LoseWithoutConfirmation = _ => true });
        var viewModel = screen.ViewModel;
        var group = viewModel.DuplicateGroups.Single(candidate => candidate.Copies.Count == 2);
        screen.Dialogs.Answer = true;

        await viewModel.KeepSelectedDuplicatesAsync(group);

        Assert.Equal(DuplicateResultTone.Incident, viewModel.DuplicateResult!.Tone);
        Assert.Equal("A file left its folder without reaching the Windows Recycle Bin", viewModel.DuplicateResult.Title);
        Assert.Contains("did not confirm", viewModel.DuplicateResult.Detail, StringComparison.Ordinal);
        Assert.Single(screen.Bin.Lost);
    }

    [Fact]
    public async Task While_the_check_runs_the_page_shows_its_progress_and_the_groups_found_so_far()
    {
        await using var screen = await ScreenFixture.CreateAsync(hash: false);
        var viewModel = screen.ViewModel;
        var now = new DateTimeOffset(2026, 10, 15, 14, 5, 0, TimeSpan.Zero);
        viewModel.DuplicatesClock = () => now;

        // Nothing hashed yet (the copy in Pearl Originals has its hash from the import): checking, nothing found.
        Assert.True(viewModel.IsDuplicateChecking);
        Assert.True(viewModel.IsDuplicateFirstCheckVisible);
        Assert.False(viewModel.IsDuplicateEmptyVisible);
        Assert.Equal("No exact copies found yet", viewModel.DuplicatesHeroTitle);
        var candidates = viewModel.DuplicateCheckStatus.Candidates;
        Assert.Equal(1, viewModel.DuplicateCheckStatus.Hashed);
        Assert.Equal($"Checking for exact copies · 1 of {candidates}", viewModel.DuplicateCheckProgressText);

        // A pass reports progress: the page follows (0 to 1 for the bar).
        viewModel.ApplyDuplicateHashProgress(new HashBackfillProgress(3, candidates - 1));
        Assert.Equal($"Checking for exact copies · 4 of {candidates}", viewModel.DuplicateCheckProgressText);
        Assert.Equal(4.0 / candidates, viewModel.DuplicateCheckProgress, 6);

        // Part of it is hashed: the groups found so far show while it goes on.
        await new HashBackfillRunner(screen.Paths).RunAsync();
        await viewModel.RefreshDuplicatesCoreAsync(CancellationToken.None);
        Assert.True(viewModel.IsDuplicateChecking);
        Assert.True(viewModel.HasDuplicateGroupsSoFar);
        Assert.Equal("3 groups found so far", viewModel.DuplicatesHeroTitle);
        Assert.False(viewModel.IsDuplicateFirstCheckVisible);

        // The pass ends: checked.
        viewModel.ApplyDuplicateHashProgress(new HashBackfillProgress(candidates - 1, candidates - 1));
        await viewModel.RefreshDuplicatesCoreAsync(CancellationToken.None);
        Assert.False(viewModel.IsDuplicateChecking);
        Assert.Equal("3 groups of exact copies", viewModel.DuplicatesHeroTitle);
        Assert.Equal($"Checked {LibraryShellViewModel.FormatDuplicateCheckTime(now, now)} · {candidates} photos and videos of the same size compared byte for byte", viewModel.DuplicateCheckLine);
        Assert.StartsWith("Checked today ", viewModel.DuplicateCheckLine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_library_without_duplicates_says_so_after_the_check()
    {
        await using var screen = await ScreenFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "one.jpg", DuplicateTestFiles.Content(900, 1));
            DuplicateTestFiles.Write(root, "two.jpg", DuplicateTestFiles.Content(900, 2));
        }, importShared: false);
        var viewModel = screen.ViewModel;

        Assert.False(viewModel.IsDuplicateChecking);
        Assert.True(viewModel.IsDuplicateEmptyVisible);
        Assert.False(viewModel.HasDuplicateGroupCount);
        Assert.Equal("No exact duplicates", viewModel.DuplicatesHeroTitle);
        Assert.Equal("Pearl compared 2 photos and videos byte for byte. Similar shots are in Similar photos.", viewModel.DuplicateEmptyText);
        Assert.False(viewModel.IsDuplicateToolbarVisible);
    }

    [Fact]
    public async Task The_keys_move_between_groups_and_copies_keep_with_Space_and_ask_with_Delete()
    {
        await using var screen = await ScreenFixture.CreateAsync();
        var viewModel = screen.ViewModel;
        screen.Dialogs.Answer = false;

        Assert.True(viewModel.HandleDuplicatesKey(Key.Down));
        var first = viewModel.FocusedDuplicateGroup!;
        Assert.Same(viewModel.DuplicateGroups[0], first);
        Assert.True(first.IsFocused);
        Assert.True(viewModel.HandleDuplicatesKey(Key.Down));
        var second = viewModel.FocusedDuplicateGroup!;
        Assert.Same(viewModel.DuplicateGroups[1], second);
        Assert.False(first.IsFocused);

        Assert.True(viewModel.HandleDuplicatesKey(Key.Right));
        var focused = second.Copies.Single(copy => copy.IsFocused);
        Assert.Same(second.Copies[1], focused);
        Assert.True(viewModel.HandleDuplicatesKey(Key.Space));
        Assert.Same(focused, second.Keeper);

        Assert.True(viewModel.HandleDuplicatesKey(Key.Left));
        Assert.True(viewModel.HandleDuplicatesKey(Key.Delete));
        var asked = Assert.Single(screen.Dialogs.Asked);
        Assert.Same(second.Copies[0], asked.Remove.Single());
        Assert.Same(focused, asked.Keep);
        Assert.Equal(0, screen.Bin.Calls);

        Assert.True(viewModel.HandleDuplicatesKey(Key.Up));
        Assert.Same(first, viewModel.FocusedDuplicateGroup);
        Assert.False(viewModel.HandleDuplicatesKey(Key.A));
    }

    [Fact]
    public async Task The_coordinator_reads_the_check_status_the_summary_and_thumbnails_without_changing_anything()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            DuplicateTestFiles.Write(root, "a.jpg", PairA);
            DuplicateTestFiles.Write(root, "Copy/a.jpg", PairA);
            DuplicateTestFiles.Write(root, "alone.jpg", DuplicateTestFiles.Content(700, 3));
        });
        var bin = new FakeRecycleBin();
        try
        {
            var coordinator = new DesktopLibraryCoordinator(duplicateRecycleBin: bin);
            var before = LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot);

            var waiting = await coordinator.GetDuplicateCheckStatusAsync(fixture.Paths);
            Assert.Equal(new DuplicateCheckStatus(2, 0), waiting);
            Assert.False(waiting.IsComplete);
            Assert.Equal(DuplicateSummary.Empty, await coordinator.GetDuplicateSummaryAsync(fixture.Paths));

            await coordinator.RunDuplicateHashingAsync(fixture.Paths, null);
            Assert.True((await coordinator.GetDuplicateCheckStatusAsync(fixture.Paths)).IsComplete);
            Assert.Equal(new DuplicateSummary(1, 1, 0, PairA.Length, 0, 1), await coordinator.GetDuplicateSummaryAsync(fixture.Paths));

            var ids = (await fixture.ListCatalogAsync()).Select(asset => asset.AssetId).Take(2).ToArray();
            var previews = await coordinator.GetAssetPreviewsAsync(fixture.Paths, ids);
            Assert.Equal(ids.Order(), previews.Select(preview => preview.AssetId).Order());
            Assert.Empty(await coordinator.GetAssetPreviewsAsync(fixture.Paths, []));

            // The pretend Recycle Bin given to the coordinator is the one the screen's checks use (never Windows' here).
            var group = (await coordinator.ListDuplicateGroupsAsync(fixture.Paths, new DuplicateGroupQuery())).Groups.Single();
            Assert.All(group.Copies, copy => Assert.True(copy.CanUseWindowsRecycleBin));
            Assert.Equal(0, bin.Calls);
            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.SourceRoot));
        }
        finally
        {
            bin.Dispose();
        }
    }

    [Fact]
    public void The_design_captures_pretend_Recycle_Bin_takes_only_its_own_synthetic_copies()
    {
        var work = TestLibraryFactory.CreateTempLibraryPath();
        var outside = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var synthetic = DesignCaptureLibrary.SyntheticRoot(work);
            var holding = Path.Combine(work, "Pretend Recycle Bin");
            DuplicateTestFiles.Write(synthetic, "Phone backup/IMG_1.JPG", PairA);
            DuplicateTestFiles.Write(outside, "Pictures/IMG_1.JPG", PairA);
            // A sibling whose name starts like the synthetic folder is not inside it.
            DuplicateTestFiles.Write(synthetic + " 2", "IMG_2.JPG", PairA);
            var real = Path.Combine(outside, "Pictures", "IMG_1.JPG");
            var lookalike = Path.Combine(synthetic + " 2", "IMG_2.JPG");
            var own = Path.Combine(synthetic, "Phone backup", "IMG_1.JPG");
            var bin = new DesignCaptureRecycleBin(synthetic, holding);

            Assert.False(bin.Check(real, PairA.Length).IsAvailable);
            Assert.Equal(DesignCaptureRecycleBin.NotSyntheticReason, bin.Check(real, PairA.Length).Reason);
            Assert.False(bin.Check(lookalike, PairA.Length).IsAvailable);
            var refused = bin.MoveToRecycleBin([real, lookalike]);
            Assert.All(refused, outcome => Assert.Equal(RecycleStatus.NotMoved, outcome.Status));
            Assert.All(refused, outcome => Assert.Equal(DesignCaptureRecycleBin.NotSyntheticReason, outcome.Reason));
            Assert.True(File.Exists(real));
            Assert.Equal(PairA, File.ReadAllBytes(real));
            Assert.True(File.Exists(lookalike));

            // Its own synthetic copy goes (into its holding folder, not the Windows Recycle Bin).
            Assert.True(bin.Check(own, PairA.Length).IsAvailable);
            Assert.Equal(RecycleStatus.Recycled, Assert.Single(bin.MoveToRecycleBin([own])).Status);
            Assert.False(File.Exists(own));
            Assert.Single(Directory.GetFiles(holding));

            // Without a capture work folder it takes nothing at all.
            var none = new DesignCaptureRecycleBin(null, null);
            Assert.False(none.Check(real, PairA.Length).IsAvailable);
            Assert.Equal(RecycleStatus.NotMoved, Assert.Single(none.MoveToRecycleBin([real])).Status);
            Assert.True(File.Exists(real));
            Assert.Empty(none.Recycled);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(work);
            TestLibraryFactory.DeleteTempLibrary(outside);
            TestLibraryFactory.DeleteTempLibrary(DesignCaptureLibrary.SyntheticRoot(work) + " 2");
        }
    }

    [Fact]
    public async Task The_duplicates_capture_does_nothing_on_a_library_that_is_not_the_captures_own()
    {
        var foreign = TestLibraryFactory.CreateTempLibraryPath();
        var output = TestLibraryFactory.CreateTempLibraryPath();
        var marked = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            // Someone's library with a photo folder next to it (in %TEMP% here, but without the capture's marker).
            var library = Path.Combine(foreign, "Library");
            DuplicateTestFiles.Write(foreign, "Pictures/IMG_1.JPG", PairA);
            DuplicateTestFiles.Write(foreign, "Pictures/Copy/IMG_1.JPG", PairA);
            Directory.CreateDirectory(library);
            Directory.CreateDirectory(output);
            var before = LibraryRootIndexingTests.SnapshotFiles(foreign);
            Assert.Null(DesignCaptureLibrary.TryGetWorkRoot(library));

            var root = DesignCaptureLibrary.TryGetWorkRoot(library);
            var bin = new DesignCaptureRecycleBin(root is null ? null : DesignCaptureLibrary.SyntheticRoot(root), root);
            var dialogs = new DesignCaptureDuplicateDialog { OnConfirm = _ => true };
            await DesignCaptureRunner.CaptureDuplicatesAsync(null!, null!, null!, bin, dialogs, library, output);

            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(foreign));
            Assert.Empty(Directory.GetFileSystemEntries(output));
            Assert.Empty(dialogs.Asked);
            Assert.Empty(bin.Recycled);

            // The capture's own library: in %TEMP%, with the marker capture-design.ps1 leaves next to it.
            Directory.CreateDirectory(marked);
            File.WriteAllText(Path.Combine(marked, DesignCaptureLibrary.MarkerName), "test");
            Assert.Equal(Path.GetFullPath(marked), DesignCaptureLibrary.TryGetWorkRoot(Path.Combine(marked, "Library")));
            Assert.Null(DesignCaptureLibrary.TryGetWorkRoot(null));
            // Outside %TEMP% the marker is not enough.
            Assert.Null(DesignCaptureLibrary.TryGetWorkRoot(Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "Pearl Library")));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(foreign);
            TestLibraryFactory.DeleteTempLibrary(output);
            TestLibraryFactory.DeleteTempLibrary(marked);
        }
    }

    [Fact]
    public void A_card_shows_same_file_busy_and_Live_Photo_copies_and_why_the_main_action_is_off()
    {
        var paths = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "pearl-duplicates-card"));

        // Two paths to one file: not a duplicate; neither can be removed, the group can't be resolved at once.
        var sameFile = Group(
            [Copy("a", "Photos", "IMG_1.JPG"), Copy("b", "Mirror", "IMG_1.JPG") with { SameFileAsAssetId = "a", CanUseWindowsRecycleBin = false }],
            suggested: "a");
        var mirror = sameFile.Copies.Single(copy => copy.AssetId == "b");
        Assert.True(mirror.IsSameFile);
        Assert.Equal("Same file as the copy in Photos", mirror.SameFileText);
        Assert.False(mirror.CanRemove);
        Assert.False(sameFile.CanKeepSelected);
        Assert.Contains("one file reached by two paths", sameFile.KeepSelectedBlockedReason, StringComparison.Ordinal);

        // A copy Windows is still moving: locked, with the reason.
        var busy = Group([Copy("a", "Photos", "IMG_2.JPG"), Copy("b", "Backup", "IMG_2.JPG") with { IsBusy = true }], suggested: "a");
        var locked = busy.Copies.Single(copy => copy.AssetId == "b");
        Assert.False(locked.CanBeKept);
        Assert.True(locked.IsBusy);
        Assert.Equal("Windows is busy", locked.PlaceTag);
        Assert.Contains("Windows is still moving", locked.KeepBlockedReason, StringComparison.Ordinal);
        Assert.False(locked.CanRemove);
        Assert.False(busy.CanKeepSelected);

        // A Live Photo whose movies differ: the main action is off and says why; LIVE · motion differs.
        var live = Group(
            [Copy("a", "Photos", "IMG_3.JPG", motionSize: 2000), Copy("b", "Backup", "IMG_3.JPG", motionSize: 2008)],
            suggested: "a",
            motion: DuplicateGroupMotion.Differs);
        Assert.Equal("LIVE · motion differs", live.LiveText);
        Assert.True(live.IsMotionDifferent);
        Assert.False(live.CanKeepSelected);
        Assert.Contains("Live Photo movies", live.KeepSelectedBlockedReason, StringComparison.Ordinal);
        Assert.True(live.IsHintWarning);
        Assert.False(live.Copies[1].CanRemove);

        // The suggestion and its reasons; the header's numbers.
        var suggested = Group(
            [Copy("a", "Photos", "IMG_4.JPG", favorite: true, albums: 2), Copy("o", null, "Originals/IMG_4.JPG")],
            suggested: "a");
        // T129: the reasons in words, from the rules in DuplicateKeepRules.
        Assert.Equal("Keep: it is in albums, it is in Favorites and it is in the main photo folder", suggested.SuggestionText);
        Assert.Equal("2 copies", suggested.CopiesTitle);
        Assert.Equal($"{DesktopMetadataFormatter.FormatFileSize(1000)} each", suggested.SizeText);
        Assert.Equal($"1 extra · {DesktopMetadataFormatter.FormatFileSize(1000)}", suggested.ExtraText);
        Assert.Equal("Keep selected, remove 1…", suggested.KeepSelectedText);
        Assert.Equal("Click the copy you want to keep.", suggested.HintText);
        Assert.Equal("In 2 albums", suggested.Copies[0].AlbumsText);
        Assert.Equal("Pearl Originals", suggested.Copies[1].PlaceTag);
        Assert.Equal(DuplicatePlaceTone.Accent, suggested.Copies[1].PlaceTone);
        Assert.Equal("Your folder", suggested.Copies[0].PlaceTag);

        DuplicateGroupViewModel Group(IReadOnlyList<DuplicateCopyView> copies, string suggested, DuplicateGroupMotion motion = DuplicateGroupMotion.NoMotion)
            => new(new DuplicateGroupView("hash", 1000, null, false, copies)
            {
                SuggestedKeeperId = suggested,
                SuggestionReasons = PearlPhotos.Workers.DuplicateKeepRules.Choose(copies, filesChecked: true).Reasons,
                Motion = motion
            }, paths);

        static DuplicateCopyView Copy(string id, string? folder, string relative, long? motionSize = null, bool favorite = false, int albums = 0)
            => new(
                id,
                folder is null ? DuplicateCopyLocation.PearlOriginals : DuplicateCopyLocation.LibraryFolder,
                folder is null ? null : "f-" + folder,
                folder,
                folder is null ? null : Path.Combine(Path.GetTempPath(), folder),
                relative,
                relative,
                1000,
                1,
                DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch,
                favorite,
                albums,
                motionSize is null ? null : id + "-motion",
                motionSize,
                null,
                IsRootAvailable: true)
            {
                FileExists = true,
                IsCloudOnly = false,
                CanUseWindowsRecycleBin = folder is not null,
                PlaceKind = folder is null ? DuplicatePlaceKind.PearlOriginals : DuplicatePlaceKind.PhotoFolder
            };
    }

    [Fact]
    public void The_sidebar_item_opens_the_screen_with_a_counter_instead_of_Later()
    {
        var xaml = SourceText.Read(SourcePath("src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var item = Regex.Match(xaml, @"<RadioButton x:Name=""DuplicatesNavItem"".*?</RadioButton>", RegexOptions.Singleline).Value;

        Assert.Contains(@"CommandParameter=""{x:Static desktop:LibraryShellViewModel.DuplicatesPage}""", item, StringComparison.Ordinal);
        Assert.Contains(@"ConverterParameter=Duplicates", item, StringComparison.Ordinal);
        Assert.Contains("DuplicateGroupCount", item, StringComparison.Ordinal);
        Assert.Contains("HasDuplicateGroupCount", item, StringComparison.Ordinal);
        Assert.DoesNotContain("IsEnabled=\"False\"", item, StringComparison.Ordinal);
        Assert.DoesNotContain("Later", item, StringComparison.Ordinal);
        Assert.Contains("<views:DuplicatesView", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void The_confirmation_is_a_Pearl_dialog_with_a_white_on_red_button_and_Cancel_first()
    {
        var dialog = SourceText.Read(SourcePath("src", "PearlPhotos.Desktop", "DuplicateRemovalWindow.xaml"));
        var code = SourceText.Read(SourcePath("src", "PearlPhotos.Desktop", "DuplicateRemovalWindow.xaml.cs"));
        var service = SourceText.Read(SourcePath("src", "PearlPhotos.Desktop", "Services", "IDuplicateRemovalDialogService.cs"));
        var components = SourceText.Read(SourcePath("src", "PearlPhotos.Desktop", "Themes", "PearlComponents.xaml"));

        Assert.StartsWith("<Window x:Class=\"PearlPhotos.Desktop.DuplicateRemovalWindow\"", dialog, StringComparison.Ordinal);
        Assert.Contains("new DuplicateRemovalWindow(dialog)", service, StringComparison.Ordinal);
        Assert.DoesNotContain("MessageBox", service + code, StringComparison.Ordinal);
        var remove = Regex.Match(dialog, @"<Button x:Name=""RemoveButton"".*?/>", RegexOptions.Singleline).Value;
        Assert.Contains(@"Style=""{StaticResource PearlDangerSolidButtonStyle}""", remove, StringComparison.Ordinal);
        Assert.DoesNotContain("IsDefault", remove, StringComparison.Ordinal);
        var cancel = Regex.Match(dialog, @"<Button x:Name=""CancelButton"".*?/>", RegexOptions.Singleline).Value;
        Assert.Contains(@"IsCancel=""True""", cancel, StringComparison.Ordinal);
        Assert.Contains("CancelButton.Focus()", code, StringComparison.Ordinal);
        // The danger style is the accent button's (white text, PearlOnAccentTextBrush) with a red fill.
        Assert.Contains(@"<Style x:Key=""PearlDangerSolidButtonStyle"" TargetType=""{x:Type Button}"" BasedOn=""{StaticResource PearlAccentButtonStyle}"">", components, StringComparison.Ordinal);
        Assert.Contains(@"<Setter Property=""Foreground"" Value=""{DynamicResource PearlOnAccentTextBrush}"" />", components, StringComparison.Ordinal);
        // T180: the block's title comes from the dialog ("Copies in your folders", with the count for many groups).
        Assert.Contains("{Binding FolderChoiceTitle}", dialog, StringComparison.Ordinal);
        Assert.Contains("HasLibraryFolderCopies", dialog, StringComparison.Ordinal);
        Assert.Contains("Move favorite and album membership to the copy you keep", dialog, StringComparison.Ordinal);
    }

    [Fact]
    public void The_screen_uses_theme_resources_only_and_removes_nothing_itself()
    {
        foreach (var file in new[]
                 {
                     SourcePath("src", "PearlPhotos.Desktop", "Views", "DuplicatesView.xaml"),
                     SourcePath("src", "PearlPhotos.Desktop", "DuplicateRemovalWindow.xaml")
                 })
        {
            Assert.DoesNotMatch("#[0-9A-Fa-f]{6,8}\\b", SourceText.Read(file));
        }

        // The screen's own code never touches files: every removal goes through the coordinator.
        foreach (var file in new[]
                 {
                     SourcePath("src", "PearlPhotos.Desktop", "ViewModels", "LibraryShellViewModel.Duplicates.cs"),
                     SourcePath("src", "PearlPhotos.Desktop", "ViewModels", "DuplicateGroupViewModel.cs"),
                     SourcePath("src", "PearlPhotos.Desktop", "ViewModels", "DuplicateRemovalDialogViewModel.cs"),
                     SourcePath("src", "PearlPhotos.Desktop", "Views", "DuplicatesView.xaml.cs")
                 })
        {
            var code = SourceText.Read(file);
            foreach (var forbidden in new[] { "File.Delete", "File.Move", "Directory.Delete", "FileSystem.", "SHFileOperation", "IFileOperation", "MoveToRecycleBin", "WindowsRecycleBin()" })
            {
                Assert.DoesNotContain(forbidden, code, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Folder_Import_marks_its_result_like_iPhone_Import()
    {
        var xaml = SourceText.Read(SourcePath("src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var result = Regex.Match(xaml, @"<StackPanel x:Name=""FolderImportResult"".*?<StackPanel VerticalAlignment=""Center"">", RegexOptions.Singleline).Value;

        // T55: the green check only when everything is in; a neutral stop; an amber warning when files couldn't be copied.
        Assert.Contains(@"Kind=""CheckCircle"" Variant=""Fill"" Size=""40"" Foreground=""{DynamicResource PearlIconSuccessBrush}""", result, StringComparison.Ordinal);
        Assert.Contains(@"Visibility=""{Binding IsFolderImportResultSuccess, Converter={StaticResource BoolToVisibility}}""", result, StringComparison.Ordinal);
        Assert.Contains(@"Visibility=""{Binding IsFolderImportResultStopped, Converter={StaticResource BoolToVisibility}}""", result, StringComparison.Ordinal);
        Assert.Contains(@"Visibility=""{Binding IsFolderImportResultProblem, Converter={StaticResource BoolToVisibility}}""", result, StringComparison.Ordinal);
        Assert.Contains(@"Kind=""Warning"" Size=""20"" Foreground=""{DynamicResource PearlWarningTextBrush}""", result, StringComparison.Ordinal);
        Assert.DoesNotContain(@"Variant"" Value=""Regular""", result, StringComparison.Ordinal);
    }

    private static string SourcePath(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine([directory!.FullName, .. parts]);
    }

    /// <summary>The confirmation, answered by the test (it records what was asked).</summary>
    private sealed class RecordingDuplicateDialog : IDuplicateRemovalDialogService
    {
        public List<DuplicateRemovalDialogViewModel> Asked { get; } = [];

        public bool Answer { get; set; }

        public Action<DuplicateRemovalDialogViewModel>? Choose { get; set; }

        public bool Confirm(DuplicateRemovalDialogViewModel dialog)
        {
            Asked.Add(dialog);
            Choose?.Invoke(dialog);
            return Answer;
        }
    }

    /// <summary>
    /// A library folder with three groups: Shared (two copies in the folder and one in Pearl Originals), PairA (two in the
    /// folder) and TripleB (three in the folder); hashed, opened in the shell on the Duplicates page.
    /// </summary>
    private sealed class ScreenFixture : IAsyncDisposable
    {
        private readonly IndexedRootFixture root;
        private readonly string importSource;

        private ScreenFixture(IndexedRootFixture root, string importSource, LibraryShellViewModel viewModel, RecordingDuplicateDialog dialogs, FakeRecycleBin bin)
        {
            this.root = root;
            this.importSource = importSource;
            ViewModel = viewModel;
            Dialogs = dialogs;
            Bin = bin;
        }

        public LibraryShellViewModel ViewModel { get; }

        public RecordingDuplicateDialog Dialogs { get; }

        public FakeRecycleBin Bin { get; }

        public LibraryPaths Paths => root.Paths;

        public string SourceRoot => root.SourceRoot;

        public static async Task<ScreenFixture> CreateAsync(Action<string>? populate = null, bool importShared = true, bool hash = true, FakeRecycleBin? bin = null)
        {
            var root = await IndexedRootFixture.CreateAsync(populate ?? (folder =>
            {
                DuplicateTestFiles.Write(folder, "keep.jpg", DuplicateTestFiles.Shared);
                DuplicateTestFiles.Write(folder, "Old/copy.jpg", DuplicateTestFiles.Shared);
                DuplicateTestFiles.Write(folder, "a.jpg", PairA);
                DuplicateTestFiles.Write(folder, "Backup/a.jpg", PairA);
                DuplicateTestFiles.Write(folder, "b.jpg", TripleB);
                DuplicateTestFiles.Write(folder, "Backup/b.jpg", TripleB);
                DuplicateTestFiles.Write(folder, "Backup/Old/b.jpg", TripleB);
            }));
            var importSource = TestLibraryFactory.CreateTempLibraryPath();
            if (importShared)
            {
                DuplicateTestFiles.Write(importSource, "imported.jpg", DuplicateTestFiles.Shared);
                await new FolderImportExecutor().PlanAndExecuteAsync(root.Paths, importSource);
            }

            if (hash)
            {
                await new HashBackfillRunner(root.Paths).RunAsync();
            }

            bin ??= new FakeRecycleBin();
            var dialogs = new RecordingDuplicateDialog();
            var viewModel = new LibraryShellViewModel(
                coordinator: new DesktopLibraryCoordinator(duplicateRecycleBin: bin),
                duplicateRemovalDialogService: dialogs);
            await viewModel.OpenLibraryAsync(root.Paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.DuplicatesPage);
            await viewModel.DuplicateListLoad;
            return new ScreenFixture(root, importSource, viewModel, dialogs, bin);
        }

        public async ValueTask DisposeAsync()
        {
            await ViewModel.ShutdownAsync();
            Bin.Dispose();
            TestLibraryFactory.DeleteTempLibrary(importSource);
            await root.DisposeAsync();
        }
    }
}
