using System.Diagnostics;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// iPhone Import's picker (T68, the owner's mock): the scan's items by month and day, newest first, "No date" last;
/// nothing ticked after a scan; the boxes of days and months (all, part "−", none) that tick what they can; Shift
/// ranges; Select all both ways and Clear; duplicates not copied leave what is in the library out of a box; items only
/// in iCloud can't be ticked; the filters; the totals. On a pretend iPhone of 30 000 items the picker opens and a month
/// is ticked fast.
/// </summary>
public sealed class IPhonePickerTests(ITestOutputHelper output)
{
    private static readonly DateTime Today = new(2026, 10, 28);

    [Fact]
    public void Items_are_grouped_by_month_and_day_newest_first_with_no_date_last_and_nothing_is_ticked()
    {
        var picker = Picker(
            Item("a", Today.AddHours(9)),
            Item("b", Today.AddDays(-1).AddHours(8)),
            Item("c", new DateTime(2026, 10, 26, 10, 0, 0)),
            Item("d", new DateTime(2026, 9, 3, 10, 0, 0)),
            Item("e", new DateTime(2025, 12, 31, 23, 0, 0)),
            Item("f", null));

        Assert.Equal(0, picker.SelectedCount);
        Assert.All(picker.Items, item => Assert.False(item.IsSelected));
        Assert.Equal(["October 2026", "September 2026", "December 2025", "No date"], picker.Months.Select(month => month.Label));
        Assert.Equal(
            ["Today", "Yesterday", "Monday, 26 October", "Thursday, 3 September", "Wednesday, 31 December 2025", "No date"],
            Days(picker).Select(day => day.Label));
        Assert.Equal(["a", "b", "c", "d", "e", "f"], picker.Shown.Select(item => item.CandidateId));
        Assert.Equal("3 items", picker.Months[0].Summary);
        // The month list on the right: the years and their months, without "No date".
        Assert.Equal([2026, 2025], picker.Years.Select(year => year.Year));
        Assert.Equal(["Oct", "Sep"], picker.Years[0].Months.Select(month => month.ShortLabel));
        // Rows: each month's header, then each day's header and its tiles.
        Assert.IsType<IPhonePickerGroup>(picker.Rows[0]);
        Assert.True(((IPhonePickerGroup)picker.Rows[0]).IsMonth);
        Assert.False(((IPhonePickerGroup)picker.Rows[1]).IsMonth);
        Assert.IsType<IPhonePickerTileRow>(picker.Rows[2]);
    }

    [Fact]
    public void The_box_of_a_day_and_of_a_month_ticks_all_shows_a_part_and_clears()
    {
        var picker = Picker(
            Item("a1", Today.AddHours(9)), Item("a2", Today.AddHours(8)), Item("a3", Today.AddHours(7)),
            Item("b1", Today.AddDays(-1).AddHours(9)), Item("b2", Today.AddDays(-1).AddHours(8)),
            Item("s1", new DateTime(2026, 9, 3, 10, 0, 0)));
        var today = Days(picker)[0];
        var yesterday = Days(picker)[1];
        var october = picker.Months[0];
        var september = picker.Months[1];

        // A day's box: all of it, the month shows a part ("−"), the next month nothing.
        picker.ToggleGroup(today);
        Assert.Equal(IPhonePickerCheck.All, today.Check);
        Assert.Equal(IPhonePickerCheck.None, yesterday.Check);
        Assert.Equal(IPhonePickerCheck.Some, october.Check);
        Assert.Equal(IPhonePickerCheck.None, september.Check);
        Assert.Equal(3, picker.SelectedCount);
        Assert.Equal("5 items · 3 selected", october.Summary);

        // One tile of the day cleared: the day shows a part too.
        picker.Click(picker.Items.Single(item => item.CandidateId == "a2"), shift: false);
        Assert.Equal(IPhonePickerCheck.Some, today.Check);

        // The month's box ticks all of it; again clears all of it.
        picker.ToggleGroup(october);
        Assert.Equal(IPhonePickerCheck.All, october.Check);
        Assert.Equal(IPhonePickerCheck.All, today.Check);
        Assert.Equal(IPhonePickerCheck.All, yesterday.Check);
        Assert.Equal(5, picker.SelectedCount);
        Assert.Equal(IPhonePickerCheck.None, september.Check);
        picker.ToggleGroup(october);
        Assert.Equal(IPhonePickerCheck.None, october.Check);
        Assert.Equal(IPhonePickerCheck.None, today.Check);
        Assert.Equal(0, picker.SelectedCount);

        // A part ticked: the box ticks the rest.
        picker.Click(picker.Items.Single(item => item.CandidateId == "b1"), shift: false);
        Assert.Equal(IPhonePickerCheck.Some, yesterday.Check);
        picker.ToggleGroup(yesterday);
        Assert.Equal(IPhonePickerCheck.All, yesterday.Check);
    }

