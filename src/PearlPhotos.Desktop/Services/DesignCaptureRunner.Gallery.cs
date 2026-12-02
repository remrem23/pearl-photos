using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// Synthetic days of photos and copies of the sample video in the capture's own temporary library, some favorites, the
    /// grid on All Photos (false: not a capture library, nothing done).
    /// </summary>
    private static async Task<bool> PrepareGalleryLibraryAsync(LibraryShellViewModel viewModel, DesktopLibraryCoordinator coordinator, string libraryPath)
    {
        if (DesignCaptureLibrary.TryGetWorkRoot(libraryPath) is not { } workRoot)
        {
            return false;
        }

        var paths = LibraryPaths.FromRoot(libraryPath);
        var assets = await new PearlPhotos.Storage.AssetRepository(paths).ListAsync().ConfigureAwait(true);
        var samples = assets
            .Where(asset => asset.MediaType == MediaType.Photo && !asset.IsDeleted)
            .Select(asset => AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset) ?? "")
            .Where(File.Exists)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var video = assets
            .Where(asset => asset.MediaType == MediaType.Video && !asset.IsDeleted)
            .Select(asset => AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset) ?? "")
            .FirstOrDefault(File.Exists);
        var days = Path.Combine(workRoot, "Synthetic gallery");
        var number = 0;
        for (var day = 0; day < 24; day++)
        {
            var count = 6 + ((day * 13) % 31);
            var date = new DateTime(2024, 9, 30, 18, 0, 0, DateTimeKind.Local).AddDays(-day * 3);
            for (var index = 0; index < count; index++)
            {
                MakePhoto(samples[number % samples.Count], Path.Combine(days, $"{date:yyyy-MM-dd}", $"IMG_{number:0000}.jpg"), date.AddMinutes(-index * 3), number);
                number++;
            }

            if (video is not null && day % 4 == 1)
            {
                var copy = Path.Combine(days, $"{date:yyyy-MM-dd}", $"MOV_{day:000}.MOV");
                File.Copy(video, copy, overwrite: true);
                File.SetLastWriteTime(copy, date.AddMinutes(5));
            }
        }

        await coordinator.AddAndIndexLibraryFolderAsync(paths, days).ConfigureAwait(true);
        for (var pass = 0; pass < 8 && await coordinator.RunBackgroundJobsAsync(paths, 500).ConfigureAwait(true) > 0; pass++)
        {
        }

        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await ExecuteAsync(viewModel, viewModel.RefreshCommand).ConfigureAwait(true);
        var loaded = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
        foreach (var asset in loaded.Where((_, index) => index % 7 == 2).Take(14))
        {
            await coordinator.SetFavoriteAsync(paths, asset.AssetId, isFavorite: true).ConfigureAwait(true);
        }

        await ExecuteAsync(viewModel, viewModel.RefreshCommand).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// The library page's gallery (gallery-*, T41), on the capture's own temporary library only (synthetic days of photos and
    /// copies of the sample video): Home at the top, Home scrolled to All Photos (the toolbar stuck), the middle of the grid
    /// (the day header under the toolbar), All Photos with the Filters row open and Videos chosen, and Favorites. With
    /// PEARL_PHOTOS_DESIGN_CAPTURE_VIDEO set to ffmpeg, also a real-speed recording of the window (gallery-demo.mp4).
    /// </summary>
    private static async Task CaptureGalleryAsync(MainWindow window, LibraryShellViewModel viewModel, DesktopLibraryCoordinator coordinator, string libraryPath, string outputDirectory)
    {
        if (!await PrepareGalleryLibraryAsync(viewModel, coordinator, libraryPath).ConfigureAwait(true))
        {
            Console.WriteLine($"Gallery capture skipped: not a capture library ({libraryPath}).");
            return;
        }

        var scroller = window.LibraryScrollViewer;
        // On top (not activated), so it renders every frame while it glides (a covered window gets few frames).
        window.Topmost = true;

        void SaveAs(string name)
        {
            ParkPointerOutside(window);
            window.YearScrubber.FlushThumbMove();
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"gallery-{name}.png"));
            Console.WriteLine(
                $"Design capture saved: gallery-{name}.png  page {viewModel.ActiveNavigation}, offset {scroller.VerticalOffset:0.0}, toolbar y {window.GalleryToolbarOffset.Y:0.0}, " +
                $"stuck {window.IsGalleryToolbarStuck}, inset {window.GalleryTopInset:0.0}, sticky {(window.StickyDayHeader.Visibility == Visibility.Visible ? $"{window.StickyDayHeaderOffset.Y:0.0}" : "hidden")}, " +
                $"count '{viewModel.GalleryCountText}', filters {viewModel.ActiveFilterCount}, title '{window.Title}'");
        }

        async Task GlideDoneAsync()
        {
            await Task.Delay(150).ConfigureAwait(true);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (scroller.IsAnimating && DateTime.UtcNow < deadline)
            {
                await Task.Delay(30).ConfigureAwait(true);
            }

            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }

        // 1. Home at the top: the hero, the toolbar under it, the grid of the whole library.
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await GlideDoneAsync().ConfigureAwait(true);
        SaveAs("home");

        // 2. All Photos from Home: a glide to the start of the grid, the toolbar stuck at the top.
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await GlideDoneAsync().ConfigureAwait(true);
        SaveAs("home-to-all");

        // 2b. A tile's context menu (the shared menu style, T17; Move to Trash in red), open over the grid.
        if (FindAll<Button>(scroller).FirstOrDefault(button => button.DataContext is LibraryAssetTileViewModel && button.IsVisible && button.ContextMenu is not null) is { } tile)
        {
            var menu = tile.ContextMenu!;
            menu.PlacementTarget = tile;
            menu.Placement = PlacementMode.Relative;
            menu.HorizontalOffset = tile.ActualWidth * 0.55;
            menu.VerticalOffset = tile.ActualHeight * 0.35;
            menu.IsOpen = true;
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(300).ConfigureAwait(true);
            ParkPointerOutside(window);
            var at = tile.TranslatePoint(new Point(menu.HorizontalOffset, menu.VerticalOffset), (UIElement)window.Content);
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, "gallery-tile-menu.png"), menu, at);
            Console.WriteLine("Design capture saved: gallery-tile-menu.png");
            menu.IsOpen = false;
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }

        // 3. The middle of the library (the scrubber's jump): the toolbar stays, the day header sticks under it.
        window.PerformanceJumpToIndex(viewModel.PhotoTimelineTotalCount / 2);
        await GlideDoneAsync().ConfigureAwait(true);
        scroller.JumpTo(scroller.VerticalOffset + 160);
        await GlideDoneAsync().ConfigureAwait(true);
        SaveAs("middle");

        // 4. The Filters row open, Videos chosen (applied at once): the start of the filtered grid under the toolbar.
        viewModel.IsFilterRowOpen = true;
        await GlideDoneAsync().ConfigureAwait(true);
        SaveAs("filters-open");
        var videos = viewModel.MediaFilterChips.First(chip => chip.Option.MediaType == MediaType.Video);
        viewModel.SelectMediaFilterCommand.Execute(videos);
        await GlideDoneAsync().ConfigureAwait(true);
        SaveAs("filters-videos");

        // 5. A filter that leaves nothing: the empty state with Clear filters.
        viewModel.CameraFilterText = "Hasselblad";
        await Task.Delay(500).ConfigureAwait(true);
        await GlideDoneAsync().ConfigureAwait(true);
        SaveAs("filters-empty");
        viewModel.ClearFilterChoicesCommand.Execute(null);
        await GlideDoneAsync().ConfigureAwait(true);

        // 6. Favorites: the same toolbar without the hero, at the top and scrolled.
        viewModel.IsFilterRowOpen = false;
        viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
        await GlideDoneAsync().ConfigureAwait(true);
        SaveAs("favorites");
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await GlideDoneAsync().ConfigureAwait(true);

        // The viewer (T44): a Live Photo at rest and playing, a photo, a video, the details panel hidden.
        var recorder = Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_VIDEO") is { Length: > 0 } path ? path : null;
        await CaptureViewerStatesAsync(viewModel, outputDirectory, recorder).ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await GlideDoneAsync().ConfigureAwait(true);

        if (recorder is { } ffmpeg)
        {
            await RecordGalleryDemoAsync(window, viewModel, ffmpeg, Path.Combine(outputDirectory, "gallery-demo.mp4")).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// The window at real speed (ffmpeg, its area on screen; kept on top, not activated): the wheel from Home down past the
    /// hero (the highlight goes to All Photos) and back up (Home), Home and All Photos chosen in the sidebar, then Filters
    /// opened and Videos chosen.
    /// </summary>
    private static async Task RecordGalleryDemoAsync(MainWindow window, LibraryShellViewModel viewModel, string ffmpeg, string output)
    {
        var scroller = window.LibraryScrollViewer;
        window.Topmost = true;
        await Task.Delay(500).ConfigureAwait(true);
        var dpi = VisualTreeHelper.GetDpi(window);
        var origin = window.PointToScreen(new Point(0, 0));
        var w = (int)(window.ActualWidth * dpi.DpiScaleX) / 2 * 2;
        var h = (int)(window.ActualHeight * dpi.DpiScaleY) / 2 * 2;
        var info = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in new[]
                 {
                     "-y", "-hide_banner", "-loglevel", "error", "-f", "gdigrab", "-framerate", "60", "-draw_mouse", "0",
                     "-offset_x", $"{(int)origin.X}", "-offset_y", $"{(int)origin.Y}", "-video_size", $"{w}x{h}", "-i", "desktop",
                     "-vf", "scale=iw*2/3:-2", "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p", output
                 })
        {
            info.ArgumentList.Add(argument);
        }

        using var recorder = Process.Start(info)!;
        var errors = recorder.StandardError.ReadToEndAsync();
        await Task.Delay(1200).ConfigureAwait(true);

        async Task WheelAsync(int notches, int intervalMs, int direction)
        {
            for (var notch = 0; notch < notches; notch++)
            {
                scroller.ScrollByWheel(-direction * SmoothScrollViewer.NotchDelta);
                await Task.Delay(intervalMs).ConfigureAwait(true);
            }

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (scroller.IsAnimating && DateTime.UtcNow < deadline)
            {
                await Task.Delay(30).ConfigureAwait(true);
            }

            await Task.Delay(900).ConfigureAwait(true);
        }

        async Task ChooseAsync(string page)
        {
            viewModel.NavigateCommand.Execute(page);
            await Task.Delay(1500).ConfigureAwait(true);
        }

        // The toolbar as the screen shows it (full size, no compression): stuck (drawn from its bitmap cache) and in the page.
        async Task ScreenToolbarAsync(string name)
        {
            var toolbar = window.GalleryToolbar;
            var topLeft = toolbar.PointToScreen(new Point(0, Math.Max(0, -window.GalleryToolbarOffset.Y)));
            var width = (int)(toolbar.ActualWidth * dpi.DpiScaleX) / 2 * 2;
            var height = (int)(Math.Min(toolbar.ActualHeight, 90) * dpi.DpiScaleY) / 2 * 2;
            var grab = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var argument in new[]
                     {
                         "-y", "-hide_banner", "-loglevel", "error", "-f", "gdigrab", "-draw_mouse", "0", "-offset_x", $"{(int)topLeft.X}",
                         "-offset_y", $"{(int)topLeft.Y}", "-video_size", $"{width}x{height}", "-i", "desktop", "-frames:v", "1",
                         Path.Combine(Path.GetDirectoryName(output)!, name)
                     })
            {
                grab.ArgumentList.Add(argument);
            }

            using var process = Process.Start(grab)!;
            await process.WaitForExitAsync().ConfigureAwait(true);
            Console.WriteLine($"Design capture saved: {name}");
        }

        // Down from Home, notch by notch, past the hero (All Photos lights up), a little further, then back up to Home.
        await WheelAsync(7, 260, 1).ConfigureAwait(true);
        await WheelAsync(3, 260, 1).ConfigureAwait(true);
        await WheelAsync(11, 260, -1).ConfigureAwait(true);
        await ChooseAsync(LibraryShellViewModel.AllPhotosNavigation).ConfigureAwait(true);
        await ScreenToolbarAsync("gallery-toolbar-stuck-screen.png").ConfigureAwait(true);
        await ChooseAsync(LibraryShellViewModel.HomeNavigation).ConfigureAwait(true);
        await ScreenToolbarAsync("gallery-toolbar-home-screen.png").ConfigureAwait(true);
        await ChooseAsync(LibraryShellViewModel.AllPhotosNavigation).ConfigureAwait(true);
        viewModel.IsFilterRowOpen = true;
        await Task.Delay(1200).ConfigureAwait(true);
        viewModel.SelectMediaFilterCommand.Execute(viewModel.MediaFilterChips.First(chip => chip.Option.MediaType == MediaType.Video));
        await Task.Delay(2000).ConfigureAwait(true);
        viewModel.SelectMediaFilterCommand.Execute(viewModel.MediaFilterChips[0]);
        await Task.Delay(1500).ConfigureAwait(true);
        window.Topmost = false;
        try
        {
            recorder.StandardInput.Write('q');
            recorder.StandardInput.Flush();
            await recorder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            Console.WriteLine($"Design capture saved: {Path.GetFileName(output)}");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            Console.WriteLine($"Gallery video FAILED ({ex.Message}): {(errors.IsCompleted ? errors.Result.Trim() : "ffmpeg still running")}");
        }
    }

    /// <summary>
    /// The real pointer moved off the window: a still shows no hover state (a tile's select circle, a tooltip) of whatever
    /// the pointer happened to rest over (T44).
    /// </summary>
    internal static void ParkPointerOutside(Window window)
    {
        if (PresentationSource.FromVisual(window) is null)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(window);
        var origin = window.PointToScreen(new Point(0, 0));
        var right = (int)(origin.X + window.ActualWidth * dpi.DpiScaleX) + 24;
        var bottom = (int)(origin.Y + window.ActualHeight * dpi.DpiScaleY) + 24;
        var screenRight = (int)((SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth) * dpi.DpiScaleX);
        var screenBottom = (int)((SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight) * dpi.DpiScaleY);
        if (right < screenRight)
        {
            SetCursorPos(right, (int)origin.Y + 24);
        }
        else if (bottom < screenBottom)
        {
            SetCursorPos((int)origin.X + 24, bottom);
        }
        else
        {
            return;
        }

        Mouse.Synchronize();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
}
