using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// The video player of the viewer (T54, the owner's mock-up, D21): a video opens on its first frame with a big Play in
/// the middle and does not play by itself; the controls lie over the bottom of the video (Play/Pause, "0:03 / 0:06", the
/// seek bar, sound and volume, full screen) and hide two seconds after the mouse last moved while it plays (always
/// shown while paused). Keys: Space play/pause, Shift+Left/Right 5 s, M sound, F11 (or a double-click) full screen, Esc leaves it. The
/// window drives the player from this state; nothing here touches the file.
/// </summary>
public sealed partial class ViewerViewModel
{
    /// <summary>How long the controls stay after the mouse last moved while the video plays.</summary>
    public static readonly TimeSpan VideoControlsIdleDelay = TimeSpan.FromSeconds(2);

    /// <summary>Shift+Left / Shift+Right while a video is open (Left / Right go to the previous / next item).</summary>
    public static readonly TimeSpan VideoSeekStep = TimeSpan.FromSeconds(5);

    /// <summary>Below this width the volume slider folds away (the sound button stays).</summary>
    public const double VideoNarrowWidth = 520;

    private TimeSpan videoPosition;
    private TimeSpan videoDuration;
    private bool isMuted;
    private double volume = 0.8;
    private bool isFullScreen;
    private bool isVideoFailed;
    private bool areVideoControlsAwake = true;
    private DateTime videoPointerMovedUtc = DateTime.MinValue;
    private double videoNaturalWidth;
    private double videoNaturalHeight;

    /// <summary>The player is asked to move to a time (Left/Right, the seek bar, Play at the end).</summary>
    public event EventHandler<TimeSpan>? VideoSeekRequested;

    /// <summary>The first frame shown before it plays: the video's thumbnail, already upright.</summary>
    public bool ShowVideoPoster => IsVideoMode && DisplayImageSource is not null;

    /// <summary>The big round Play in the middle: while the video is not playing and can play.</summary>
    public bool ShowVideoBigPlay => IsVideoMode && !IsPlaying && !IsVideoFailed;

    /// <summary>The controls over the video: always while paused, and while it plays until the mouse rests 2 s.</summary>
    public bool AreVideoControlsVisible => IsVideoMode && !IsVideoFailed && (!IsPlaying || areVideoControlsAwake);

    public TimeSpan VideoPosition => videoPosition;

    public TimeSpan VideoDuration => videoDuration;

    /// <summary>"0:03 / 0:06".</summary>
    public string VideoTimeLabel => $"{DesktopMetadataFormatter.FormatClock(videoPosition)} / {DesktopMetadataFormatter.FormatClock(videoDuration)}";

    /// <summary>The seek bar (seconds). Set by the bar itself: the player follows.</summary>
    public double VideoPositionSeconds
    {
        get => videoPosition.TotalSeconds;
        set
        {
            var target = TimeSpan.FromSeconds(Math.Clamp(value, 0, Math.Max(0, videoDuration.TotalSeconds)));
            if (Math.Abs((target - videoPosition).TotalSeconds) < 0.05)
            {
                return;
            }

            SetVideoPosition(target);
            VideoSeekRequested?.Invoke(this, target);
        }
    }

    public double VideoDurationSeconds => Math.Max(0.01, videoDuration.TotalSeconds);

    public bool IsMuted
    {
        get => isMuted;
        set
        {
            if (SetProperty(ref isMuted, value))
            {
                OnPropertyChanged(nameof(MuteToolTip));
                OnPropertyChanged(nameof(IsSoundOn));
            }
        }
    }

    public string MuteToolTip => IsMuted ? Strings.Media_SoundOnTip : Strings.Media_MuteTip;

    /// <summary>The sound button's waves (muted: a cross instead).</summary>
    public bool IsSoundOn => !IsMuted;

    public bool IsVideoVolumeSliderVisible => !IsVideoFrameNarrow;

    /// <summary>0..1, as the player takes it.</summary>
    public double Volume
    {
        get => volume;
        set
        {
            if (SetProperty(ref volume, Math.Clamp(value, 0, 1)) && volume > 0 && IsMuted)
            {
                IsMuted = false;
            }
        }
    }

    public bool IsFullScreen
    {
        get => isFullScreen;
        set
        {
            if (SetProperty(ref isFullScreen, value))
            {
                OnPropertyChanged(nameof(FullScreenToolTip));
            }
        }
    }

    public string FullScreenToolTip => IsFullScreen ? Strings.Media_ExitFullScreenTip : Strings.Media_FullScreenTip;