    [Fact]
    public void Shift_click_ticks_everything_shown_between_and_can_clear_it_again()
    {
        var items = Enumerable.Range(0, 8).Select(index => Item($"i{index}", Today.AddMinutes(-index * 10))).ToArray();
        items[4] = Item("cloud", Today.AddMinutes(-40), access: IPhoneMediaAccessStatus.ICloudOnlyPossible);
        var picker = Picker(items);
        var shown = picker.Shown;

        picker.Click(shown[1], shift: false);
        picker.Click(shown[6], shift: true);
        Assert.Equal(["i1", "i2", "i3", "i5", "i6"], picker.Items.Where(item => item.IsSelected).Select(item => item.CandidateId));
        Assert.False(shown[4].IsSelected);

        // Shift-click on a ticked one clears the range from the last one clicked.
        picker.Click(shown[3], shift: true);
        Assert.Equal(["i1", "i2"], picker.Items.Where(item => item.IsSelected).Select(item => item.CandidateId).Order());

        // Shift+arrows: from where the range started to the keyboard's tile.
        picker.Clear();
        picker.SetCurrent(shown[0]);
        picker.Anchor = shown[0];
        picker.ExtendTo(picker.Neighbour(shown[0], 1, 0)!);
        picker.ExtendTo(picker.Neighbour(picker.Current, 1, 0)!);
        Assert.Equal(["i0", "i1", "i2"], picker.Items.Where(item => item.IsSelected).Select(item => item.CandidateId));
        Assert.True(shown[2].IsCurrent);
        Assert.False(shown[0].IsCurrent);
    }

    [Fact]
    public void Select_all_both_ways_and_clear_and_items_only_in_iCloud_are_never_ticked()
    {
        var picker = Picker(
            Item("new1", Today.AddHours(9)),
            Item("new2", Today.AddHours(8)),
            Item("unsure", Today.AddHours(7), planning: IPhoneMediaPlanningStatus.Unknown),
            Item("lib", Today.AddHours(6), planning: IPhoneMediaPlanningStatus.LikelyExisting),
            Item("cloud", Today.AddHours(5), access: IPhoneMediaAccessStatus.ICloudOnlyPossible));
        var cloud = picker.Items.Single(item => item.CandidateId == "cloud");

        Assert.Equal(5, picker.FoundCount);
        Assert.Equal(3, picker.NewCount);
        Assert.Equal(1, picker.InLibraryCount);
        Assert.Equal(1, picker.CantCopyCount);
        Assert.True(picker.CantCopyIsICloud);
        Assert.Equal("Only in iCloud", cloud.StateTag);
        Assert.Equal("In library", picker.Items.Single(item => item.CandidateId == "lib").StateTag);

        // "Don't copy duplicates": the new ones (and the one Pearl couldn't place), not what is in the library.
        picker.SelectAll(copyDuplicates: false);
        Assert.Equal(["new1", "new2", "unsure"], Ticked(picker));
        Assert.False(picker.CopyDuplicates);

        // "Copy duplicates too": everything that can be copied.
        picker.SelectAll(copyDuplicates: true);
        Assert.Equal(["lib", "new1", "new2", "unsure"], Ticked(picker));
        Assert.Equal(1, picker.SelectedInLibrary);

        picker.Clear();
        Assert.Empty(Ticked(picker));
        Assert.Equal(0, picker.SelectedCount);
        Assert.Equal(0, picker.SelectedBytes);

        // Only in iCloud: a click does nothing, a day's box passes it by.
        Assert.Empty(picker.Click(cloud, shift: false));
        Assert.False(cloud.IsSelected);
        picker.ToggleGroup(Days(picker)[0]);
        Assert.False(cloud.IsSelected);
        Assert.Equal(IPhonePickerCheck.All, Days(picker)[0].Check);
    }

