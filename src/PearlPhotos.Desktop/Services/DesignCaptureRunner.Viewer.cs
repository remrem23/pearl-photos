using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// The viewer (viewer-*, T44): a Live Photo at rest and playing (its LIVE badge clicked), a plain photo, a video, and the
    /// details panel hidden. With ffmpeg, also a real-speed recording: the LIVE badge clicked, then Space (viewer-live.mp4).
    /// </summary>
    private static async Task CaptureViewerStatesAsync(LibraryShellViewModel viewModel, string outputDirectory, string? ffmpeg)
    {
        var items = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
        var live = items.FirstOrDefault(item => item.MediaTypeLabel == "LIVE");
        if (live is null)
        {
            viewModel.SelectMediaFilterCommand.Execute(viewModel.MediaFilterChips.First(chip => chip.Option.IsLivePhotoFilter));
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            live = viewModel.TimelineGroups.SelectMany(group => group.Items).FirstOrDefault(item => item.MediaTypeLabel == "LIVE");
            viewModel.SelectMediaFilterCommand.Execute(viewModel.MediaFilterChips[0]);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        }

        if (live is null)
        {
            Console.WriteLine("Viewer capture skipped: no Live Photo in the capture library.");
            return;
        }

        await viewModel.OpenViewerAsync(live).ConfigureAwait(true);
        await Task.Delay(800).ConfigureAwait(true);
        if (Application.Current.Windows.OfType<ViewerWindow>().FirstOrDefault() is not { DataContext: ViewerViewModel viewer } window)
        {
            Console.WriteLine("Viewer capture skipped: the viewer did not open.");
            return;
        }

        window.WindowState = WindowState.Normal;
        window.Left = 0;
        window.Top = 0;
        window.Width = CaptureWidth;
        window.Height = CaptureHeight;
        window.Topmost = true;
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);

        void SaveAs(string name)
        {
            ParkPointerOutside(window);
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"viewer-{name}.png"));
            Console.WriteLine($"Design capture saved: viewer-{name}.png  live {viewer.IsLivePhotoMode}, playing {viewer.IsPlaying}, badge {window.LiveBadge.IsVisible}, panel {viewer.IsInfoPanelVisible}, zoom '{viewer.ZoomLabel}', live line '{viewer.LiveMotionSummary}'");
        }

        SaveAs("live");
        window.LiveBadge.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(700).ConfigureAwait(true);
        SaveAs("live-playing");
        window.LiveBadge.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(300).ConfigureAwait(true);

        if (items.FirstOrDefault(item => item.MediaTypeLabel == "Photo") is { } photo)
        {
            viewer.NavigateToAssetCommand.Execute(photo.AssetId);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveAs("photo");
            viewer.ToggleInfoPanelCommand.Execute(null);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveAs("panel-hidden");
            viewer.ToggleInfoPanelCommand.Execute(null);
        }

        viewModel.SelectMediaFilterCommand.Execute(viewModel.MediaFilterChips.First(chip => chip.Option.MediaType == PearlPhotos.Core.MediaType.Video));
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        if (viewModel.TimelineGroups.SelectMany(group => group.Items).FirstOrDefault() is { } video)
        {
            viewer.NavigateToAssetCommand.Execute(video.AssetId);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveAs("video");
        }

        viewModel.SelectMediaFilterCommand.Execute(viewModel.MediaFilterChips[0]);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);

        if (ffmpeg is not null)
        {
            viewer.NavigateToAssetCommand.Execute(live.AssetId);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await RecordViewerLiveAsync(window, viewer, ffmpeg, Path.Combine(outputDirectory, "viewer-live.mp4")).ConfigureAwait(true);
        }

        window.Close();
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }

    /// <summary>The viewer at real speed: the pointer's place over LIVE (the hint), a click on it, then Space twice.</summary>
    private static async Task RecordViewerLiveAsync(ViewerWindow window, ViewerViewModel viewer, string ffmpeg, string output)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var origin = window.PointToScreen(new Point(0, 0));
        var w = (int)(window.ActualWidth * dpi.DpiScaleX) / 2 * 2;
        var h = (int)(window.ActualHeight * dpi.DpiScaleY) / 2 * 2;
        var info = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in new[]
                 {
                     "-y", "-hide_banner", "-loglevel", "error", "-f", "gdigrab", "-framerate", "30", "-draw_mouse", "0",
                     "-offset_x", $"{(int)origin.X}", "-offset_y", $"{(int)origin.Y}", "-video_size", $"{w}x{h}", "-i", "desktop",
                     "-vf", "scale=iw*2/3:-2", "-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-pix_fmt", "yuv420p", output
                 })
        {
            info.ArgumentList.Add(argument);
        }

        using var recorder = Process.Start(info)!;
        var errors = recorder.StandardError.ReadToEndAsync();
        await Task.Delay(1200).ConfigureAwait(true);

        // A click on LIVE: the motion plays in the photo's frame, the ring turns; the end brings the still back.
        window.LiveBadge.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(3200).ConfigureAwait(true);
        // Space plays it again; Space again stops it.
        PressKey(window, Key.Space);
        await Task.Delay(1200).ConfigureAwait(true);
        PressKey(window, Key.Space);
        await Task.Delay(1500).ConfigureAwait(true);
        try
        {
            recorder.StandardInput.Write('q');
            recorder.StandardInput.Flush();
            await recorder.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            Console.WriteLine($"Design capture saved: {Path.GetFileName(output)}  playing at the end {viewer.IsPlaying}");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            Console.WriteLine($"Viewer video FAILED ({ex.Message}): {(errors.IsCompleted ? errors.Result.Trim() : "ffmpeg still running")}");
        }
    }

    /// <summary>A key pressed in the window, as the keyboard would (its preview handler sees it first).</summary>
    internal static void PressKey(Window window, Key key)
    {
        if (PresentationSource.FromVisual(window) is { } source)
        {
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }
    }
}
