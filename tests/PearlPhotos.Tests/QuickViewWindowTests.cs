using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.QuickView;

namespace PearlPhotos.Tests;

/// <summary>
/// T57b: the quick viewer's window after the owner's mock-up (D21) — the panel and arrows go 2 s after the mouse rests
/// and come back with it, the wheel zooms (never changes the file), ← → walk, a double-click is Fit ↔ 100 %, R and
/// Shift+R turn on screen only, F / F11 / Esc, a video on its first frame with Play, a Live Photo with Space, a file
/// that is not there with ← → still working, the neighbours decoded ahead, and the window's place kept.
/// </summary>
[Collection("WPF design captures")]
[Trait("Category", "Slow")]
public sealed class QuickViewWindowTests
{
    private static string FixturePath(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    // The model (on a UI thread, as in the app) -------------------------------------------------------------------

    [Fact]
    public void The_panel_goes_two_seconds_after_the_mouse_rests_and_comes_back_with_it()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(3);
            try
            {
                var viewModel = await OpenAsync(Path.Combine(folder, "IMG_2.png"));
                var start = DateTime.UtcNow;
                viewModel.WakeChrome(start);
                viewModel.UpdateChromeIdle(start + TimeSpan.FromSeconds(1.9), isPointerOverChrome: false);
                Assert.True(viewModel.IsChromeVisible);
                viewModel.UpdateChromeIdle(start + TimeSpan.FromSeconds(2), isPointerOverChrome: false);
                Assert.False(viewModel.IsChromeVisible);

                // A move brings it back; resting on the panel keeps it however long.
                viewModel.WakeChrome(start + TimeSpan.FromSeconds(3));
                Assert.True(viewModel.IsChromeVisible);
                viewModel.UpdateChromeIdle(start + TimeSpan.FromSeconds(9), isPointerOverChrome: true);
                Assert.True(viewModel.IsChromeVisible);
                viewModel.UpdateChromeIdle(start + TimeSpan.FromSeconds(10.9), isPointerOverChrome: false);
                Assert.True(viewModel.IsChromeVisible);
                viewModel.UpdateChromeIdle(start + TimeSpan.FromSeconds(11), isPointerOverChrome: false);
                Assert.False(viewModel.IsChromeVisible);

                // The info card keeps it too.
                viewModel.WakeChrome(start + TimeSpan.FromSeconds(12));
                viewModel.IsInfoOpen = true;
                viewModel.UpdateChromeIdle(DateTime.UtcNow + TimeSpan.FromMinutes(1), isPointerOverChrome: false);
                Assert.True(viewModel.IsChromeVisible);
            }
            finally
            {
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void The_wheel_zooms_towards_the_pointer_and_never_changes_the_file()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(3, width: 800, height: 600);
            try
            {
                var viewModel = await OpenAsync(Path.Combine(folder, "IMG_2.png"));
                viewModel.SetViewport(400, 300);
                Assert.Equal("Fit", viewModel.ZoomLabel);
                Assert.Equal(0.5, viewModel.ZoomScale, 3);

                var pointer = new Point(100, 80);
                var before = PhotoPointUnder(viewModel, pointer);
                viewModel.ZoomByWheel(120, pointer);
                Assert.Equal("IMG_2.png", viewModel.Title);
                Assert.Equal(0.625, viewModel.ZoomScale, 3);
                Assert.Equal("63%", viewModel.ZoomLabel);
                // The photo point under the pointer stays under it.
                var after = PhotoPointUnder(viewModel, pointer);
                Assert.Equal(before.X, after.X, 3);
                Assert.Equal(before.Y, after.Y, 3);

                viewModel.ZoomByWheel(-120, pointer);
                viewModel.ZoomByWheel(-120, pointer);
                Assert.Equal("Fit", viewModel.ZoomLabel);
                Assert.Equal("IMG_2.png", viewModel.Title);
                Assert.Equal(1, viewModel.CurrentIndex);

                // + − 0 do the same from the keyboard.
                Assert.True(viewModel.HandleKey(Key.OemPlus, ModifierKeys.None));
                Assert.False(viewModel.IsZoomFit);
                Assert.True(viewModel.HandleKey(Key.D0, ModifierKeys.None));
                Assert.True(viewModel.IsZoomFit);
            }
            finally
            {
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void Arrows_walk_the_folder_and_a_double_click_is_fit_and_100_percent()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(3, width: 800, height: 600);
            try
            {
                var viewModel = await OpenAsync(Path.Combine(folder, "IMG_1.png"));
                viewModel.SetViewport(400, 300);
                Assert.True(viewModel.HandleKey(Key.Right, ModifierKeys.None));
                await WaitUntilAsync(() => viewModel.Title == "IMG_2.png" && viewModel.ImageSource is not null);
                Assert.Equal("2 of 3", viewModel.PositionText);
                Assert.True(viewModel.HandleKey(Key.Left, ModifierKeys.None));
                await WaitUntilAsync(() => viewModel.Title == "IMG_1.png");

                viewModel.ToggleFitActual(new Point(200, 150));
                Assert.Equal("100%", viewModel.ZoomLabel);
                Assert.True(viewModel.IsZoomedBeyondFit);
                // Dragged, never past an edge: 800 × 600 at 100 % in 400 × 300 moves at most 200 and 150 each way.
                viewModel.PanBy(1000, -1000);
                Assert.Equal(new Rect(0, -300, 800, 600), viewModel.PhotoBounds);
                viewModel.ToggleFitActual(new Point(200, 150));
                Assert.Equal("Fit", viewModel.ZoomLabel);
            }
            finally
            {
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void Turning_with_R_and_Shift_R_is_on_screen_only()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(2, width: 800, height: 600);
            try
            {
                var path = Path.Combine(folder, "IMG_1.png");
                var before = Fingerprint(path);
                var viewModel = await OpenAsync(path);
                viewModel.SetViewport(400, 400);
                Assert.True(viewModel.HandleKey(Key.R, ModifierKeys.None));
                Assert.Equal(90, viewModel.RotationDegrees);
                // The turned photo fits by its other side: 600 × 800 now, half size in 400 × 400.
                Assert.Equal(new Rect(50, 0, 300, 400), Round(viewModel.PhotoBounds));
                Assert.True(viewModel.HandleKey(Key.R, ModifierKeys.Shift));
                Assert.True(viewModel.HandleKey(Key.R, ModifierKeys.Shift));
                Assert.Equal(270, viewModel.RotationDegrees);
                await Task.Delay(200);
                Assert.Equal(before, Fingerprint(path));
                Assert.Contains("the file isn't changed", ReadWindowXaml(), StringComparison.Ordinal);
            }
            finally
            {
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void A_neighbour_decoded_ahead_is_shown_at_once_without_a_new_decode_and_few_decodes_are_held()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(8);
            try
            {
                var viewModel = await OpenAsync(Path.Combine(folder, "IMG_1.png"));
                for (var step = 0; step < 6; step++)
                {
                    var next = Path.Combine(folder, $"IMG_{viewModel.CurrentIndex + 2}.png");
                    // Decoded ahead, not only started: under a full test run's load a decode takes longer.
                    await WaitUntilAsync(() => viewModel.IsDecodedAhead(next));
                    var decodes = viewModel.DecodeCount;
                    var shown = viewModel.ImageSource;

                    viewModel.NextCommand.Execute(null);

                    // On screen in the same step, with no decode of its own: the only new decode is the photo after it,
                    // started ahead for the next step.
                    Assert.False(viewModel.IsLoading);
                    Assert.NotSame(shown, viewModel.ImageSource);
                    Assert.Equal(Path.GetFileName(next), viewModel.Title);
                    var ahead = viewModel.CurrentIndex + 1 < viewModel.Items.Count ? 1 : 0;
                    Assert.Equal(decodes + ahead, viewModel.DecodeCount);
                    Assert.True(viewModel.HeldDecodes.Count <= QuickViewViewModel.KeptDecodes, $"{viewModel.HeldDecodes.Count} decodes held");
                }
            }
            finally
            {
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void Zooming_past_fit_loads_the_full_photo_in_the_background()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(1, width: 800, height: 600);
            try
            {
                var viewModel = new QuickViewViewModel(_ => { }) { DisplayPixelLimit = 200 };
                viewModel.Open(Path.Combine(folder, "IMG_1.png"));
                await WaitUntilAsync(() => viewModel.ImageSource is not null);
                Assert.Equal(800, viewModel.ImagePixelWidth);
                Assert.Equal(200, ((System.Windows.Media.Imaging.BitmapSource)viewModel.ImageSource!).PixelWidth);
                Assert.False(viewModel.IsFullResolution);

                viewModel.SetViewport(400, 300);
                viewModel.ZoomBy(1.25);
                await WaitUntilAsync(() => viewModel.IsFullResolution);
                Assert.Equal(800, ((System.Windows.Media.Imaging.BitmapSource)viewModel.ImageSource!).PixelWidth);
                Assert.Equal(1, viewModel.DecodeCount);
            }
            finally
            {
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void A_video_opens_on_its_first_frame_with_play_and_a_live_photo_plays_with_space()
    {
        RunOnUi(async () =>
        {
            var folder = CreateTempFolder();
            try
            {
                TestImageFactory.CreateJpeg(Path.Combine(folder, "IMG_1.jpg"), 64, 48);
                File.Copy(FixturePath("Video", "rotated-h264.mov"), Path.Combine(folder, "IMG_2.mov"));
                File.Copy(FixturePath("LivePhoto", "live-still.jpg"), Path.Combine(folder, "IMG_3.jpg"));
                File.Copy(FixturePath("LivePhoto", "live-motion.mov"), Path.Combine(folder, "IMG_3.mov"));
                var viewModel = await OpenAsync(Path.Combine(folder, "IMG_2.mov"));
                await WaitUntilAsync(() => viewModel.VideoUri is not null);
                Assert.True(viewModel.IsVideo);
                Assert.False(viewModel.IsPlaying);
                Assert.True(viewModel.ShowVideoBigPlay);
                Assert.True(viewModel.AreVideoControlsVisible);
                Assert.False(viewModel.ZoomInCommand.CanExecute(null));
                Assert.False(viewModel.RotateRightCommand.CanExecute(null));

                viewModel.SetVideoDuration(TimeSpan.FromSeconds(6));
                Assert.True(viewModel.HandleKey(Key.Right, ModifierKeys.Shift));
                Assert.Equal("0:05 / 0:06", viewModel.VideoTimeLabel);
                Assert.True(viewModel.HandleKey(Key.Space, ModifierKeys.None));
                Assert.True(viewModel.IsPlaying);
                Assert.False(viewModel.ShowVideoBigPlay);
                // While it plays, the controls go with the panel.
                viewModel.UpdateChromeIdle(DateTime.UtcNow + TimeSpan.FromSeconds(3), isPointerOverChrome: false);
                Assert.False(viewModel.AreVideoControlsVisible);
                Assert.True(viewModel.HandleKey(Key.M, ModifierKeys.None));
                Assert.True(viewModel.IsMuted);

                Assert.True(viewModel.HandleKey(Key.Right, ModifierKeys.None));
                await WaitUntilAsync(() => viewModel.Title == "IMG_3.jpg" && viewModel.ImageSource is not null);
                Assert.True(viewModel.IsLivePhoto);
                Assert.False(viewModel.IsPlaying);
                Assert.True(viewModel.HandleKey(Key.Space, ModifierKeys.None));
                Assert.True(viewModel.Motion.IsPlaying);
                viewModel.MotionEnded();
                Assert.False(viewModel.Motion.IsPlaying);
            }
            finally
            {
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void A_file_that_cannot_be_shown_says_so_and_the_arrows_go_on()
    {
        RunOnUi(async () =>
        {
            var folder = CreateTempFolder();
            try
            {
                TestImageFactory.CreateJpeg(Path.Combine(folder, "IMG_1.jpg"), 64, 48);
                File.WriteAllBytes(Path.Combine(folder, "IMG_2.jpg"), [0xFF, 0xD8, 0x00, 0x01, 0x02]);
                TestImageFactory.CreateJpeg(Path.Combine(folder, "IMG_3.jpg"), 40, 30);
                var viewModel = await OpenAsync(Path.Combine(folder, "IMG_1.jpg"));

                Assert.True(viewModel.HandleKey(Key.Right, ModifierKeys.None));
                await WaitUntilAsync(() => viewModel.HasError);
                Assert.Equal("Pearl couldn't show this photo", viewModel.ErrorTitle);
                Assert.Contains("Pearl has not changed it", viewModel.ErrorMessage, StringComparison.Ordinal);
                Assert.Null(viewModel.ImageSource);
                Assert.False(viewModel.OpenInPearlCommand.CanExecute(null));

                Assert.True(viewModel.HandleKey(Key.Right, ModifierKeys.None));
                await WaitUntilAsync(() => viewModel.Title == "IMG_3.jpg" && viewModel.ImageSource is not null);
                Assert.False(viewModel.HasError);
                Assert.True(viewModel.HandleKey(Key.Left, ModifierKeys.None));
                await WaitUntilAsync(() => viewModel.HasError);
                Assert.True(viewModel.HandleKey(Key.Left, ModifierKeys.None));
                await WaitUntilAsync(() => viewModel.Title == "IMG_1.jpg" && viewModel.ImageSource is not null);

                // A video Windows can't play: the codec named, ← → still go.
                viewModel.NotifyVideoFailed();
                Assert.False(viewModel.HasError);
            }
            finally
            {
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void Open_in_Pearl_says_shortly_whether_the_photo_is_in_the_library()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(1);
            try
            {
                foreach (var (state, text) in new[]
                         {
                             (LibraryFileState.InLibrary, "In your library"), (LibraryFileState.NotInLibrary, "Not in your library"),
                             (LibraryFileState.FolderInLibrary, "Not in your library"), (LibraryFileState.Unknown, "")
                         })
                {
                    var viewModel = new QuickViewViewModel(_ => { }, (_, _) => Task.FromResult(new LibraryFileMatch(state)));
                    viewModel.Open(Path.Combine(folder, "IMG_1.png"));
                    await WaitUntilAsync(() => viewModel.ImageSource is not null);
                    await Task.Delay(700);
                    Assert.Equal(text, viewModel.LibraryText);
                    Assert.Equal(text.Length > 0, viewModel.HasLibraryText);
                }
            }
            finally
            {
                DeleteFolder(folder);
            }
        });
    }

    // The window ------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_window_hides_its_panel_and_pointer_wheels_into_zoom_and_goes_full_screen_with_F_F11_and_Esc()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(4, width: 1600, height: 1200);
            QuickViewWindow? window = null;
            try
            {
                var viewModel = new QuickViewViewModel(_ => { });
                window = ShowWindow(viewModel);
                var closed = false;
                window.Closed += (_, _) => closed = true;
                viewModel.Open(Path.Combine(folder, "IMG_2.png"));
                await WaitUntilAsync(() => viewModel.ImageSource is not null && viewModel.IsFolderListed);
                await SettleAsync();

                Assert.Equal("IMG_2.png", window.Title);
                Assert.Equal(Visibility.Visible, window.PreviousButton.Visibility);
                Assert.True(window.TopBar.IsHitTestVisible);
                Assert.Equal(4, window.StripList.Items.Count);
                Assert.True(window.PhotoFrame.Width > 0);

                viewModel.UpdateChromeIdle(DateTime.UtcNow + TimeSpan.FromSeconds(3), isPointerOverChrome: false);
                await SettleAsync();
                Assert.False(window.TopBar.IsHitTestVisible);
                Assert.False(window.Arrows.IsHitTestVisible);
                Assert.False(window.Strip.IsHitTestVisible);
                Assert.Equal(Cursors.None, window.Root.Cursor);
                viewModel.WakeChrome(DateTime.UtcNow);
                await SettleAsync();
                Assert.True(window.TopBar.IsHitTestVisible);

                // The wheel over the photo zooms; the file stays.
                Assert.Null(window.StageCursor);
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120) { RoutedEvent = UIElement.MouseWheelEvent };
                window.Stage.RaiseEvent(wheel);
                Assert.True(wheel.Handled);
                Assert.False(viewModel.IsZoomFit);
                Assert.Equal("IMG_2.png", viewModel.Title);
                // Larger than the window: the open hand (T122), not the four arrows.
                Assert.NotNull(window.StageCursor);
                Assert.NotEqual(Cursors.SizeAll, window.StageCursor);
                viewModel.ZoomFitCommand.Execute(null);
                window.UpdateStageCursor();
                Assert.Null(window.StageCursor);

                Assert.True(window.HandleKey(Key.F, ModifierKeys.None));
                await SettleAsync();
                Assert.Equal(WindowStyle.None, window.WindowStyle);
                Assert.Equal(WindowState.Maximized, window.WindowState);
                Assert.True(window.Placement.IsFullScreen);
                Assert.True(window.HandleKey(Key.F11, ModifierKeys.None));
                await SettleAsync();
                Assert.Equal(WindowStyle.SingleBorderWindow, window.WindowStyle);
                Assert.True(window.HandleKey(Key.F11, ModifierKeys.None));
                Assert.True(window.HandleKey(Key.Escape, ModifierKeys.None));
                await SettleAsync();
                Assert.Equal(WindowStyle.SingleBorderWindow, window.WindowStyle);
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.False(closed);
                Assert.True(window.HandleKey(Key.Escape, ModifierKeys.None));
                await SettleAsync();
                Assert.True(closed);
                window = null;
            }
            finally
            {
                window?.Close();
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void The_window_shows_a_video_paused_with_play_and_a_message_in_the_middle_for_a_missing_file()
    {
        RunOnUi(async () =>
        {
            var folder = CreateTempFolder();
            QuickViewWindow? window = null;
            try
            {
                File.Copy(FixturePath("Video", "rotated-h264.mov"), Path.Combine(folder, "IMG_1.mov"));
                var viewModel = new QuickViewViewModel(_ => { });
                window = ShowWindow(viewModel);
                viewModel.Open(Path.Combine(folder, "IMG_1.mov"));
                await WaitUntilAsync(() => viewModel.VideoUri is not null);
                await SettleAsync();
                Assert.Equal(Visibility.Visible, window.VideoStage.Visibility);
                Assert.Equal(Visibility.Visible, window.VideoBigPlayButton.Visibility);
                Assert.Equal(Visibility.Collapsed, window.PhotoTools.Visibility);
                Assert.NotNull(window.Player.Source);

                viewModel.Open(Path.Combine(folder, "IMG_2 (moved away).jpg"));
                await WaitUntilAsync(() => viewModel.HasError);
                await SettleAsync();
                Assert.Equal(Visibility.Visible, window.ErrorPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, window.VideoStage.Visibility);
                Assert.Null(window.Player.Source);
            }
            finally
            {
                window?.Close();
                DeleteFolder(folder);
            }
        });
    }

    [Fact]
    public void The_window_opens_where_it_was_closed_and_never_off_screen()
    {
        RunOnUi(() =>
        {
            var viewModel = new QuickViewViewModel(_ => { });
            var window = new QuickViewWindow { DataContext = viewModel };
            window.ApplyPlacement(new WindowPlacement { Left = 40, Top = 30, Width = 900, Height = 640, IsMaximized = true });
            Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
            Assert.Equal((40d, 30d, 900d, 640d), (window.Left, window.Top, window.Width, window.Height));
            Assert.Equal(WindowState.Maximized, window.WindowState);

            var lost = new QuickViewWindow { DataContext = new QuickViewViewModel(_ => { }) };
            lost.ApplyPlacement(new WindowPlacement { Left = -50_000, Top = -50_000, Width = 900, Height = 640 });
            Assert.Equal(WindowStartupLocation.CenterScreen, lost.WindowStartupLocation);

            var full = new QuickViewViewModel(_ => { });
            var again = new QuickViewWindow { DataContext = full };
            again.ApplyPlacement(new WindowPlacement { Left = 40, Top = 30, Width = 900, Height = 640, IsFullScreen = true });
            Assert.True(full.IsFullScreen);
            Assert.Equal(WindowStyle.None, again.WindowStyle);
            Assert.Equal(new Rect(40, 30, 900, 640), new Rect(again.Placement.Left, again.Placement.Top, again.Placement.Width, again.Placement.Height));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Settings_say_shortly_what_opening_photos_with_Pearl_does()
    {
        var main = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        // T153: General's caption names updates now (they moved there from Privacy).
        Assert.Contains("Text=\"Theme, opening photos, updates\"", main, StringComparison.Ordinal);
        var openWith = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "ViewModels", "LibraryShellViewModel.OpenWith.cs"));
        foreach (var word in new[] { "ProgID", "registry", "Registry", "HKCU" })
        {
            Assert.DoesNotContain($"\"{word}", openWith, StringComparison.Ordinal);
            Assert.DoesNotContain($" {word} ", Between(openWith, "public string OpenWithStatusText", "public string OpenWithNotice"), StringComparison.Ordinal);
        }
    }

    // Helpers ---------------------------------------------------------------------------------------------------------

    private static Point PhotoPointUnder(QuickViewViewModel viewModel, Point pointer)
    {
        var matrix = viewModel.PhotoTransform;
        matrix.Invert();
        return matrix.Transform(pointer);
    }

    private static Rect Round(Rect rect) => new(Math.Round(rect.X, 3), Math.Round(rect.Y, 3), Math.Round(rect.Width, 3), Math.Round(rect.Height, 3));

    private static async Task<QuickViewViewModel> OpenAsync(string path)
    {
        var viewModel = new QuickViewViewModel(_ => { });
        viewModel.Open(path);
        await WaitUntilAsync(() => (viewModel.ImageSource is not null || viewModel.VideoUri is not null || viewModel.HasError) && viewModel.IsFolderListed);
        return viewModel;
    }

    /// <summary>T124: each file gets its own window in the one quick viewer; they are independent; closing one leaves the rest.</summary>
    [Fact]
    public void Each_file_opens_its_own_window_a_step_aside_and_closing_one_leaves_the_others()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(3, width: 1600, height: 1200);
            var lastClosed = false;
            var closing = 0;
            var set = new QuickViewWindows(OffScreenWindow, _ => closing++, () => lastClosed = true, () => new Rect(-20_000, -20_000, 6_000, 4_000));
            try
            {
                var first = set.Show(Path.Combine(folder, "IMG_1.png"));
                var second = set.Show(Path.Combine(folder, "IMG_2.png"));
                var one = (QuickViewViewModel)first.DataContext;
                var two = (QuickViewViewModel)second.DataContext;
                await WaitUntilAsync(() => one.ImageSource is not null && two.ImageSource is not null && one.IsFolderListed && two.IsFolderListed);
                await SettleAsync();

                // Two windows, two photos: the first one was not replaced.
                Assert.Equal(2, set.Open.Count);
                Assert.NotSame(first, second);
                Assert.Equal("IMG_1.png", one.Title);
                Assert.Equal("IMG_2.png", two.Title);
                Assert.True(first.IsVisible && second.IsVisible);
                // A step aside, not exactly over the first.
                Assert.Equal(first.Left + QuickViewWindows.Step, second.Left, 1);
                Assert.Equal(first.Top + QuickViewWindows.Step, second.Top, 1);

                // Independent: zoom and the folder walk of one leave the other as it was.
                two.ZoomInCommand.Execute(null);
                Assert.True(second.HandleKey(Key.Right, ModifierKeys.None));
                await WaitUntilAsync(() => two.Title == "IMG_3.png");
                Assert.True(one.IsZoomFit);
                Assert.Equal("IMG_1.png", one.Title);

                // Closing one leaves the other; the quick viewer goes on.
                first.Close();
                await SettleAsync();
                Assert.Same(second, Assert.Single(set.Open));
                Assert.True(second.IsVisible);
                Assert.False(lastClosed);
                Assert.Equal(1, closing);

                second.Close();
                await SettleAsync();
                Assert.Empty(set.Open);
                Assert.True(lastClosed);
            }
            finally
            {
                foreach (var window in set.Open.ToList())
                {
                    window.Close();
                }

                DeleteFolder(folder);
            }
        });
    }

    /// <summary>T124: past the limit the file opens in the window used last, which says so; no more windows are made.</summary>
    [Fact]
    public void Past_the_limit_the_file_opens_in_the_window_used_last_and_says_so()
    {
        RunOnUi(async () =>
        {
            var folder = CreateFolder(2);
            var set = new QuickViewWindows(OffScreenWindow, _ => { }, () => { }, () => new Rect(-20_000, -20_000, 6_000, 4_000));
            try
            {
                for (var number = 0; number < QuickViewWindows.Limit; number++)
                {
                    set.Show(Path.Combine(folder, "IMG_1.png"));
                }

                Assert.Equal(QuickViewWindows.Limit, set.Open.Count);
                // No two windows exactly on top of each other.
                Assert.Equal(set.Open.Count, set.Open.Select(window => (window.Left, window.Top)).Distinct().Count());
                var last = set.Open[^1];
                var shown = set.Show(Path.Combine(folder, "IMG_2.png"));
                Assert.Same(last, shown);
                Assert.Equal(QuickViewWindows.Limit, set.Open.Count);
                var model = (QuickViewViewModel)shown.DataContext;
                Assert.Equal("IMG_2.png", model.Title);
                Assert.True(model.HasNotice);
                Assert.Contains(QuickViewWindows.Limit.ToString(System.Globalization.CultureInfo.CurrentCulture), model.Notice, StringComparison.Ordinal);
                await SettleAsync();
            }
            finally
            {
                foreach (var window in set.Open.ToList())
                {
                    window.Close();
                }

                DeleteFolder(folder);
            }
        });
    }

    private static QuickViewWindow OffScreenWindow()
    {
        EnsureApplicationResources();
        return new QuickViewWindow
        {
            DataContext = new QuickViewViewModel(_ => { }),
            Width = 900,
            Height = 640,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
    }

    private static QuickViewWindow ShowWindow(QuickViewViewModel viewModel)
    {
        EnsureApplicationResources();
        var window = new QuickViewWindow
        {
            DataContext = viewModel,
            Width = 1100,
            Height = 760,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    private static string CreateFolder(int count, int width = 64, int height = 48)
    {
        var folder = CreateTempFolder();
        for (var number = 1; number <= count; number++)
        {
            TestImageFactory.CreatePng(Path.Combine(folder, $"IMG_{number}.png"), width, height);
        }

        return folder;
    }

    private static string CreateTempFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "QuickViewWindow " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>A neighbour or a thumbnail may still be read in the background when a test ends: the folder goes once it is free.</summary>
    private static void DeleteFolder(string folder)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 30)
            {
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException) when (attempt < 30)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static string Fingerprint(string path)
    {
        var info = new FileInfo(path);
        return $"{info.Length} {info.LastWriteTimeUtc.Ticks} {info.Attributes} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}";
    }

    private static string ReadWindowXaml() => SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "QuickViewWindow.xaml"));

    private static string Between(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"not found: {start}");
        var to = text.IndexOf(end, from + 1, StringComparison.Ordinal);
        Assert.True(to > from, $"not found after it: {end}");
        return text[from..to];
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The condition was not met in time.");
            }

            await Task.Delay(20);
        }
    }

    private static async Task SettleAsync()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            await Task.Delay(40);
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>Runs the test on a UI thread of its own, as the app runs the quick viewer (its model is single-threaded).</summary>
    private static void RunOnUi(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            _ = RunAsync().ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();

            async Task RunAsync()
            {
                try
                {
                    EnsureApplicationResources();
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "the quick viewer test did not finish");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private static void EnsureApplicationResources()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var (key, source) in new[]
                 {
                     ("HighTextBrush", "Themes/PearlGlassBrushes.xaml"),
                     ("PearlFontFamily", "Themes/PearlTypography.xaml"),
                     ("PearlLightCardStyle", "Themes/PearlComponents.xaml")
                 })
        {
            if (app.TryFindResource(key) is null)
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/PearlPhotos.Desktop;component/{source}", UriKind.Relative) });
            }
        }

        app.Resources["BoolToVisibility"] = app.TryFindResource("BoolToVisibility") ?? new BooleanToVisibilityConverter();
        app.Resources["FillWhenTrue"] = app.TryFindResource("FillWhenTrue") ?? new IconVariantConverter();
    }
}