    [Fact]
    public void With_duplicates_not_copied_a_box_leaves_what_is_already_in_the_library_out()
    {
        var picker = Picker(
            Item("new", Today.AddHours(9)),
            Item("lib1", Today.AddHours(8), planning: IPhoneMediaPlanningStatus.LikelyExisting),
            Item("lib2", Today.AddHours(7), planning: IPhoneMediaPlanningStatus.LikelyExisting));
        var day = Days(picker)[0];

        picker.ToggleGroup(day);
        Assert.Equal(["new"], Ticked(picker));
        // All it would tick is ticked: the box is full.
        Assert.Equal(IPhonePickerCheck.All, day.Check);
        Assert.Equal("3 items · 2 in library · 1 selected", day.Summary);

        // Copied again: the box now ticks them too, and shows a part until it does.
        picker.SetCopyDuplicates(true);
        Assert.Equal(IPhonePickerCheck.Some, day.Check);
        picker.ToggleGroup(day);
        Assert.Equal(["lib1", "lib2", "new"], Ticked(picker));
        Assert.Equal(2, picker.SelectedInLibrary);

        // Back to not copied: what is in the library is cleared.
        var cleared = picker.SetCopyDuplicates(false);
        Assert.Equal(["lib1", "lib2"], cleared.Select(item => item.CandidateId).Order());
        Assert.Equal(["new"], Ticked(picker));
        Assert.Equal(0, picker.SelectedInLibrary);

        // Only items already in the library in a day: no box to tick while duplicates are not copied.
        var onlyLibrary = Picker(Item("lib", Today.AddHours(8), planning: IPhoneMediaPlanningStatus.LikelyExisting));
        Assert.False(Days(onlyLibrary)[0].CanCheck);
        onlyLibrary.SetCopyDuplicates(true);
        Assert.True(Days(onlyLibrary)[0].CanCheck);
    }

    [Fact]
    public void The_filters_and_kinds_show_their_items_and_a_box_ticks_only_what_is_shown()
    {
        var picker = Picker(
            Item("photo", Today.AddHours(9)),
            Item("video", Today.AddHours(8), type: MediaType.Video),
            Item("lib", Today.AddHours(7), planning: IPhoneMediaPlanningStatus.LikelyExisting),
            Item("cloud", Today.AddHours(6), access: IPhoneMediaAccessStatus.ICloudOnlyPossible));

        picker.SetFilter(IPhonePickerFilter.New, IPhonePickerKind.PhotosAndVideos);
        Assert.Equal(["photo", "video"], picker.Shown.Select(item => item.CandidateId));
        picker.SetFilter(IPhonePickerFilter.InLibrary, IPhonePickerKind.PhotosAndVideos);
        Assert.Equal(["lib"], picker.Shown.Select(item => item.CandidateId));
        picker.SetFilter(IPhonePickerFilter.CantCopy, IPhonePickerKind.PhotosAndVideos);
        Assert.Equal(["cloud"], picker.Shown.Select(item => item.CandidateId));
        picker.SetFilter(IPhonePickerFilter.All, IPhonePickerKind.Videos);
        Assert.Equal(["video"], picker.Shown.Select(item => item.CandidateId));
        picker.SetFilter(IPhonePickerFilter.All, IPhonePickerKind.Photos);
        Assert.Equal(["photo", "lib", "cloud"], picker.Shown.Select(item => item.CandidateId));

        // Photos only: the day's box ticks the photo it shows, not the video it hides.
        picker.ToggleGroup(Days(picker)[0]);
        Assert.Equal(["photo"], Ticked(picker));
        picker.SetFilter(IPhonePickerFilter.All, IPhonePickerKind.PhotosAndVideos);
        Assert.Equal(IPhonePickerCheck.Some, Days(picker)[0].Check);
        Assert.Equal(["photo"], Ticked(picker));
        picker.SetFilter(IPhonePickerFilter.New, IPhonePickerKind.PhotosAndVideos);
        Assert.Empty(picker.Rows.OfType<IPhonePickerGroup>().Where(group => group.Count == 0));
    }