    public string PlayPauseToolTip => IsPlaying ? Strings.Media_PauseTip : Strings.Media_PlayTip;

    /// <summary>Windows could not play the file (a codec it does not have): a message in the frame, not an empty one.</summary>
    public bool IsVideoFailed
    {
        get => isVideoFailed;
        private set
        {
            if (SetProperty(ref isVideoFailed, value))
            {
                RaiseVideoState();
            }
        }
    }

    public string VideoFailureTitle => VideoFormats.FailureTitle(Asset?.OriginalFilename);

    public string VideoFailureMessage => VideoFormats.FailureMessage(Asset?.OriginalFilename);

    /// <summary>T99: Windows' own "Open with" for a video it cannot play here; Pearl installs and suggests nothing.</summary>
    public RelayCommand OpenWithCommand => openWithCommand ??= new RelayCommand(() =>
    {
        if (Asset?.AbsoluteLibraryPath is { } path && File.Exists(path))
        {
            WindowsOpenWith.Show(path);
        }
    });

    private RelayCommand? openWithCommand;

    /// <summary>The video's frame, fitted to the window without stretching (a portrait video stays portrait).</summary>
    public double VideoFrameWidth => FitVideo().Width;

    public double VideoFrameHeight => FitVideo().Height;

    /// <summary>A narrow (portrait) frame keeps the sound button and folds the volume slider away.</summary>
    public bool IsVideoFrameNarrow => VideoFrameWidth < VideoNarrowWidth;

    /// <summary>The video's own size once Windows has opened it (upright, after the rotation in its track).</summary>
    public void SetVideoNaturalSize(double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        (videoNaturalWidth, videoNaturalHeight) = VideoRotationDegrees is 90 or 270 ? (height, width) : (width, height);
        RaiseVideoFrame();
    }

    /// <summary>The length Windows reports once the video is open (the catalog's until then).</summary>
    public void SetVideoDuration(TimeSpan duration)
    {
        if (duration > TimeSpan.Zero && duration != videoDuration)
        {
            videoDuration = duration;
            RaiseVideoClock();
        }
    }

    /// <summary>Where the player is (read while it plays).</summary>
    public void SetVideoPosition(TimeSpan position)
    {
        var clamped = position < TimeSpan.Zero ? TimeSpan.Zero : videoDuration > TimeSpan.Zero && position > videoDuration ? videoDuration : position;
        if (clamped != videoPosition)
        {
            videoPosition = clamped;
            RaiseVideoClock();
        }
    }

    /// <summary>Left / Right: 5 s back or on, inside the video.</summary>
    public void SeekVideoBy(TimeSpan delta)
    {
        if (!IsVideoMode)
        {
            return;
        }

        var target = videoPosition + delta;
        target = target < TimeSpan.Zero ? TimeSpan.Zero : videoDuration > TimeSpan.Zero && target > videoDuration ? videoDuration : target;
        SetVideoPosition(target);
        VideoSeekRequested?.Invoke(this, target);
        WakeVideoControls(DateTime.UtcNow);
    }

    /// <summary>The video played to its end: it rests on its last frame with Play shown; Play starts it over.</summary>
    public void VideoEnded()
    {
        if (IsVideoMode && IsPlaying)
        {
            IsPlaying = false;
        }
    }

    /// <summary>The mouse moved over the video: the controls come back (and hide again 2 s later while it plays).</summary>
    public void WakeVideoControls(DateTime nowUtc)
    {
        videoPointerMovedUtc = nowUtc;
        if (!areVideoControlsAwake)
        {
            areVideoControlsAwake = true;
            OnPropertyChanged(nameof(AreVideoControlsVisible));
        }
    }

    /// <summary>Called a few times a second: hides the controls once the mouse has rested 2 s while the video plays.</summary>
    public void UpdateVideoControlsIdle(DateTime nowUtc)
    {
        if (areVideoControlsAwake && IsPlaying && IsVideoMode && nowUtc - videoPointerMovedUtc >= VideoControlsIdleDelay)
        {
            areVideoControlsAwake = false;
            OnPropertyChanged(nameof(AreVideoControlsVisible));
        }
    }

