using System.IO;
using System.Windows;
using System.Windows.Threading;
using PearlPhotos.Desktop.Views;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// The check of the iPhone (T73d, -Only checkbar), on the pretend iPhone: its list with the bar in each state (not
    /// ready yet, reading with ticks that stay, finished with New since last visit, waiting for an unlock, stopped), a first
    /// scan with the same bar, and
    /// how far the tiles moved on screen when the bar came and went (check-bar-still.txt: it should say 0).
    /// </summary>
    private static async Task CaptureIPhoneCheckBarAsync(
        MainWindow window,
        LibraryShellViewModel viewModel,
        DesignCaptureIPhone phone,
        DesignCaptureIPhoneMediaScanner scanner,
        string libraryPath,
        string outputDirectory)
    {
        void SaveAs(string name)
        {
            ParkPointerOutside(window);
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"check-{name}.png"));
            Console.WriteLine($"Design capture saved: check-{name}.png");
        }

        async Task SettleAsync()
        {
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            for (var pass = 0; pass < 3; pass++)
            {
                await Task.Delay(400).ConfigureAwait(true);
                await viewModel.IPhoneThumbnails.WhenIdleAsync().ConfigureAwait(true);
            }

            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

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
            count: 120,
            known: 6,
            dateOf: index => evening.AddDays(-(index / 5 + index / 15 * 2)).AddMinutes(-(index % 5) * 47),
            unreadableInICloud: true);
        var destination = Path.Combine(workRoot, "Photos", "iPhone");
        Directory.CreateDirectory(destination);

        // The frames are set by hand: no look at the pretend iPhone goes on reading behind them.
        viewModel.IPhonePresenceInterval = TimeSpan.Zero;
        viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
        phone.State = DesignCaptureIPhone.Connection.Ready;
        await viewModel.RefreshIPhoneDevicesAsync().ConfigureAwait(true);
        viewModel.IPhoneDestinationFolderPath = destination;

        // A first scan has the same bar, on its card.
        scanner.Hold = new TaskCompletionSource();
        var firstScan = viewModel.ScanIPhoneAsync();
        await Task.Delay(300).ConfigureAwait(true);
        ParkPointerOutside(window);
        viewModel.ReportIPhoneScanDetail(new PearlPhotos.Import.IPhoneScanProgress(0, DateTimeOffset.UtcNow, PearlPhotos.Import.IPhoneRememberingScanner.PhaseReading, FilesToRead: 535, FilesRead: 120, FoldersToRead: 2));
        await Task.Delay(800).ConfigureAwait(true);
        SaveAs("6-first-scan");
        scanner.Hold.SetResult();
        scanner.Hold = null;
        await firstScan.ConfigureAwait(true);
        await SettleAsync().ConfigureAwait(true);

        // Two ticks made before the check came back: they show through it.
        var ticked = viewModel.IPhonePicker.Shown.Where(row => row.IsSelectionEnabled && !row.IsInLibrary).Take(2).ToList();
        var newest = viewModel.IPhoneMediaCandidates.Where(row => !row.IsInLibrary && row.IsSelectionEnabled)
            .OrderByDescending(row => row.Candidate.CreatedAtUtc).Take(4).Select(row => row.OriginalFilename).ToArray();

        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Preparing, 0, 0, 0, 0, []);
        await SettleAsync().ConfigureAwait(true);
        foreach (var bar in FindAll<PearlProgress>(window).Where(bar => bar.IsVisible && bar.IsIndeterminate))
        {
            bar.StopSegmentForCapture(0.35);
        }

        SaveAs("1-not-ready");

        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.None, 0, 0, 0, 0, []);
        foreach (var row in ticked)
        {
            viewModel.ClickIPhoneTile(row, shift: false);
        }

        await viewModel.FlushIPhoneSelectionAsync().ConfigureAwait(true);
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Reading, 412, 535, 0, 2, []);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("2-reading");

        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Waiting, 412, 535, 0, 2, []);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("4-waiting");

        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.None, 0, 0, 0, 0, []);
        foreach (var row in ticked)
        {
            viewModel.ClickIPhoneTile(row, shift: false);
        }

        await viewModel.FlushIPhoneSelectionAsync().ConfigureAwait(true);
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.None, 0, 0, 0, 0, newest);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("3-ready");

        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Stopped, 0, 0, 0, 0, []);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("5-stopped");

        // Locked from the moment it was connected, no figures yet: the empty bar is in the warning colour (T80).
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Waiting, 0, 0, 0, 0, []);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("7-waiting-no-figures");

        // The first short listing (T80): Not all shown, the line, no bar and no Stop, all closed.
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Waiting, 0, 0, 0, 0, [], shortListing: true);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("8-short-listing");

        // The bar coming and going, with the list scrolled: where a tile in the middle is on screen, each time.
        viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.None, 0, 0, 0, 0, []);
        await SettleAsync().ConfigureAwait(true);
        var lines = new List<string>();
        if (FindAll<IPhoneImportView>(window).FirstOrDefault() is { GridScroller: { } scroller } && FindNamed(window, "IPhoneGrid") is { } grid)
        {
            scroller.ScrollToVerticalOffset(600);
            await SettleAsync().ConfigureAwait(true);
            var tile = FindAll<System.Windows.Controls.Button>(grid).First(button => button.DataContext is IPhoneMediaCandidateRowViewModel && button.TranslatePoint(new Point(), grid).Y > 150);
            var root = (FrameworkElement)window.Content;
            double Place() => tile.TranslatePoint(new Point(), root).Y;
            var before = Place();
            viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.Reading, 412, 535, 0, 2, []);
            await SettleAsync().ConfigureAwait(true);
            var withBar = Place();
            viewModel.ShowIPhoneCheckForCapture(IPhoneCheckPhase.None, 0, 0, 0, 0, []);
            await SettleAsync().ConfigureAwait(true);
            var after = Place();
            lines.Add($"The tile moved {withBar - before:0.#} px when the bar came, {after - withBar:0.#} px when it went (offset now {scroller.VerticalOffset:0}).");
        }

        await File.WriteAllLinesAsync(Path.Combine(outputDirectory, "check-bar-still.txt"), lines).ConfigureAwait(true);
        foreach (var line in lines)
        {
            Console.WriteLine(line);
        }
    }
}