    [Fact]
    public void The_totals_say_how_many_how_much_and_from_how_many_days()
    {
        var picker = Picker(
            Item("a", Today.AddHours(9), size: 1_000_000),
            Item("b", Today.AddHours(8), size: 2_000_000),
            Item("c", Today.AddDays(-3), size: 500_000),
            Item("n", null, size: 100));

        picker.ToggleGroup(Days(picker)[0]);
        Assert.Equal(2, picker.SelectedCount);
        Assert.Equal(3_000_000, picker.SelectedBytes);
        Assert.Equal(1, picker.SelectedDays);
        picker.Click(picker.Items.Single(item => item.CandidateId == "c"), shift: false);
        Assert.Equal(2, picker.SelectedDays);
        // An item without a date is not from a day.
        picker.Click(picker.Items.Single(item => item.CandidateId == "n"), shift: false);
        Assert.Equal(4, picker.SelectedCount);
        Assert.Equal(2, picker.SelectedDays);
        Assert.Equal(3_500_100, picker.SelectedBytes);

        // The tiles' layout: as many as fit the width, rows cut again without grouping again.
        var day = Days(picker)[0];
        picker.SetLayout(1, 120, 6);
        Assert.Equal(2, picker.Rows.OfType<IPhonePickerTileRow>().Count(row => ReferenceEquals(row.Day, day)));
        Assert.Same(day, Days(picker)[0]);
        Assert.Equal(IPhonePickerCheck.All, day.Check);
    }

    [Fact]
    public void The_tooltip_has_the_name_the_date_and_the_size_and_a_video_its_length()
    {
        var item = Item("a", new DateTime(2024, 5, 1, 14, 3, 0), size: 2_400_000);
        Assert.Equal("IMG_a.JPG", item.ToolTip.Split('\n')[0]);
        Assert.Matches(@"^1 May 2024 · .+ · 2[.,]3 MB$", item.ToolTip.Split('\n')[1]);
        var video = Item("v", Today, type: MediaType.Video, duration: 65_000);
        Assert.Equal("1:05", video.VideoLength);
        Assert.Equal("", Item("p", Today).VideoLength);
    }

