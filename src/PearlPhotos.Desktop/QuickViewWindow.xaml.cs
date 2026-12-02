using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Desktop.QuickView;

namespace PearlPhotos.Desktop;

/// <summary>
/// The quick viewer's window (T57b, the owner's mock-up, D21). The photo on its own; the panel, arrows and thumbnails
/// come with the mouse and go 2 s after it rests. The wheel zooms towards the pointer, a double-click is Fit ↔ 100 %,
/// and the photo is dragged past Fit. Keys: <see cref="QuickViewViewModel.HandleKey"/>. The window drives the video and
/// Live Photo players from the model, goes full screen, and gives its place on screen to be kept (<see cref="Placement"/>).
/// </summary>
public partial class QuickViewWindow : Window
{
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private QuickViewViewModel? viewModel;
    private Point? dragFrom;
    private Point lastPointer = new(double.NaN, double.NaN);
    private (WindowStyle Style, ResizeMode Resize, WindowState State, Rect Bounds)? beforeFullScreen;

    public QuickViewWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, args) => Attach(args.NewValue as QuickViewViewModel);
        clock.Tick += Clock_Tick;
        Loaded += (_, _) =>
        {
            ApplyDpi();
            clock.Start();
            ScrollStripToCurrent();
        };
        Closed += (_, _) =>
        {
            viewModel?.StopGif();
            clock.Stop();
            Player.Stop();
            EnginePlayer.Close();
            MotionPlayer.Stop();
            Attach(null);
        };
        DpiChanged += (_, _) => ApplyDpi();
    }

    /// <summary>Where the window is and how it is shown, to open the same way next time (kept with the app's settings).</summary>
    public WindowPlacement Placement
    {
        get
        {
            var bounds = beforeFullScreen?.Bounds ?? NormalBounds();
            return new WindowPlacement
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                IsMaximized = (beforeFullScreen?.State ?? WindowState) == WindowState.Maximized,
                IsFullScreen = viewModel?.IsFullScreen == true
            };
        }
    }

    /// <summary>The window's place when it is neither maximized nor full screen.</summary>
    private Rect NormalBounds()
        => WindowState == WindowState.Normal || RestoreBounds.IsEmpty ? new Rect(Left, Top, Width, Height) : RestoreBounds;

    /// <summary>Opens where it was last closed, when that place is still on a screen; full screen again if it was.</summary>
    public void ApplyPlacement(WindowPlacement? placement)
    {
        if (placement is not { Width: >= 200, Height: >= 150 })
        {
            return;
        }

        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var window = new Rect(placement.Left, placement.Top, placement.Width, placement.Height);
        if (screen.IntersectsWith(window) && Rect.Intersect(screen, window) is { Width: >= 120, Height: >= 80 })
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = placement.Left;
            Top = placement.Top;
            Width = Math.Max(MinWidth, placement.Width);
            Height = Math.Max(MinHeight, placement.Height);
        }

        if (placement.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }

        if (placement.IsFullScreen && viewModel is not null)
        {
            viewModel.IsFullScreen = true;
        }
    }

    private void Attach(QuickViewViewModel? model)
    {
        if (viewModel is not null)
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.Motion.PropertyChanged -= OnMotionPropertyChanged;
            viewModel.CloseRequested -= OnCloseRequested;
            viewModel.VideoSeekRequested -= OnVideoSeekRequested;
        }

        viewModel = model;
        if (model is not null)
        {
            model.PropertyChanged += OnViewModelPropertyChanged;
            model.Motion.PropertyChanged += OnMotionPropertyChanged;
            model.CloseRequested += OnCloseRequested;
            model.VideoSeekRequested += OnVideoSeekRequested;
            ApplyDpi();
            if (Stage.ActualWidth > 0)
            {
                model.SetViewport(Stage.ActualWidth, Stage.ActualHeight);
            }

            if (VideoStage.ActualWidth > 0)
            {
                model.SetVideoViewport(VideoStage.ActualWidth, VideoStage.ActualHeight);
            }

            ApplyVideo();
            ApplyFullScreen();
        }
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(QuickViewViewModel.VideoUri):
                ApplyVideo();
                break;
            case nameof(QuickViewViewModel.IsPlaying):
                ApplyPlayback();
                break;
            case nameof(QuickViewViewModel.IsFullScreen):
                ApplyFullScreen();
                break;
            case nameof(QuickViewViewModel.CurrentIndex):
            case nameof(QuickViewViewModel.StripItems):
            case nameof(QuickViewViewModel.IsChromeVisible):
                ScrollStripToCurrent();
                break;
        }
    }

    private void Clock_Tick(object? sender, EventArgs e)
    {
        if (viewModel is null)
        {
            return;
        }

        viewModel.UpdateChromeIdle(DateTime.UtcNow, !IgnoresPointer && IsPointerOverChrome());
        if (viewModel is { IsVideo: true, IsPlaying: true })
        {
            viewModel.SetVideoPosition(UsesEngine ? EnginePlayer.Position : Player.Position);
        }
    }

    /// <summary>The pointer rests on the panel, an arrow, the thumbnails, the info card or the video's controls: they stay.</summary>
    private bool IsPointerOverChrome()
        => TopBar.IsMouseOver || Strip.IsMouseOver || PreviousButton.IsMouseOver || NextButton.IsMouseOver
           || InfoCard.IsMouseOver || VideoControls.IsMouseOver || LiveBadge.IsMouseOver;

    private void ApplyDpi()
    {
        if (viewModel is not null && PresentationSource.FromVisual(this) is not null)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            viewModel.SetDpiScale(dpi.DpiScaleX, dpi.DpiScaleY);
        }
    }

    // The mouse -----------------------------------------------------------------------------------------------------

    /// <summary>The design capture's window ignores the real pointer of the person running it (it may rest over the window).</summary>
    internal bool IgnoresPointer { get; set; }

    private void Root_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (IgnoresPointer)
        {
            return;
        }

        // WPF also reports a "move" when what lies under a resting pointer changes: only a real move wakes the panel.
        var position = e.GetPosition(this);
        if (position == lastPointer)
        {
            return;
        }

        lastPointer = position;
        viewModel?.WakeChrome(DateTime.UtcNow);
    }

    private void Root_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IgnoresPointer)
        {
            viewModel?.WakeChrome(DateTime.UtcNow);
        }
    }

    /// <summary>The wheel zooms towards the pointer (D21); it never changes the file shown.</summary>
    private void Root_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (viewModel is not { IsPhoto: true })
        {
            return;
        }

        viewModel.ZoomByWheel(e.Delta, e.GetPosition(Stage));
        UpdateStageCursor();
        e.Handled = true;
    }

    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e) => viewModel?.SetViewport(e.NewSize.Width, e.NewSize.Height);

    private void VideoStage_SizeChanged(object sender, SizeChangedEventArgs e) => viewModel?.SetVideoViewport(e.NewSize.Width, e.NewSize.Height);

    private void Stage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (viewModel is not { IsPhoto: true })
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            viewModel.ToggleFitActual(e.GetPosition(Stage));
            UpdateStageCursor();
            e.Handled = true;
            return;
        }

        if (viewModel.IsZoomedBeyondFit && Stage.CaptureMouse())
        {
            dragFrom = e.GetPosition(Stage);
            // The closed hand while the photo is held (T122), the open one over it otherwise.
            Stage.Cursor = HandCursors.Closed(this);
            e.Handled = true;
        }
    }

    private void Stage_MouseMove(object sender, MouseEventArgs e)
    {
        if (dragFrom is not { } from || viewModel is null)
        {
            UpdateStageCursor();
            return;
        }

        var position = e.GetPosition(Stage);
        viewModel.PanBy(position.X - from.X, position.Y - from.Y);
        dragFrom = position;
    }

    private void Stage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (dragFrom is null)
        {
            return;
        }

        dragFrom = null;
        Stage.ReleaseMouseCapture();
        UpdateStageCursor();
    }

    /// <summary>The cursor over the photo now (tests).</summary>
    internal Cursor? StageCursor => Stage.Cursor;

    /// <summary>The open hand over a photo larger than the window (it can be dragged), else the arrow.</summary>
    internal void UpdateStageCursor()
    {
        if (dragFrom is not null)
        {
            return;
        }

        if (viewModel is { IsPhoto: true, IsZoomedBeyondFit: true })
        {
            Stage.Cursor = HandCursors.Open(this);
        }
        else
        {
            Stage.ClearValue(CursorProperty);
        }
    }

    // Keys ------------------------------------------------------------------------------------------------------------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!e.Handled && HandleKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    /// <summary>The window's keys (tests call it with the modifiers they mean; Keyboard.Modifiers is the real keyboard's).</summary>
    public bool HandleKey(Key key, ModifierKeys modifiers) => viewModel?.HandleKey(key, modifiers) == true;

    // Video and Live Photo ------------------------------------------------------------------------------------------

    /// <summary>A video opens paused on its first frame (the player draws it while scrubbing), with Play in the middle.</summary>
    private void ApplyVideo()
    {
        var uri = viewModel?.VideoUri;
        if (uri is null)
        {
            Player.Stop();
            Player.Source = null;
            EnginePlayer.Path = null;
            return;
        }

        if (uri.IsFile && PearlPhotos.Media.Video.MediaEnginePlayer.IsPreferredFor(uri.LocalPath))
        {
            // T100 stage C: VOB, MPG, WEBM: Media Foundation's player (with Pearl's MPEG-2 decoder) opens them.
            Player.Stop();
            Player.Source = null;
            EnginePlayer.Path = uri.LocalPath;
            return;
        }

        EnginePlayer.Path = null;
        Player.Source = uri;
        Player.Pause();
    }

    /// <summary>T100 stage C: the open video plays in Media Foundation's player.</summary>
    private bool UsesEngine => EnginePlayer.Path is not null;

    private void EnginePlayer_MediaOpened(object? sender, EventArgs e)
    {
        if (viewModel is null)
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
        EnginePlayer.Pause();
        if (viewModel is not null)
        {
            viewModel.SetVideoPosition(viewModel.VideoDuration);
            viewModel.VideoEnded();
        }
    }

    private void EnginePlayer_MediaFailed(object? sender, string message) => viewModel?.NotifyVideoFailed();

    private void ApplyPlayback()
    {
        if (viewModel?.VideoUri is null)
        {
            return;
        }

        if (UsesEngine)
        {
            if (viewModel.IsPlaying)
            {
                EnginePlayer.Play();
            }
            else
            {
                EnginePlayer.Pause();
            }

            return;
        }

        if (viewModel.IsPlaying)
        {
            Player.Play();
        }
        else
        {
            Player.Pause();
        }
    }

    private void OnVideoSeekRequested(object? sender, TimeSpan position)
    {
        if (UsesEngine)
        {
            EnginePlayer.Position = position;
        }
        else
        {
            Player.Position = position;
        }
    }

    private void Player_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (viewModel is null)
        {
            return;
        }

        viewModel.SetVideoNaturalSize(Player.NaturalVideoWidth, Player.NaturalVideoHeight);
        if (Player.NaturalDuration.HasTimeSpan)
        {
            viewModel.SetVideoDuration(Player.NaturalDuration.TimeSpan);
        }

        // The first frame, not a black box.
        Player.Position = TimeSpan.Zero;
    }

    private void Player_MediaEnded(object sender, RoutedEventArgs e)
    {
        Player.Pause();
        if (viewModel is not null)
        {
            viewModel.SetVideoPosition(viewModel.VideoDuration);
            viewModel.VideoEnded();
        }
    }

    private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e) => viewModel?.NotifyVideoFailed();

    private void VideoSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (viewModel is not { IsVideo: true })
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            viewModel.IsFullScreen = !viewModel.IsFullScreen;
        }
        else if (viewModel.TogglePlaybackCommand.CanExecute(null))
        {
            viewModel.TogglePlaybackCommand.Execute(null);
        }

        e.Handled = true;
    }

    private void LiveBadge_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel?.ToggleMotionCommand.CanExecute(null) == true)
        {
            viewModel.ToggleMotionCommand.Execute(null);
        }
    }

    private void OnMotionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (viewModel is null)
        {
            return;
        }

        if (viewModel.Motion.IsPlaying && viewModel.MotionPath is { } motion)
        {
            MotionPlayer.Source = new Uri(motion);
            MotionPlayer.Position = TimeSpan.Zero;
            MotionPlayer.Play();
        }
        else
        {
            MotionPlayer.Stop();
            MotionPlayer.Source = null;
        }
    }

    private void MotionPlayer_MediaEnded(object sender, RoutedEventArgs e) => viewModel?.MotionEnded();

    private void MotionPlayer_MediaFailed(object? sender, ExceptionRoutedEventArgs e) => viewModel?.MotionEnded();

    // Full screen ---------------------------------------------------------------------------------------------------

    private void ApplyFullScreen()
    {
        var fullScreen = viewModel?.IsFullScreen == true;
        if (fullScreen && beforeFullScreen is null)
        {
            beforeFullScreen = (WindowStyle, ResizeMode, WindowState, NormalBounds());
            // Without a frame first: a maximized window with no frame covers the taskbar too.
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else if (!fullScreen && beforeFullScreen is { } before)
        {
            beforeFullScreen = null;
            WindowState = WindowState.Normal;
            WindowStyle = before.Style;
            ResizeMode = before.Resize;
            WindowState = before.State;
        }
    }

    // The strip -----------------------------------------------------------------------------------------------------

    /// <summary>The current thumbnail in the middle of the strip (only the thumbnails in view are made, T56).</summary>
    private void ScrollStripToCurrent()
    {
        if (viewModel is not { HasNeighbours: true } model || !IsLoaded)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            var index = model.CurrentIndex;
            if (FindDescendant<VirtualizingStackPanel>(StripList) is not { } panel || FindDescendant<ScrollViewer>(StripList) is not { } scroller
                || index < 0 || index >= model.StripItems.Count)
            {
                return;
            }

            panel.BringIndexIntoViewPublic(index);
            StripList.UpdateLayout();
            if (StripList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement item)
            {
                var left = item.TransformToAncestor(scroller).Transform(new Point(0, 0)).X;
                var target = scroller.HorizontalOffset + left + item.ActualWidth / 2 - scroller.ViewportWidth / 2;
                scroller.ScrollToHorizontalOffset(Math.Max(0, target));
            }
        }, DispatcherPriority.Loaded);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var child = 0; child < VisualTreeHelper.GetChildrenCount(root); child++)
        {
            var element = VisualTreeHelper.GetChild(root, child);
            if (element is T found)
            {
                return found;
            }

            if (FindDescendant<T>(element) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    /// <summary>Brings the window to the front for a file handed over by a second double click.</summary>
    public void BringToFront() => WindowActivation.BringToFront(this);
}
