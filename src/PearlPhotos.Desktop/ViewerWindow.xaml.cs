using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public partial class ViewerWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private HwndSource? hwndSource;
    private readonly DispatcherTimer videoClock;
    private ViewerViewModel? watched;
    private WindowState stateBeforeFullScreen;
    private Rect boundsBeforeFullScreen;
    private readonly DispatcherTimer motionLimit;
    private Point? zoomAnchor;
    private Point? panFrom;
    private bool isZoomGliding;
    private double zoomGlideFrom;
    private double zoomGlideGoal;
    private long zoomGlideStart;

    public ViewerWindow()
    {
        InitializeComponent();
        Loaded += ViewerWindow_Loaded;
        DataContextChanged += (_, _) => Watch(DataContext as ViewerViewModel);
        // While a video is open: the time and the seek bar follow the player, and the controls rest after 2 s.
        videoClock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        videoClock.Tick += VideoClock_Tick;
        motionLimit = new DispatcherTimer();
        motionLimit.Tick += (_, _) => EndMotion();
    }

    private ViewerViewModel? ViewModel => DataContext as ViewerViewModel;


    /// <summary>The view model drives the players (play, pause, seek), full screen and the strip's scroll.</summary>
    private void Watch(ViewerViewModel? viewModel)
    {
        if (watched is not null)
        {
            watched.PropertyChanged -= ViewModel_PropertyChanged;
            watched.VideoSeekRequested -= ViewModel_VideoSeekRequested;
            watched.FilmstripCurrentChanged -= ViewModel_FilmstripCurrentChanged;
            watched.LiveMotionRestartRequested -= ViewModel_LiveMotionRestartRequested;
            watched.ZoomGlideCancelled -= ViewModel_ZoomGlideCancelled;
            watched.ZoomGlide = null;
            StopZoomGlide();
            motionLimit.Stop();
        }

        watched = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += ViewModel_PropertyChanged;
            viewModel.VideoSeekRequested += ViewModel_VideoSeekRequested;
            viewModel.FilmstripCurrentChanged += ViewModel_FilmstripCurrentChanged;
            viewModel.LiveMotionRestartRequested += ViewModel_LiveMotionRestartRequested;
            viewModel.ZoomGlideCancelled += ViewModel_ZoomGlideCancelled;
            viewModel.ZoomGlide = StartZoomGlide;
            UpdateVideoClock();
            // The photo was loaded before this window existed (T107): its strip goes to it once the strip is laid out.
            ScrollFilmstripWhenReady();
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ViewerViewModel viewModel)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(ViewerViewModel.IsPlaying):
                ApplyPlayback(viewModel);
                break;
            case nameof(ViewerViewModel.VideoUri):
                // A new video: opened and held on its first frame (it never plays by itself).
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    if (viewModel.ShowVideo && !viewModel.UsesEnginePlayer)
                    {
                        VideoPlayer.Pause();
                    }
                });
                UpdateVideoClock();
                break;
            case nameof(ViewerViewModel.IsZoomedBeyondFit):
                UpdatePanCursor();
                break;
            case nameof(ViewerViewModel.IsFullScreen):
                ApplyFullScreen(viewModel.IsFullScreen);
                break;
            case nameof(ViewerViewModel.IsVideoMode):
                UpdateVideoClock();
                break;
        }
    }

    private void ApplyPlayback(ViewerViewModel viewModel)
    {
        // A motion is started by LiveMotionRestartRequested; stopped, so nothing resumes from where it was.
        if (!viewModel.IsPlaying)
        {
            motionLimit.Stop();
            MotionPlayer.Stop();
        }

        if (viewModel.IsVideoMode && viewModel.ShowVideo)
        {
            if (viewModel.UsesEnginePlayer)
            {
                if (viewModel.IsPlaying)
                {
                    EnginePlayer.Play();
                }
                else
                {
                    EnginePlayer.Pause();
                }
            }
            else if (viewModel.IsPlaying)
            {
                VideoPlayer.Play();
            }
            else
            {
                VideoPlayer.Pause();
            }
        }
    }

    private void ViewModel_VideoSeekRequested(object? sender, TimeSpan position)
    {
        if (ViewModel?.UsesEnginePlayer == true)
        {
            EnginePlayer.Position = position;
        }
        else
        {
            VideoPlayer.Position = position;
        }
    }

    private void UpdateVideoClock()
    {
        if (ViewModel?.IsVideoMode == true)
        {
            videoClock.Start();
        }
        else
        {
            videoClock.Stop();
        }
    }

    private void VideoClock_Tick(object? sender, EventArgs e)
    {
        if (ViewModel is not { IsVideoMode: true } viewModel)
        {
            videoClock.Stop();
            return;
        }

        if (viewModel.IsPlaying)
        {
            viewModel.SetVideoPosition(viewModel.UsesEnginePlayer ? EnginePlayer.Position : VideoPlayer.Position);
        }

        viewModel.UpdateVideoControlsIdle(DateTime.UtcNow);
    }

    private void VideoStage_MouseMove(object sender, MouseEventArgs e)
        => ViewModel?.WakeVideoControls(DateTime.UtcNow);

    /// <summary>A double-click on the video: full screen, or back (the two clicks' play/pause cancel out).</summary>
    private void VideoSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && ViewModel is { IsVideoMode: true } viewModel)
        {
            viewModel.IsFullScreen = !viewModel.IsFullScreen;
            e.Handled = true;
        }
    }

    private void VideoSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        ToggleMediaPlayback();
        e.Handled = true;
    }

    private void VideoPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        viewModel.SetVideoNaturalSize(VideoPlayer.NaturalVideoWidth, VideoPlayer.NaturalVideoHeight);
        if (VideoPlayer.NaturalDuration.HasTimeSpan)
        {
            viewModel.SetVideoDuration(VideoPlayer.NaturalDuration.TimeSpan);
        }
    }

    private void EnginePlayer_MediaOpened(object? sender, EventArgs e)
    {
        if (ViewModel is not { UsesEnginePlayer: true } viewModel)
        {
            return;
        }

        viewModel.SetVideoNaturalSize(EnginePlayer.NaturalVideoWidth, EnginePlayer.NaturalVideoHeight);
        if (EnginePlayer.NaturalDuration is { } duration)
        {
            viewModel.SetVideoDuration(duration);
        }
    }

    private void EnginePlayer_MediaEnded(object? sender, EventArgs e)
    {
        if (ViewModel is { UsesEnginePlayer: true } viewModel)
        {
            viewModel.SetVideoPosition(viewModel.VideoDuration);
            viewModel.VideoEnded();
        }
    }

    private async void EnginePlayer_MediaFailed(object? sender, string message)
    {
        if (ViewModel is { UsesEnginePlayer: true } viewModel)
        {
            await viewModel.NotifyVideoPlaybackFailedAsync(message).ConfigureAwait(true);
        }
    }

    private void VideoPlayer_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.SetVideoPosition(viewModel.VideoDuration);
            viewModel.VideoEnded();
        }
    }

    /// <summary>
    /// Full screen (a video): the whole monitor, taskbar included, with only the video; Esc or the button leaves it
    /// and the window returns to where it was.
    /// </summary>
    private void ApplyFullScreen(bool fullScreen)
    {
        TitleRow.Height = new GridLength(fullScreen ? 0 : 96);
        FilmstripRow.Height = new GridLength(fullScreen ? 0 : 146);
        Filmstrip.Visibility = fullScreen ? Visibility.Collapsed : Visibility.Visible;
        InfoPanel.Visibility = fullScreen || ViewModel?.IsInfoPanelVisible != true ? Visibility.Collapsed : Visibility.Visible;
        FullScreenBackdrop.Visibility = fullScreen ? Visibility.Visible : Visibility.Collapsed;
        ImageViewport.Margin = fullScreen ? new Thickness(0) : new Thickness(72, 6, 48, 18);
        VideoFrame.CornerRadius = new CornerRadius(fullScreen ? 0 : 12);
        if (fullScreen)
        {
            stateBeforeFullScreen = WindowState;
            boundsBeforeFullScreen = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (MonitorBounds() is { } monitor)
            {
                WindowState = WindowState.Normal;
                (Left, Top, Width, Height) = (monitor.Left, monitor.Top, monitor.Width, monitor.Height);
            }
        }
        else
        {
            if (!boundsBeforeFullScreen.IsEmpty)
            {
                (Left, Top, Width, Height) = (boundsBeforeFullScreen.Left, boundsBeforeFullScreen.Top, boundsBeforeFullScreen.Width, boundsBeforeFullScreen.Height);
            }

            WindowState = stateBeforeFullScreen;
            // The info panel follows its own setting again.
            InfoPanel.ClearValue(VisibilityProperty);
            BindingOperations.SetBinding(InfoPanel, VisibilityProperty, new Binding(nameof(ViewerViewModel.IsInfoPanelVisible)) { Converter = new BooleanToVisibilityConverter() });
        }

        UpdateViewportSize();
    }

    /// <summary>The monitor the window is on, in this window's units.</summary>
    private Rect? MonitorBounds()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info) || PresentationSource.FromVisual(this)?.CompositionTarget is not { } target)
        {
            return null;
        }

        var toDips = target.TransformFromDevice;
        var topLeft = toDips.Transform(new Point(info.Monitor.Left, info.Monitor.Top));
        var bottomRight = toDips.Transform(new Point(info.Monitor.Right, info.Monitor.Bottom));
        return new Rect(topLeft, bottomRight);
    }

    /// <summary>The strip keeps the current item in view (it holds the collection around it, not just its neighbours).</summary>
    private void ViewModel_FilmstripCurrentChanged(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ScrollFilmstripToCurrent);

    private bool filmstripScrollWaiting;

    /// <summary>The strip goes to the current photo as soon as it has its items laid out (now, or after its next layout).</summary>
    private void ScrollFilmstripWhenReady()
    {
        if (filmstripScrollWaiting)
        {
            return;
        }

        filmstripScrollWaiting = true;
        FilmstripList.LayoutUpdated += FilmstripList_LayoutUpdated;
        FilmstripList.InvalidateMeasure();
    }

    private void FilmstripList_LayoutUpdated(object? sender, EventArgs e)
    {
        if (ViewModel is not { } viewModel
            || viewModel.FilmstripItems.Count > 0 && (FindDescendant<ScrollViewer>(FilmstripList) is not { ViewportWidth: > 0 }))
        {
            // Not laid out yet (no template, no size): the next layout.
            return;
        }

        FilmstripList.LayoutUpdated -= FilmstripList_LayoutUpdated;
        filmstripScrollWaiting = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ScrollFilmstripToCurrent);
    }

    private void ScrollFilmstripToCurrent()
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var index = -1;
        for (var i = 0; i < viewModel.FilmstripItems.Count; i++)
        {
            if (viewModel.FilmstripItems[i].IsCurrent)
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return;
        }

        if (FindDescendant<ScrollViewer>(FilmstripList) is not { ViewportWidth: > 0 } scroller)
        {
            // The strip is not laid out yet (T107: it showed photos of another day until the first arrow).
            ScrollFilmstripWhenReady();
            return;
        }

        // The strip is virtualized: the current item is made first, then put in the middle of the strip.
        if (FindDescendant<VirtualizingStackPanel>(FilmstripList) is { } panel)
        {
            panel.BringIndexIntoViewPublic(index);
            FilmstripList.UpdateLayout();
        }

        // T186: by whole thumbnails, the current one in the middle (or as near as the ends allow): none is cut at an edge.
        var first = Math.Clamp(index - (filmstripVisibleCount - 1) / 2, 0, Math.Max(0, viewModel.FilmstripItems.Count - filmstripVisibleCount));
        scroller.ScrollToHorizontalOffset(Math.Min(first * FilmstripPitchNow(), scroller.ScrollableWidth));
    }

    /// <summary>
    /// The step from one thumbnail to the next as laid out: 193 at 100 %, 192.8 at 125 % (layout rounds it to whole device
    /// pixels); a step counted as 193 there drifts by a pixel every five thumbnails.
    /// </summary>
    private double FilmstripPitchNow()
    {
        for (var index = 0; index < FilmstripList.Items.Count; index++)
        {
            if (FilmstripList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement { ActualWidth: > 0 } container)
            {
                return container.ActualWidth;
            }
        }

        return FilmstripPitch;
    }

    /// <summary>A thumbnail of the strip with the gap after it (176 + 17, as ViewerWindow.xaml draws them).</summary>
    internal const double FilmstripPitch = 193;

    private const double FilmstripGap = 17;

    /// <summary>The room left and right of the thumbnails for the current one's ring (the strip's padding).</summary>
    private const double FilmstripRingRoom = 5;

    private int filmstripVisibleCount = 1;

    /// <summary>How many whole thumbnails the strip shows at its width now.</summary>
    internal int FilmstripVisibleCount => filmstripVisibleCount;

    private void Filmstrip_SizeChanged(object sender, SizeChangedEventArgs e) => FitFilmstrip();

    /// <summary>
    /// T186: the strip takes the whole room up to the details panel, as many whole thumbnails as fit (it used to show a
    /// cut one at its edge and leave the rest of the room empty).
    /// </summary>
    private void FitFilmstrip()
    {
        var available = Filmstrip.ActualWidth;
        if (available <= 0)
        {
            return;
        }

        var pitch = FilmstripPitchNow();
        var count = (int)Math.Max(1, Math.Floor((available - (2 * FilmstripRingRoom) + FilmstripGap) / pitch));
        // One pixel of slack: the last thumbnail is whole however its edges are rounded; the next one starts past the view.
        var width = (count * pitch) - FilmstripGap + 1 + (2 * FilmstripRingRoom);
        if (count == filmstripVisibleCount && Math.Abs(FilmstripList.Width - width) < 0.5)
        {
            return;
        }

        filmstripVisibleCount = count;
        FilmstripList.Width = width;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ScrollFilmstripToCurrent);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    private void ViewerWindow_Loaded(object sender, RoutedEventArgs e)
        => UpdateViewportSize();

    private void ViewerWindow_SourceInitialized(object? sender, EventArgs e)
    {
        hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        hwndSource?.AddHook(WindowProc);
        UpdateMaximizeRestoreIcon();
    }

    private void ViewerWindow_Closed(object? sender, EventArgs e)
    {
        ViewModel?.StopGif();
        videoClock.Stop();
        Watch(null);
        if (hwndSource is not null)
        {
            hwndSource.RemoveHook(WindowProc);
            hwndSource = null;
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmGetMinMaxInfo)
        {
            return IntPtr.Zero;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return IntPtr.Zero;
        }

        var placement = WindowWorkAreaCalculator.Calculate(
            new NativePixelRect(
                monitorInfo.Monitor.Left,
                monitorInfo.Monitor.Top,
                monitorInfo.Monitor.Right,
                monitorInfo.Monitor.Bottom),
            new NativePixelRect(
                monitorInfo.Work.Left,
                monitorInfo.Work.Top,
                monitorInfo.Work.Right,
                monitorInfo.Work.Bottom));
        var minMaxInfo = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        minMaxInfo.MaxPosition = new NativePoint(placement.X, placement.Y);
        minMaxInfo.MaxSize = new NativePoint(placement.Width, placement.Height);
        minMaxInfo.MaxTrackSize = new NativePoint(placement.Width, placement.Height);
        Marshal.StructureToPtr(minMaxInfo, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    private void ViewerWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateViewportSize();
        UpdateMaximizeRestoreIcon();
    }

    private void ImageViewport_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateViewportSize();

    private void UpdateViewportSize()
        => ViewModel?.SetViewportSize(ImageViewportContent.ActualWidth, ImageViewportContent.ActualHeight);

    private void ViewerImage_TargetUpdated(object sender, DataTransferEventArgs e)
        => UpdateImageNaturalSize(sender);

    private void ViewerImage_Loaded(object sender, RoutedEventArgs e)
        => UpdateImageNaturalSize(sender);

    private void UpdateImageNaturalSize(object sender)
    {
        if (sender is Image { Source: BitmapSource bitmap } && ViewModel is not null)
        {
            ViewModel.SetImageNaturalSize(bitmap.Width, bitmap.Height);
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaximizeRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateMaximizeRestoreIcon();
    }

    private void UpdateMaximizeRestoreIcon()
    {
        if (MaximizeRestoreIcon is null)
        {
            return;
        }

        var maximized = WindowState == WindowState.Maximized;
        MaximizeRestoreIcon.Kind = maximized ? PearlIconKind.Restore : PearlIconKind.Maximize;
        MaximizeRestoreButton.ToolTip = maximized ? Strings.Viewer_RestoreTip : Strings.Viewer_MaximizeTip;
    }

    private void CloseWindowButton_Click(object sender, RoutedEventArgs e)
        => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            UpdateMaximizeRestoreIcon();
            e.Handled = true;
        }
        else if (WindowState == WindowState.Normal)
        {
            DragMove();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Viewer keys, read before the focused control (a filmstrip or info panel scroller would otherwise take the arrows
    /// for scrolling): arrows previous/next, Home/End first/last, Esc close, Space play, F favorite, R rotate, +/- and
    /// Ctrl +/-/0 zoom. A text field, list or menu with the keyboard keeps its own keys.
    /// </summary>
    private void ViewerWindow_KeyDown(object sender, KeyEventArgs e)
    {
        if (!MainWindow.OwnsKeyboard(Keyboard.FocusedElement) && HandleKey(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    /// <summary>One viewer key with the modifiers held (tests pass them: Keyboard.Modifiers is the real keyboard's).</summary>
    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (ViewModel is null)
        {
            return false;
        }

        if (ViewModel.HandleVideoKey(key, modifiers))
        {
            return true;
        }

        var noModifiers = modifiers == ModifierKeys.None;
        if (noModifiers && key == Key.Home && ViewModel.FirstCommand.CanExecute(null))
        {
            ViewModel.FirstCommand.Execute(null);
            return true;
        }

        if (noModifiers && key == Key.End && ViewModel.LastCommand.CanExecute(null))
        {
            ViewModel.LastCommand.Execute(null);
            return true;
        }

        if (noModifiers && (key == Key.OemPlus || key == Key.Add) && ViewModel.ZoomInCommand.CanExecute(null))
        {
            ViewModel.ZoomInCommand.Execute(null);
            return true;
        }

        if (noModifiers && (key == Key.OemMinus || key == Key.Subtract) && ViewModel.ZoomOutCommand.CanExecute(null))
        {
            ViewModel.ZoomOutCommand.Execute(null);
            return true;
        }

        if (key == Key.Escape)
        {
            // T208: Esc first stops drawing a face's frame; the viewer stays.
            if (ViewModel.IsMarkingFace)
            {
                CancelMarkFace();
                return true;
            }

            Close();
            return true;
        }

        if (key == Key.Left && ViewModel.PreviousCommand.CanExecute(null))
        {
            ViewModel.PreviousCommand.Execute(null);
            return true;
        }

        if (key == Key.Right && ViewModel.NextCommand.CanExecute(null))
        {
            ViewModel.NextCommand.Execute(null);
            return true;
        }

        if (key == Key.Space && (ViewModel.IsVideoMode || ViewModel.IsLivePhotoMode))
        {
            ToggleMediaPlayback();
            return true;
        }

        if (key == Key.Space && noModifiers && ViewModel.Gif is not null)
        {
            ViewModel.ToggleGifCommand.Execute(null);
            return true;
        }

        if (noModifiers && key == Key.I && ViewModel.ToggleInfoPanelCommand.CanExecute(null))
        {
            ViewModel.ToggleInfoPanelCommand.Execute(null);
            return true;
        }

        if (key == Key.F && ViewModel.ToggleFavoriteCommand.CanExecute(null))
        {
            ViewModel.ToggleFavoriteCommand.Execute(null);
            return true;
        }

        if (key == Key.R && ViewModel.RotateRightCommand.CanExecute(null))
        {
            var command = (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift
                ? ViewModel.RotateLeftCommand
                : ViewModel.RotateRightCommand;
            if (command.CanExecute(null))
            {
                command.Execute(null);
                return true;
            }
        }

        if ((modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if ((key == Key.OemPlus || key == Key.Add) && ViewModel.ZoomInCommand.CanExecute(null))
            {
                ViewModel.ZoomInCommand.Execute(null);
                return true;
            }
            else if ((key == Key.OemMinus || key == Key.Subtract) && ViewModel.ZoomOutCommand.CanExecute(null))
            {
                ViewModel.ZoomOutCommand.Execute(null);
                return true;
            }
            else if ((key == Key.D0 || key == Key.NumPad0) && ViewModel.FitToWindowCommand.CanExecute(null))
            {
                ViewModel.FitToWindowCommand.Execute(null);
                return true;
            }
        }

        return false;
    }

    private async void Image_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            await ViewModel.NotifyDecodeFailedAsync(e.ErrorException?.Message ?? "Image decode failed.").ConfigureAwait(true);
        }
    }

    private async void MediaElement_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            await ViewModel.NotifyVideoPlaybackFailedAsync(e.ErrorException?.Message ?? "Media playback failed.").ConfigureAwait(true);
        }
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
        => ToggleMediaPlayback();

    /// <summary>
    /// Every press on LIVE: the motion from its start. Stopped first, so a press before Windows' player has opened or while
    /// it plays can't leave it paused somewhere. If the player never says it ended, the limit gives the still back.
    /// </summary>
    private void ViewModel_LiveMotionRestartRequested(object? sender, EventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        MotionPlayer.Stop();
        MotionPlayer.Position = TimeSpan.Zero;
        MotionPlayer.Play();
        motionLimit.Stop();
        motionLimit.Interval = viewModel.LiveMotionLimit;
        motionLimit.Start();
    }

    /// <summary>The LIVE badge on the photo: plays the motion from its start (T70).</summary>
    private void LiveBadge_Click(object sender, RoutedEventArgs e)
    {
        ToggleMediaPlayback();
        e.Handled = true;
    }

    /// <summary>The motion played to its end: the still again, the badge at rest.</summary>
    private void MotionPlayer_MediaEnded(object sender, RoutedEventArgs e)
        => EndMotion();

    private void EndMotion()
    {
        motionLimit.Stop();
        MotionPlayer.Stop();
        ViewModel?.LiveMotionEnded();
    }

    private void ImageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        ZoomWheelAt(e.Delta, e.GetPosition(ImageScrollViewer));
        e.Handled = true;
    }

    private void ImagePanArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is not { IsPhotoLike: true } viewModel)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            EndPan();
            ToggleFitActualAt(e.GetPosition(ImageScrollViewer));
            e.Handled = true;
            return;
        }

        if (viewModel.IsZoomedBeyondFit && ImagePanArea.CaptureMouse())
        {
            panFrom = e.GetPosition(ImageScrollViewer);
            UpdatePanCursor();
            e.Handled = true;
        }
    }

    private void ImagePanArea_MouseMove(object sender, MouseEventArgs e)
    {
        if (panFrom is not { } from)
        {
            UpdatePanCursor();
            return;
        }

        var now = e.GetPosition(ImageScrollViewer);
        PanBy(now - from);
        panFrom = now;
    }

    private void ImagePanArea_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (panFrom is not null)
        {
            EndPan();
            e.Handled = true;
        }
    }

    private void ImagePanArea_LostMouseCapture(object sender, MouseEventArgs e)
    {
        panFrom = null;
        UpdatePanCursor();
    }

    /// <summary>
    /// The photo follows the mouse. The scroll viewer keeps its offsets inside the photo, so the photo stops at its edge:
    /// no gap beside it, no glide after the button is let go (T37).
    /// </summary>
    internal void PanBy(Vector moved)
    {
        ImageScrollViewer.ScrollToHorizontalOffset(ImageScrollViewer.HorizontalOffset - moved.X);
        ImageScrollViewer.ScrollToVerticalOffset(ImageScrollViewer.VerticalOffset - moved.Y);
        ImageScrollViewer.UpdateLayout();
    }

    /// <summary>A double-click: Fit becomes 100 % with the point under the pointer staying there, anything else Fit.</summary>
    internal void ToggleFitActualAt(Point pointer)
    {
        zoomAnchor = pointer;
        ViewModel?.ToggleFitActual();
    }

    /// <summary>The cursor over the photo now (tests).</summary>
    internal Cursor? PanCursor => ImagePanArea.Cursor;

    private void EndPan()
    {
        panFrom = null;
        if (ImagePanArea.IsMouseCaptured)
        {
            ImagePanArea.ReleaseMouseCapture();
        }

        UpdatePanCursor();
    }

    /// <summary>The open hand over a photo larger than the window, the closed one while it is dragged, else the arrow.</summary>
    private void UpdatePanCursor()
    {
        if (ViewModel is { IsPhotoLike: true, IsZoomedBeyondFit: true })
        {
            ImagePanArea.Cursor = panFrom is null ? HandCursors.Open(this) : HandCursors.Closed(this);
        }
        else
        {
            ImagePanArea.ClearValue(CursorProperty);
        }
    }

    /// <summary>The wheel at a point of the photo's area: that point of the photo stays under the pointer.</summary>
    internal void ZoomWheelAt(int delta, Point pointer)
    {
        zoomAnchor = pointer;
        ViewModel?.ZoomByWheel(delta);
    }

    /// <summary>Whether the zoom may glide: Windows' "Animation effects" setting (tests may replace it).</summary>
    internal static Func<bool> MotionAllowed { get; set; } = () => SystemParameters.ClientAreaAnimation;

    /// <summary>How long a step of the zoom takes on screen. No more than that: nothing goes on after the wheel (T37).</summary>
    internal static readonly TimeSpan ZoomGlideTime = TimeSpan.FromMilliseconds(110);

    private void ViewModel_ZoomGlideCancelled(object? sender, EventArgs e)
    {
        StopZoomGlide();
        zoomAnchor = null;
    }

    private void StartZoomGlide(double goal)
    {
        zoomGlideFrom = ViewModel?.ZoomLevel ?? goal;
        zoomGlideGoal = goal;
        zoomGlideStart = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!MotionAllowed() || !IsVisible)
        {
            StopZoomGlide();
            ZoomKeepingAnchor(goal);
            zoomAnchor = null;
            return;
        }

        if (!isZoomGliding)
        {
            isZoomGliding = true;
            CompositionTarget.Rendering += ZoomGlide_Rendering;
        }
    }

    private void StopZoomGlide()
    {
        if (isZoomGliding)
        {
            isZoomGliding = false;
            CompositionTarget.Rendering -= ZoomGlide_Rendering;
        }
    }

    private void ZoomGlide_Rendering(object? sender, EventArgs e)
    {
        var share = System.Diagnostics.Stopwatch.GetElapsedTime(zoomGlideStart) / ZoomGlideTime;
        if (share >= 1)
        {
            StopZoomGlide();
            ZoomKeepingAnchor(zoomGlideGoal);
            zoomAnchor = null;
            return;
        }

        // Eased towards its end; it stops on the goal, without passing it.
        ZoomKeepingAnchor(zoomGlideFrom + (zoomGlideGoal - zoomGlideFrom) * (1 - (1 - share) * (1 - share)));
    }

    /// <summary>Sets the zoom with the photo's point under the anchor (the pointer, or the window's centre) staying there.</summary>
    private void ZoomKeepingAnchor(double level)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        var anchor = zoomAnchor ?? new Point(ImageScrollViewer.ViewportWidth / 2, ImageScrollViewer.ViewportHeight / 2);
        var onPhoto = ImageScrollViewer.TranslatePoint(anchor, ViewerImage);
        viewModel.ZoomLevel = level;
        ImageScrollViewer.UpdateLayout();
        var now = ViewerImage.TranslatePoint(onPhoto, ImageScrollViewer);
        ImageScrollViewer.ScrollToHorizontalOffset(ImageScrollViewer.HorizontalOffset + now.X - anchor.X);
        ImageScrollViewer.ScrollToVerticalOffset(ImageScrollViewer.VerticalOffset + now.Y - anchor.Y);
        ImageScrollViewer.UpdateLayout();
    }

    /// <summary>Play or pause (the player follows the view model's IsPlaying).</summary>
    private void ToggleMediaPlayback()
    {
        if (ViewModel is { } viewModel && viewModel.TogglePlaybackCommand.CanExecute(null) && !viewModel.IsVideoFailed)
        {
            viewModel.TogglePlaybackCommand.Execute(null);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