    [Trait("Category", "Slow")]
    [Trait("Category", "Timing")]
    [Fact]
    public async Task A_fake_iphone_of_30000_items_opens_the_picker_and_ticks_a_month_fast()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = new RealisticFakeIPhone().AddCameraRoll(30_000);
        var (scanner, executor) = phone.Pipeline();
        var coordinator = new DesktopLibraryCoordinator(
            iphoneDeviceDetector: new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(phone)),
            iphoneMediaScanner: scanner,
            iphoneImportExecutor: executor);
        var viewModel = new LibraryShellViewModel(coordinator: coordinator);
        try
        {
            await viewModel.OpenLibraryAsync(library.Paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
            await viewModel.RefreshIPhoneDevicesAsync();
            var load = MachineLoad.Start();
            var timer = Stopwatch.StartNew();
            await viewModel.ScanIPhoneAsync();
            var scanned = timer.Elapsed;
            Assert.Equal(IPhoneImportState.Reviewed, viewModel.IPhoneImportState);
            Assert.Equal(30_000, viewModel.IPhoneFoundCount);
            Assert.Equal(0, viewModel.IPhoneSelectedCount);

            // The picker on its own: group 30 000 items, then cut them into rows for a window's width.
            timer.Restart();
            viewModel.IPhonePicker.Load(viewModel.IPhonePicker.Items.ToList());
            var grouped = timer.Elapsed;
            timer.Restart();
            viewModel.SetIPhoneGridWidth(1180);
            var laidOut = timer.Elapsed;
            var rows = viewModel.IPhonePickerRows.Count;
            Assert.InRange(rows, 30_000 / 9, 30_000 / 4);

            // A month's box: ticked, then cleared; its days follow, the other months don't.
            var month = viewModel.IPhonePicker.Months[viewModel.IPhonePicker.Months.Count / 2];
            timer.Restart();
            viewModel.ToggleIPhoneGroupCommand.Execute(month);
            var ticked = timer.Elapsed;
            Assert.Equal(IPhonePickerCheck.All, month.Check);
            Assert.Equal(month.Count, viewModel.IPhoneSelectedCount);
            Assert.All(viewModel.IPhonePicker.Months.Where(other => !ReferenceEquals(other, month)), other => Assert.Equal(IPhonePickerCheck.None, other.Check));
            timer.Restart();
            await viewModel.FlushIPhoneSelectionAsync();
            var saved = timer.Elapsed;
            Assert.Equal(month.Count, await new ImportSessionItemRepository(library.Paths).CountSelectedEligibleAsync(viewModel.IPhoneScanImportSessionId));
            timer.Restart();
            viewModel.ToggleIPhoneGroupCommand.Execute(month);
            var cleared = timer.Elapsed;
            Assert.Equal(0, viewModel.IPhoneSelectedCount);

            // Select all, every one of 30 000.
            timer.Restart();
            viewModel.SelectAllIPhoneNewCommand.Execute(null);
            var all = timer.Elapsed;
            Assert.Equal(30_000, viewModel.IPhoneSelectedCount);
            timer.Restart();
            await viewModel.FlushIPhoneSelectionAsync();
            var allSaved = timer.Elapsed;
            Assert.Equal(30_000, await new ImportSessionItemRepository(library.Paths).CountSelectedEligibleAsync(viewModel.IPhoneScanImportSessionId));

            output.WriteLine($"30k: scan and picker {scanned.TotalMilliseconds:0} ms; picker grouping {grouped.TotalMilliseconds:0} ms; rows {laidOut.TotalMilliseconds:0} ms ({rows} rows, {viewModel.IPhonePicker.Months.Count} months)");
            output.WriteLine($"30k: month box ({month.Count} items) {ticked.TotalMilliseconds:0.0} ms, saved {saved.TotalMilliseconds:0} ms, cleared {cleared.TotalMilliseconds:0.0} ms");
            output.WriteLine($"30k: Select all {all.TotalMilliseconds:0.0} ms, saved {allSaved.TotalMilliseconds:0} ms");
            var loadText = load.Describe();
            Assert.True(grouped < TimeSpan.FromSeconds(1), $"Grouping took {grouped}. {loadText}");
            Assert.True(laidOut < TimeSpan.FromMilliseconds(300), $"Rows took {laidOut}. {loadText}");
            Assert.True(ticked < TimeSpan.FromMilliseconds(100), $"A month's box took {ticked}. {loadText}");
            Assert.True(all < TimeSpan.FromMilliseconds(500), $"Select all took {all}. {loadText}");
        }
        finally
        {
            await viewModel.ShutdownAsync();
        }
    }

    private static IPhonePickerModel Picker(params IPhoneMediaCandidateRowViewModel[] items)
    {
        var picker = new IPhonePickerModel();
        picker.Load(items, Today);
        picker.SetLayout(4, 120, 6);
        return picker;
    }

    private static List<IPhonePickerGroup> Days(IPhonePickerModel picker)
        => picker.Rows.OfType<IPhonePickerGroup>().Where(group => !group.IsMonth).ToList();

    private static List<string> Ticked(IPhonePickerModel picker)
        => picker.Items.Where(item => item.IsSelected).Select(item => item.CandidateId).Order(StringComparer.Ordinal).ToList();

    private static IPhoneMediaCandidateRowViewModel Item(
        string id,
        DateTime? local,
        IPhoneMediaPlanningStatus planning = IPhoneMediaPlanningStatus.New,
        IPhoneMediaAccessStatus access = IPhoneMediaAccessStatus.Readable,
        MediaType type = MediaType.Photo,
        long size = 1_000,
        long? duration = null)
    {
        DateTimeOffset? taken = local is { } value ? new DateTimeOffset(value, TimeZoneInfo.Local.GetUtcOffset(value)) : null;
        return new IPhoneMediaCandidateRowViewModel(new IPhoneMediaCandidate(
            id,
            "device",
            "Test iPhone",
            $"IMG_{id}.{(type == MediaType.Video ? "MOV" : "JPG")}",
            type == MediaType.Video ? ".MOV" : ".JPG",
            type,
            $"fingerprint-{id}",
            planning,
            access,
            FileSize: size,
            CreatedAtUtc: taken,
            ModifiedAtUtc: taken,
            DurationMs: duration));
    }
}
