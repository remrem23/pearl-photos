using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using PearlPhotos.Desktop.Views;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// iPhone Import's picker (T68, -Only picker), on the pretend iPhone: after the scan (nothing ticked), a day ticked, a
    /// month ticked with part of the next one ("−"), the Select all menu, the filter Already in library, and a camera
    /// roll of 30 000 items scrolled to its middle with a month ticked. How long the 30 000 took to open and to tick a
    /// month goes to picker-timings.txt.
    /// </summary>
    private static async Task CaptureIPhonePickerAsync(
        MainWindow window,
        LibraryShellViewModel viewModel,
        DesignCaptureIPhone phone,
        string libraryPath,
        string outputDirectory)
    {
        var root = (FrameworkElement)window.Content;

        void SaveAs(string name, FrameworkElement? popup = null, Point at = default)
        {
            ParkPointerOutside(window);
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"picker-{name}.png"), popup, at);
            Console.WriteLine($"Design capture saved: picker-{name}.png");
        }

        async Task SettleAsync()
        {
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            for (var pass = 0; pass < 3; pass++)
            {
                await Task.Delay(400).ConfigureAwait(true);
                await viewModel.IPhoneThumbnails.WhenIdleAsync().ConfigureAwait(true);
            }

            await Task.Delay(300).ConfigureAwait(true);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        IPhoneImportView? View() => FindAll<IPhoneImportView>(window).FirstOrDefault();

        // The phone's photos: copies of the library's own, spread over the last weeks (five a day, two days off after
        // three), the first few exact copies of photos already in the library.
        var paths = PearlPhotos.Core.LibraryPaths.FromRoot(libraryPath);
        var photos = (await new PearlPhotos.Storage.AssetRepository(paths).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == PearlPhotos.Core.MediaType.Photo && !asset.IsDeleted)
            .Select(asset => (
                Path: PearlPhotos.Core.AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset) ?? "",
                asset.OriginalFilename,
                Date: asset.ModifiedAtUtc ?? asset.TakenAtUtc ?? asset.ImportedAtUtc))
            .Where(photo => File.Exists(photo.Path))
            .OrderBy(photo => photo.OriginalFilename, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var workRoot = Path.GetDirectoryName(Path.GetFullPath(libraryPath))!;
        var now = DateTimeOffset.Now;
        var evening = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset).AddHours(Math.Max(1, now.Hour));
        phone.Load(
            photos,
            Path.Combine(workRoot, "Pretend iPhone"),
            count: 150,
            known: 10,
            dateOf: index => evening.AddDays(-(index / 5 + index / 15 * 2)).AddMinutes(-(index % 5) * 47),
            unreadableInICloud: true);
        var destination = Path.Combine(workRoot, "Photos", "iPhone");
        Directory.CreateDirectory(destination);

        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
        phone.State = DesignCaptureIPhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        viewModel.IPhoneDestinationFolderPath = destination;
        await viewModel.ScanIPhoneAsync().ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        Console.WriteLine($"Picker: {viewModel.IPhoneCountsLine}; selected {viewModel.IPhoneSelectedCount}; {viewModel.IPhonePicker.Months.Count} months, {viewModel.IPhonePickerRows.Count} rows.");
        SaveAs("scanned");

        // A day ticked: its box checked, its month "−", the totals at the bottom.
        var day = viewModel.IPhonePickerRows.OfType<IPhonePickerGroup>().First(group => !group.IsMonth && group.CanCheck);
        viewModel.ToggleIPhoneGroupCommand.Execute(day);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("day");

        // A month ticked, and one day of the month before it: where they meet, checked above and "−" below.
        await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.Manual).ConfigureAwait(true);
        ExecuteNow(viewModel.ClearIPhoneSelectionCommand);
        await viewModel.FlushIPhoneSelectionAsync().ConfigureAwait(true);
        var months = viewModel.IPhonePicker.Months;
        viewModel.ToggleIPhoneGroupCommand.Execute(months[0]);
        if (months.Count > 1)
        {
            var before = viewModel.IPhonePickerRows.OfType<IPhonePickerGroup>().First(group => !group.IsMonth && ReferenceEquals(group.Month, months[1]));
            viewModel.ToggleIPhoneGroupCommand.Execute(before);
            if (View() is { } view)
            {
                view.JumpTo(months[1]);
                view.GridScroller?.ScrollToVerticalOffset(Math.Max(0, view.GridScroller.VerticalOffset - 260));
            }
        }

        await SettleAsync().ConfigureAwait(true);
        View()?.UpdateStickyMonth();
        SaveAs("month");

        // Select all's menu, over the top of the grid.
        View()?.GridScroller?.ScrollToTop();
        ExecuteNow(viewModel.ClearIPhoneSelectionCommand);
        await viewModel.FlushIPhoneSelectionAsync().ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);
        if (FindNamed(window, "IPhoneSelectAllMenu") is System.Windows.Controls.Primitives.Popup { } menu
            && FindNamed(window, "IPhoneSelectAllButton") is FrameworkElement button)
        {
            menu.IsOpen = true;
            await SettleAsync().ConfigureAwait(true);
            if (menu.Child is FrameworkElement panel)
            {
                var at = button.TranslatePoint(new Point(menu.HorizontalOffset, button.ActualHeight + menu.VerticalOffset), root);
                SaveAs("select-all-menu", panel, at);
            }

            menu.IsOpen = false;
        }

        // The filter Already in library: the exact copies, a little paler, with "In library".
        viewModel.SetIPhoneFilter(IPhonePickerFilter.InLibrary, IPhonePickerKind.PhotosAndVideos);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("filter-in-library");
        viewModel.SetIPhoneFilter(IPhonePickerFilter.All, IPhonePickerKind.PhotosAndVideos);

        // 30 000 items: how long the picker takes to be on screen after the scan, and to tick a month in the middle.
        phone.LoadLarge(photos, 30_000);
        var timer = Stopwatch.StartNew();
        await viewModel.ScanIPhoneAsync().ConfigureAwait(true);
        var scanned = timer.Elapsed;
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Render);
        var shown = timer.Elapsed;
        var middle = viewModel.IPhonePicker.Months[viewModel.IPhonePicker.Months.Count / 2];
        timer.Restart();
        View()?.JumpTo(middle);
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Render);
        var jumped = timer.Elapsed;
        timer.Restart();
        viewModel.ToggleIPhoneGroupCommand.Execute(middle);
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Render);
        var ticked = timer.Elapsed;
        timer.Restart();
        await viewModel.FlushIPhoneSelectionAsync().ConfigureAwait(true);
        var saved = timer.Elapsed;
        View()?.GridScroller?.ScrollToVerticalOffset((View()?.GridScroller?.VerticalOffset ?? 0) + 420);
        await SettleAsync().ConfigureAwait(true);
        View()?.UpdateStickyMonth();
        SaveAs("30k-middle");
        var timings = $"""
            Picker with {viewModel.IPhoneFoundCount:N0} items ({viewModel.IPhonePickerRows.Count:N0} rows, {viewModel.IPhonePicker.Months.Count} months)
            Scan of the pretend iPhone until the picker is there: {scanned.TotalMilliseconds:0} ms; on screen (first layout): {shown.TotalMilliseconds:0} ms
            Jump to {middle.Label}: {jumped.TotalMilliseconds:0} ms
            Tick {middle.Label} ({middle.Count:N0} items), with the page drawn again: {ticked.TotalMilliseconds:0} ms; saved to the scan session: {saved.TotalMilliseconds:0} ms
            Thumbnails asked: {viewModel.IPhoneThumbnails.RequestedIds.Distinct().Count():N0} (only tiles on screen ask)
            """;
        await File.WriteAllTextAsync(Path.Combine(outputDirectory, "picker-timings.txt"), timings).ConfigureAwait(true);
        Console.WriteLine(timings);
    }
}
