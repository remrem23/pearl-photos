using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// The viewer's video player and the details panel (viewer-video-*, panel-*, T54): a video on its first frame with Play
    /// in the middle, playing with its controls, paused, a video Windows can't play (ProRes), a Live Photo; then in the
    /// main window the details of a Live Photo, the list view, and an empty page (the panel folded away). Only the
    /// capture's own library; the video samples come from the capture script.
    /// </summary>
    private static async Task CaptureViewerVideoAndPanelAsync(MainWindow window, LibraryShellViewModel viewModel, string outputDirectory)
    {
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        var items = viewModel.TimelineGroups.SelectMany(group => group.Items).ToList();
        var video = items.FirstOrDefault(item => item.OriginalFilename.Equals("IMG_0274.MOV", StringComparison.OrdinalIgnoreCase))
                    ?? items.FirstOrDefault(item => item.MediaTypeLabel == "Video");
        var unplayable = items.FirstOrDefault(item => item.OriginalFilename.Equals("Studio master.mov", StringComparison.OrdinalIgnoreCase));
        var live = items.FirstOrDefault(item => item.MediaTypeLabel == "LIVE");
        if (video is null)
        {
            Console.WriteLine("Viewer video capture skipped: no video in the capture library.");
            return;
        }

        await viewModel.OpenViewerAsync(video).ConfigureAwait(true);
        await Task.Delay(800).ConfigureAwait(true);
        if (Application.Current.Windows.OfType<ViewerWindow>().FirstOrDefault() is not { DataContext: ViewerViewModel viewer } viewerWindow)
        {
            Console.WriteLine("Viewer video capture skipped: the viewer did not open.");
            return;
        }

        viewerWindow.WindowState = WindowState.Normal;
        (viewerWindow.Left, viewerWindow.Top, viewerWindow.Width, viewerWindow.Height) = (0, 0, CaptureWidth, CaptureHeight);
        viewerWindow.Topmost = true;
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        await Task.Delay(1200).ConfigureAwait(true);

        void SaveViewer(string name)
        {
            ParkPointerOutside(viewerWindow);
            SaveLiveWindow(viewerWindow, null, 1.0, Path.Combine(outputDirectory, $"viewer-{name}.png"));
            Console.WriteLine($"Design capture saved: viewer-{name}.png  video {viewer.IsVideoMode}, playing {viewer.IsPlaying}, controls {viewer.AreVideoControlsVisible}, "
                + $"failed {viewer.IsVideoFailed}, frame {viewer.VideoFrameWidth:0}x{viewer.VideoFrameHeight:0}, time '{viewer.VideoTimeLabel}', live '{viewer.LiveMotionSummary}'");
        }

        SaveViewer("video-poster");
        viewer.TogglePlaybackCommand.Execute(null);
        await Task.Delay(1500).ConfigureAwait(true);
        viewer.WakeVideoControls(DateTime.UtcNow);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveViewer("video-playing");
        await Task.Delay(800).ConfigureAwait(true);
        viewer.TogglePlaybackCommand.Execute(null);
        await Task.Delay(400).ConfigureAwait(true);
        SaveViewer("video-paused");

        // T100: a DVD tape (VOB, MPEG-2 decoded by Pearl) and a WEBM play in Media Foundation's player, same controls; stage C:
        // a disc folder's recording is one movie (its two VOBs played as one).
        foreach (var (name, label) in new[] { ("Tape 1.VOB", "dvd-vob"), ("Clip.webm", "webm"), ("VTS_01_1.VOB", "dvd-movie") })
        {
            if (items.FirstOrDefault(item => item.OriginalFilename.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } other)
            {
                continue;
            }

            viewer.NavigateToAssetCommand.Execute(other.AssetId);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            for (var wait = 0; wait < 50 && viewerWindow.EnginePlayer.NaturalVideoWidth == 0 && !viewer.IsVideoFailed; wait++)
            {
                await Task.Delay(100).ConfigureAwait(true);
            }

            SaveViewer($"{label}-poster");
            Console.WriteLine($"  dvd movie {viewer.IsDvdMovie} ({viewer.EngineDvdMovie?.Parts.Count ?? 0} parts), engine {viewer.UsesEnginePlayer}, size {viewerWindow.EnginePlayer.NaturalVideoWidth}x{viewerWindow.EnginePlayer.NaturalVideoHeight}, length {viewerWindow.EnginePlayer.NaturalDuration}");
            viewer.TogglePlaybackCommand.Execute(null);
            await Task.Delay(1500).ConfigureAwait(true);
            viewer.WakeVideoControls(DateTime.UtcNow);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveViewer($"{label}-playing");
            Console.WriteLine($"  position {viewerWindow.EnginePlayer.Position.TotalSeconds:0.00} s after 1.5 s of playing");
            viewer.TogglePlaybackCommand.Execute(null);
            viewer.VideoPositionSeconds = viewer.VideoDurationSeconds * 0.6;
            await Task.Delay(500).ConfigureAwait(true);
            SaveViewer($"{label}-seeked");
            Console.WriteLine($"  position {viewerWindow.EnginePlayer.Position.TotalSeconds:0.00} s after a seek to 60 %");
        }

        if (unplayable is not null)
        {
            viewer.NavigateToAssetCommand.Execute(unplayable.AssetId);
            for (var wait = 0; wait < 50 && !viewer.IsVideoFailed; wait++)
            {
                await Task.Delay(100).ConfigureAwait(true);
            }

            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            SaveViewer("video-error");
        }

        if (live is not null)
        {
            viewer.NavigateToAssetCommand.Execute(live.AssetId);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(600).ConfigureAwait(true);
            SaveViewer("live-photo");

            // T70: three notches towards the pointer, far past Fit on the way out, and LIVE pressed quickly.
            var towards = new Point(viewerWindow.ImageScrollViewer.ViewportWidth * 0.3, viewerWindow.ImageScrollViewer.ViewportHeight * 0.4);
            for (var notch = 0; notch < 3; notch++)
            {
                viewerWindow.ZoomWheelAt(120, towards);
            }

            await Task.Delay(500).ConfigureAwait(true);
            SaveViewer("zoomed-in");
            for (var notch = 0; notch < 30; notch++)
            {
                viewerWindow.ZoomWheelAt(-120, towards);
            }

            await Task.Delay(500).ConfigureAwait(true);
            SaveViewer("zoomed-out-stops-at-fit");
            for (var press = 0; press < 12; press++)
            {
                viewerWindow.HandleKey(System.Windows.Input.Key.Space, System.Windows.Input.ModifierKeys.None);
            }

            await Task.Delay(500).ConfigureAwait(true);
            SaveViewer("live-after-quick-presses");

            // T131: the card when Windows could not draw a picture (its sentence was English before a tester saw it).
            await viewer.NotifyDecodeFailedAsync("Design capture: a picture Windows could not draw.").ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(300).ConfigureAwait(true);
            SaveViewer("decode-failed");
        }

        viewerWindow.Close();
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);

        void SaveMain(string name)
        {
            ParkPointerOutside(window);
            SaveLiveWindow(window, null, 1.0, Path.Combine(outputDirectory, $"{name}.png"));
            Console.WriteLine($"Design capture saved: {name}.png  panel {viewModel.IsDetailsPanelShown}, live '{viewModel.AssetDetails.LivePhotoSummary}'");
        }

        // The details panel of a Live Photo.
        if (live is not null)
        {
            await viewModel.SelectAssetAsync(live).ConfigureAwait(true);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            await Task.Delay(500).ConfigureAwait(true);
            SaveMain("panel-live-photo");
        }

        // The list view: the same badge as the tiles, nothing on a plain photo.
        await ExecuteAsync(viewModel, viewModel.SetLibraryDisplayModeCommand, LibraryDisplayModes.List).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        await Task.Delay(500).ConfigureAwait(true);
        SaveMain("panel-list-view");
        await ExecuteAsync(viewModel, viewModel.SetLibraryDisplayModeCommand, LibraryDisplayModes.LargeGrid).ConfigureAwait(true);
        viewModel.ClearAssetSelectionCommand.Execute(null);

        // An empty page: a search with no results; the details panel folds away.
        viewModel.SearchText = "no such photo anywhere";
        await ExecuteAsync(viewModel, viewModel.ApplyFiltersCommand).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        await Task.Delay(500).ConfigureAwait(true);
        SaveMain("panel-empty-page");
        viewModel.SearchText = "";
        await ExecuteAsync(viewModel, viewModel.ApplyFiltersCommand).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
    }
}