    /// <summary>
    /// The video player's own keys (T56: the viewer's keys are the same for photos and videos): Space play/pause,
    /// Shift+Left/Right 5 s, M sound, F11 full screen, Esc out of full screen. False for every other key, which keeps its
    /// viewer meaning: Left/Right go to the previous/next item, F marks a favorite, Esc closes.
    /// </summary>
    public bool HandleVideoKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Escape && IsFullScreen)
        {
            IsFullScreen = false;
            return true;
        }

        if (!IsVideoMode)
        {
            return false;
        }

        switch (key, modifiers)
        {
            case (Key.Space, ModifierKeys.None):
                if (!IsVideoFailed)
                {
                    TogglePlayback();
                }

                return true;
            case (Key.Left, ModifierKeys.Shift):
                SeekVideoBy(-VideoSeekStep);
                return true;
            case (Key.Right, ModifierKeys.Shift):
                SeekVideoBy(VideoSeekStep);
                return true;
            case (Key.M, ModifierKeys.None):
                IsMuted = !IsMuted;
                WakeVideoControls(DateTime.UtcNow);
                return true;
            case (Key.F11, ModifierKeys.None):
                IsFullScreen = !IsFullScreen;
                return true;
            default:
                return false;
        }
    }

    public ICommand ToggleMuteCommand => toggleMuteCommand ??= new RelayCommand(() => IsMuted = !IsMuted);

    public ICommand ToggleFullScreenCommand => toggleFullScreenCommand ??= new RelayCommand(() => IsFullScreen = !IsFullScreen);

    private ICommand? toggleMuteCommand;
    private ICommand? toggleFullScreenCommand;

    /// <summary>
    /// Playing from the very end starts the video over; playing wakes the controls, so they show, then hide 2 s later.
    /// </summary>
    private void TogglePlayback()
    {
        if (IsLivePhotoMode)
        {
            PlayLiveMotion();
            return;
        }

        if (IsVideoMode && !IsPlaying && videoDuration > TimeSpan.Zero && videoPosition >= videoDuration - TimeSpan.FromMilliseconds(150))
        {
            SetVideoPosition(TimeSpan.Zero);
            VideoSeekRequested?.Invoke(this, TimeSpan.Zero);
        }

        IsPlaying = !IsPlaying;
        WakeVideoControls(DateTime.UtcNow);
    }

    /// <summary>A new item: the player starts over, paused on its first frame; full screen ends with a photo.</summary>
    private void ResetVideoState(ViewerAssetView? view)
    {
        videoPosition = TimeSpan.Zero;
        videoDuration = view?.DurationMs is > 0 ? TimeSpan.FromMilliseconds(view.DurationMs.Value) : TimeSpan.Zero;
        // Until Windows opens it, the frame takes the poster's shape (already upright); the catalog's size may be the
        // track's, before its rotation.
        (videoNaturalWidth, videoNaturalHeight) = (0, 0);
        areVideoControlsAwake = true;
        isVideoFailed = false;
        if (view?.ViewerMode != ViewerMode.Video)
        {
            IsFullScreen = false;
        }

        RaiseVideoState();
        RaiseVideoClock();
        RaiseVideoFrame();
    }

    private (double Width, double Height) FitVideo()
    {
        var (width, height) = (videoNaturalWidth, videoNaturalHeight);
        if (width <= 0 || height <= 0)
        {
            // Until Windows has opened it: the poster's size, else 16:9.
            (width, height) = imageNaturalWidth > 0 && imageNaturalHeight > 0 ? (imageNaturalWidth, imageNaturalHeight) : (16, 9);
        }

        if (viewportWidth <= 0 || viewportHeight <= 0)
        {
            return (width, height);
        }

        var scale = Math.Min(viewportWidth / width, viewportHeight / height);
        return (Math.Floor(width * scale), Math.Floor(height * scale));
    }

    private void RaiseVideoState()
    {
        foreach (var name in new[]
                 {
                     nameof(ShowVideoPoster), nameof(ShowVideoBigPlay), nameof(AreVideoControlsVisible), nameof(IsVideoFailed),
                     nameof(VideoFailureMessage), nameof(PlayPauseToolTip)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void RaiseVideoClock()
    {
        OnPropertyChanged(nameof(VideoPosition));
        OnPropertyChanged(nameof(VideoDuration));
        OnPropertyChanged(nameof(VideoPositionSeconds));
        OnPropertyChanged(nameof(VideoDurationSeconds));
        OnPropertyChanged(nameof(VideoTimeLabel));
    }

    private void RaiseVideoFrame()
    {
        OnPropertyChanged(nameof(VideoFrameWidth));
        OnPropertyChanged(nameof(VideoFrameHeight));
        OnPropertyChanged(nameof(IsVideoFrameNarrow));
        OnPropertyChanged(nameof(IsVideoVolumeSliderVisible));
    }
}
