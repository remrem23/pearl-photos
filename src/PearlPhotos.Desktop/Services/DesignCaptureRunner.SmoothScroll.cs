using System.IO;
using System.Windows;
using System.Windows.Input;
using ImageMagick;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// Smooth scrolling (smooth-scroll-*), on the capture's own temporary library only: a library folder of synthetic photos
    /// (the samples without EXIF) over 40 days of 6 to 48 photos, so days span several rows. Frames: the grid stopped in
    /// the middle of a row, the sticky day header in the middle of a day and while the next day pushes it, a wheel notch in
    /// slow motion (frames and a GIF), and a scrubber drag that stops inside a row.
    /// </summary>
    private static async Task CaptureSmoothScrollAsync(MainWindow window, LibraryShellViewModel viewModel, DesktopLibraryCoordinator coordinator, string libraryPath, string outputDirectory)
    {
        if (DesignCaptureLibrary.TryGetWorkRoot(libraryPath) is not { } workRoot)
        {
            Console.WriteLine($"Smooth scroll capture skipped: not a capture library ({libraryPath}).");
            return;
        }

        var paths = LibraryPaths.FromRoot(libraryPath);
        var samples = (await new PearlPhotos.Storage.AssetRepository(paths).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == MediaType.Photo && !asset.IsDeleted)
            .Select(asset => AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset) ?? "")
            .Where(File.Exists)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var days = Path.Combine(workRoot, "Synthetic days");
        var number = 0;
        for (var day = 0; day < 40; day++)
        {
            var count = 6 + ((day * 17) % 43);
            var date = new DateTime(2024, 9, 30, 18, 0, 0, DateTimeKind.Local).AddDays(-day * 2);
            for (var index = 0; index < count; index++)
            {
                MakePhoto(samples[number % samples.Count], Path.Combine(days, $"{date:yyyy-MM-dd}", $"IMG_{number:0000}.jpg"), date.AddMinutes(-index * 3), number);
                number++;
            }
        }

        await coordinator.AddAndIndexLibraryFolderAsync(paths, days).ConfigureAwait(true);
        for (var pass = 0; pass < 8 && await coordinator.RunBackgroundJobsAsync(paths, 500).ConfigureAwait(true) > 0; pass++)
        {
        }

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await ExecuteAsync(viewModel, viewModel.RefreshCommand).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        var scroller = window.LibraryScrollViewer;
        var panel = window.PhotoRowsPanel!;
        Console.WriteLine($"Smooth scroll capture: {viewModel.PhotoTimelineTotalCount} items, {viewModel.PhotoGridRows.Count} rows of {viewModel.PhotoGridRowHeight:0} px.");

        void SaveAs(string name)
        {
            window.YearScrubber.FlushThumbMove();
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"smooth-scroll-{name}.png"));
            Console.WriteLine($"Design capture saved: smooth-scroll-{name}.png  offset {scroller.VerticalOffset:0.0}, sticky {Sticky()}");
        }

        string Sticky() => window.StickyDayHeader.Visibility == Visibility.Visible
            ? $"'{(window.StickyDayHeader.DataContext as PhotoGridDateRow)?.Label}' push {window.StickyDayHeaderOffset.Y:0}"
            : "hidden";

        async Task SettleAsync()
        {
            await Task.Delay(500).ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }

        double GridTop() => panel.GridTopInScroller ?? 0;

        // 1. Stopped in the middle of a row (40 % into the 6th row of tiles of the biggest day).
        var geometry = panel.Geometry;
        var tileRows = Enumerable.Range(0, geometry.RowCount).Where(row => !geometry.IsHeader(row)).ToList();
        var middleRow = tileRows[Math.Min(tileRows.Count - 1, 14)];
        scroller.JumpTo(GridTop() + geometry.TopOf(middleRow) + (geometry.HeightOf(middleRow) * 0.4));
        await SettleAsync().ConfigureAwait(true);
        SaveAs("mid-row");

        // 2. The sticky header in the middle of a long day; 3. the next day's header pushing it.
        var headers = Enumerable.Range(0, geometry.RowCount).Where(geometry.IsHeader).ToList();
        var longDay = headers.Zip(headers.Skip(1)).OrderByDescending(pair => geometry.TopOf(pair.Second) - geometry.TopOf(pair.First)).First();
        var dayMiddle = (geometry.TopOf(longDay.First) + geometry.TopOf(longDay.Second)) / 2;
        scroller.JumpTo(GridTop() + dayMiddle);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("sticky-mid-day");
        scroller.JumpTo(GridTop() + geometry.TopOf(longDay.Second) - 20);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("sticky-push");

        // 3b. Near the top of the library with the scrubber awake: the month bubble keeps below the sticky header's band
        // (it never covers the day's count).
        scroller.JumpTo(GridTop() + geometry.TopOf(1) + 30);
        await SettleAsync().ConfigureAwait(true);
        window.YearScrubber.SetHovered(true);
        await SettleAsync().ConfigureAwait(true);
        SaveAs("sticky-bubble");
        window.YearScrubber.SetHovered(false);

        // 4. A wheel notch, five times slower, sampled evenly; and a GIF of three notches.
        SmoothScrollViewer.TimeScale = 0.2;
        try
        {
            scroller.JumpTo(GridTop() + geometry.TopOf(tileRows[4]) + 10);
            await SettleAsync().ConfigureAwait(true);
            var frames = new List<string>();
            scroller.ScrollByWheel(-SmoothScrollViewer.NotchDelta);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var frame = 0; frame < 6; frame++)
            {
                // 6 frames over the first 200 ms of the glide (1 000 ms at a fifth of the speed).
                var wait = (frame * 200) - clock.Elapsed.TotalMilliseconds;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(20, wait))).ConfigureAwait(true);
                SaveAs($"wheel-{frame + 1}");
            }

            await Task.Delay(1200).ConfigureAwait(true);
            var gifFrames = Path.Combine(workRoot, "gif-frames");
            Directory.CreateDirectory(gifFrames);
            scroller.ScrollByWheel(-SmoothScrollViewer.NotchDelta);
            clock.Restart();
            var notches = 1;
            for (var frame = 0; frame < 36; frame++)
            {
                if (frame is 8 or 12 && notches < 3)
                {
                    scroller.ScrollByWheel(-SmoothScrollViewer.NotchDelta);
                    notches++;
                }

                var file = Path.Combine(gifFrames, $"frame-{frame:000}.png");
                SaveLiveWindow(window, new Rect(270, 90, 1100, 620), 0.5, file);
                frames.Add(file);
                var wait = ((frame + 1) * 80) - clock.Elapsed.TotalMilliseconds;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(10, wait))).ConfigureAwait(true);
            }

            using var gif = new MagickImageCollection();
            foreach (var file in frames)
            {
                var image = new MagickImage(file) { AnimationDelay = 4 };
                gif.Add(image);
            }

            gif.Optimize();
            gif.Write(Path.Combine(outputDirectory, "smooth-scroll-wheel.gif"));
            Console.WriteLine("Design capture saved: smooth-scroll-wheel.gif (3 notches at a fifth of the speed)");
        }
        finally
        {
            SmoothScrollViewer.TimeScale = 1;
        }

        // 5. A scrubber drag that stops inside a row (the grid follows to the pixel).
        var scrubber = window.YearScrubber;
        scrubber.DragTo(PearlYearScrubber.TrackInset + ((scrubber.ActualHeight - (2 * PearlYearScrubber.TrackInset)) * 0.537));
        await SettleAsync().ConfigureAwait(true);
        geometry = panel.Geometry;
        var top = scroller.VerticalOffset - GridTop();
        var row = geometry.RowAt(top);
        Console.WriteLine($"Scrubber drag: {top - geometry.TopOf(row):0.0} px into row {row} (row height {geometry.HeightOf(row):0}).");
        SaveAs("scrubber-drag");
        scrubber.EndDrag();
    }
}
