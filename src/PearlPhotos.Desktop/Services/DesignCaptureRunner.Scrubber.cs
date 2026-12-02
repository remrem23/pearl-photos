using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// The year scrubber (scrubber-*), on the capture's own temporary library only: a library folder of synthetic photos
    /// (the samples without their EXIF, with file dates spread over 2009–2026), then a library of one year. Frames: at
    /// rest, the pointer at the edge, dragging (the bubble with the month), the fade in and out, many years, one year,
    /// and close-ups at 100 % and 150 %.
    /// </summary>
    private static async Task CaptureScrubberAsync(MainWindow window, LibraryShellViewModel viewModel, DesktopLibraryCoordinator coordinator, string libraryPath, string outputDirectory)
    {
        if (DesignCaptureLibrary.TryGetWorkRoot(libraryPath) is not { } workRoot)
        {
            Console.WriteLine($"Scrubber capture skipped: not a capture library ({libraryPath}).");
            return;
        }

        var scrubber = window.YearScrubber;
        var root = Path.Combine(workRoot, "Synthetic scrubber");
        var paths = LibraryPaths.FromRoot(libraryPath);
        var samples = (await new PearlPhotos.Storage.AssetRepository(paths).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == MediaType.Photo && !asset.IsDeleted)
            .Select(asset => AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset) ?? "")
            .Where(File.Exists)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // These frames render the window as it is on screen: a scrolled, virtualized grid has no rows when it is laid
        // out again away from the screen (as Save does).
        void SaveAs(string name)
        {
            scrubber.FlushThumbMove();
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"scrubber-{name}.png"));
            Console.WriteLine($"Design capture saved: scrubber-{name}.png");
        }

        void SaveCloseUps(string name)
        {
            scrubber.FlushThumbMove();
            foreach (var scale in new[] { 1.0, 1.5 })
            {
                var file = $"scrubber-{name}-closeup-{scale * 100:0}.png";
                SaveLiveWindow(window, ScrubberRegion(), scale, Path.Combine(outputDirectory, file));
                Console.WriteLine($"Design capture saved: {file}");
            }
        }

        Rect ScrubberRegion()
        {
            var root = (FrameworkElement)window.Content;
            var bounds = scrubber.TransformToAncestor(root).TransformBounds(new Rect(scrubber.RenderSize));
            var top = Math.Clamp(bounds.Top + scrubber.ThumbCenter - 230, bounds.Top - 8, Math.Max(bounds.Top - 8, bounds.Bottom - 452));
            return new Rect(bounds.Right - 330, top, 340, 460);
        }

        // Photos over many years: more in recent years, a gap, two old ones.
        var years = new (int Year, int Count)[]
        {
            (2026, 40), (2025, 70), (2024, 60), (2023, 45), (2022, 35), (2021, 30), (2020, 20), (2019, 25), (2018, 18),
            (2017, 15), (2016, 12), (2015, 10), (2013, 8), (2011, 6), (2009, 4)
        };
        var number = 0;
        foreach (var (year, count) in years)
        {
            for (var index = 0; index < count; index++)
            {
                var month = 12 - (index * 12 / count);
                var date = new DateTime(year, month, 1 + (index % 27), 10 + (index % 8), index % 60, 0, DateTimeKind.Local);
                MakePhoto(samples[number % samples.Count], Path.Combine(root, "Years", $"{year}", $"PHOTO_{year}_{index:000}.jpg"), date, number++);
            }
        }

        await coordinator.AddAndIndexLibraryFolderAsync(paths, Path.Combine(root, "Years")).ConfigureAwait(true);
        for (var pass = 0; pass < 8 && await coordinator.RunBackgroundJobsAsync(paths, 500).ConfigureAwait(true) > 0; pass++)
        {
        }

        PearlYearScrubber.MotionAllowed = () => false;
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await ExecuteAsync(viewModel, viewModel.RefreshCommand).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        Console.WriteLine($"Scrubber capture: {viewModel.PhotoTimelineTotalCount} items, years {string.Join(" ", viewModel.PhotoYearTimeline.Years)}.");

        // Part way down, at rest (the quiet capsule only).
        await JumpAsync(0.38).ConfigureAwait(true);
        await Task.Delay(PearlYearScrubber.RestDelay + TimeSpan.FromMilliseconds(400)).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("rest");
        SaveCloseUps("rest");

        // The pointer at the edge: the accent capsule, the years, the month.
        scrubber.SetHovered(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("hover");
        SaveCloseUps("hover");

        // Dragging: the bubble grows a little and follows the capsule; the grid follows.
        scrubber.DragTo(PearlYearScrubber.TrackInset + ((scrubber.ActualHeight - (2 * PearlYearScrubber.TrackInset)) * 0.72));
        await Task.Delay(1500).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("drag");
        SaveCloseUps("drag");
        scrubber.EndDrag();
        scrubber.SetHovered(false);

        // The fade: back to rest, then woken by a scroll; frames at set times after the wake (fade in 160 ms), and after
        // the 1.5 s rest delay (fade out 320 ms).
        await Task.Delay(PearlYearScrubber.RestDelay + TimeSpan.FromMilliseconds(400)).ConfigureAwait(true);
        PearlYearScrubber.MotionAllowed = () => true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        scrubber.ShowPosition(viewModel.CatalogPageOffset + 1, byUser: true);
        var rest = PearlYearScrubber.RestDelay.TotalMilliseconds;
        foreach (var (name, at) in new[] { ("fade-in-1", 0d), ("fade-in-2", 60d), ("fade-in-3", 110d), ("fade-in-4", 240d), ("fade-out-1", rest + 40), ("fade-out-2", rest + 120), ("fade-out-3", rest + 200), ("fade-out-4", rest + 380) })
        {
            // Always yield a little: the animation clock advances only while the dispatcher runs.
            var wait = Math.Max(20d, at - clock.Elapsed.TotalMilliseconds);
            await Task.Delay(TimeSpan.FromMilliseconds(wait)).ConfigureAwait(true);

            SaveCloseUpFrame(name);
            Console.WriteLine($"  {name} at {clock.Elapsed.TotalMilliseconds:0} ms");
        }

        PearlYearScrubber.MotionAllowed = () => false;

        // Near the end: the oldest years.
        await JumpAsync(0.97).ConfigureAwait(true);
        scrubber.SetHovered(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("many-years-end");
        scrubber.SetHovered(false);

        // A library of one year: no year labels, the capsule and the month.
        var oneYear = Path.Combine(root, "One year");
        for (var index = 0; index < 150; index++)
        {
            var date = new DateTime(2024, 12 - (index * 12 / 150), 1 + (index % 27), 9 + (index % 9), index % 60, 0, DateTimeKind.Local);
            MakePhoto(samples[index % samples.Count], Path.Combine(oneYear, $"IMG_{index:0000}.jpg"), date, index);
        }

        var oneYearLibrary = Path.Combine(root, "OneYearLibrary");
        await viewModel.OpenLibraryAsync(oneYearLibrary).ConfigureAwait(true);
        var oneYearPaths = LibraryPaths.FromRoot(oneYearLibrary);
        await coordinator.AddAndIndexLibraryFolderAsync(oneYearPaths, oneYear).ConfigureAwait(true);
        for (var pass = 0; pass < 8 && await coordinator.RunBackgroundJobsAsync(oneYearPaths, 500).ConfigureAwait(true) > 0; pass++)
        {
        }

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await ExecuteAsync(viewModel, viewModel.RefreshCommand).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        await JumpAsync(0.5).ConfigureAwait(true);
        scrubber.SetHovered(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveAs("one-year");
        SaveCloseUps("one-year");
        scrubber.SetHovered(false);

        async Task JumpAsync(double ratio)
        {
            window.PerformanceJumpToIndex((long)Math.Round(ratio * Math.Max(0, viewModel.PhotoTimelineTotalCount - 1)));
            await Task.Delay(400).ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }

        void SaveCloseUpFrame(string name)
        {
            scrubber.FlushThumbMove();
            var file = $"scrubber-{name}.png";
            SaveLiveWindow(window, ScrubberRegion(), 1.0, Path.Combine(outputDirectory, file));
            Console.WriteLine($"Design capture saved: {file}");
        }
    }

    /// <summary>
    /// The window's content as it is on screen now (no new layout), all of it on the design canvas or a region of it,
    /// rendered at <paramref name="scale"/> (1.5 = a 150 % display).
    /// </summary>
    /// <summary>
    /// The window as it is now (or a region of it). <paramref name="popup"/>: an open popup's content (a context menu), drawn
    /// over the window at <paramref name="popupAt"/> (window coordinates), as on screen.
    /// </summary>
    private static void SaveLiveWindow(Window window, Rect? region, double scale, string path, FrameworkElement? popup = null, Point popupAt = default)
    {
        if (window.Content is not FrameworkElement root)
        {
            return;
        }

        root.UpdateLayout();
        var width = (int)Math.Ceiling(root.ActualWidth * scale);
        var height = (int)Math.Ceiling(root.ActualHeight * scale);
        var content = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        content.Render(root);
        if (region is { } crop)
        {
            var x = (int)Math.Max(0, crop.X * scale);
            var y = (int)Math.Max(0, crop.Y * scale);
            var cropped = new CroppedBitmap(content, new Int32Rect(x, y, (int)Math.Min(crop.Width * scale, width - x), (int)Math.Min(crop.Height * scale, height - y)));
            var framed = new DrawingVisual();
            using (var context = framed.RenderOpen())
            {
                var size = new Rect(0, 0, cropped.PixelWidth, cropped.PixelHeight);
                context.DrawRectangle(window.Background, null, size);
                context.DrawImage(cropped, size);
            }

            var bitmap = new RenderTargetBitmap(cropped.PixelWidth, cropped.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(framed);
            WritePng(bitmap, path);
            return;
        }

        var canvas = new DrawingVisual();
        using (var context = canvas.RenderOpen())
        {
            context.DrawRectangle(CanvasBrush, null, new Rect(0, 0, CanvasWidth, CanvasHeight));
            var windowRect = new Rect(WindowOffset, WindowOffset, Math.Min(CaptureWidth, root.ActualWidth), Math.Min(CaptureHeight, root.ActualHeight));
            context.PushClip(new RectangleGeometry(windowRect, WindowCornerRadius, WindowCornerRadius));
            context.DrawRectangle(window.Background, null, windowRect);
            context.DrawImage(content, new Rect(WindowOffset, WindowOffset, root.ActualWidth, root.ActualHeight));
            if (popup is { ActualWidth: > 0, ActualHeight: > 0 })
            {
                var menu = new RenderTargetBitmap((int)Math.Ceiling(popup.ActualWidth), (int)Math.Ceiling(popup.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                menu.Render(popup);
                context.DrawImage(menu, new Rect(WindowOffset + popupAt.X, WindowOffset + popupAt.Y, menu.PixelWidth, menu.PixelHeight));
            }

            context.Pop();
        }

        var full = new RenderTargetBitmap((int)CanvasWidth, (int)CanvasHeight, 96, 96, PixelFormats.Pbgra32);
        full.Render(canvas);
        WritePng(full, path);
    }

    /// <summary>A synthetic photo: a sample without its EXIF (so the file date is its date), smaller, slightly tinted.</summary>
    private static void MakePhoto(string sample, string target, DateTime date, int seed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using (var image = new MagickImage(sample))
        {
            image.AutoOrient();
            image.Strip();
            image.Resize(new MagickGeometry(900, 900) { Greater = true });
            image.Modulate(new Percentage(100), new Percentage(100), new Percentage(92 + (seed % 17)));
            image.Quality = 82;
            image.Write(target, MagickFormat.Jpeg);
        }

        File.SetCreationTime(target, date);
        File.SetLastWriteTime(target, date);
    }
}
