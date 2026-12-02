using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// The quick viewer's video player, as the viewer's (T54, D21): a video opens on its first frame with a big Play in the
/// middle and does not play by itself; the controls lie over its bottom edge and go with the panel while it plays
/// (always shown while paused). Shift+← → move 5 s, M is the sound, Space plays and pauses. A Live Photo plays its
/// motion over the still with a click on LIVE or Space (<see cref="Motion"/>). Nothing here touches the files.
/// </summary>
public sealed partial class QuickViewViewModel
{
    /// <summary>Shift+← / Shift+→ on a video.</summary>
    public static readonly TimeSpan VideoSeekStep = TimeSpan.FromSeconds(5);

    /// <summary>Below this width the volume slider folds away (the sound button stays).</summary>
    public const double VideoNarrowWidth = 520;

    private TimeSpan videoPosition;
    private TimeSpan videoDuration;
    private bool isPlaying;
    private bool isMuted;
    private double volume = 0.8;
    private double videoNaturalWidth;
    private double videoNaturalHeight;
    private int motionRotationDegrees;
    private double videoViewportWidth;
    private double videoViewportHeight;

    /// <summary>The player is asked to move to a time (Shift+← →, the seek bar, Play at the end).</summary>
    public event EventHandler<TimeSpan>? VideoSeekRequested;

    /// <summary>The video plays (the window drives the player from this).</summary>
    public bool IsPlaying
    {
        get => isPlaying;
        private set
        {
            if (SetProperty(ref isPlaying, value))
            {
                RaiseVideoState();
            }
        }
    }

    /// <summary>The big round Play in the middle: while the video does not play.</summary>
    public bool ShowVideoBigPlay => IsVideo && !IsPlaying;

    /// <summary>Over the video: always while paused; while it plays, with the panel.</summary>
    public bool AreVideoControlsVisible => IsVideo && (!IsPlaying || IsChromeVisible);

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

    public bool IsSoundOn => !IsMuted;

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

    public string PlayPauseToolTip => IsPlaying ? Strings.Media_PauseTip : Strings.Media_PlayTip;

    /// <summary>The video's frame, fitted to the window without stretching (a portrait video stays portrait).</summary>
    public double VideoFrameWidth => FitVideo().Width;

    public double VideoFrameHeight => FitVideo().Height;

    public bool IsVideoVolumeSliderVisible => VideoFrameWidth >= VideoNarrowWidth;

    /// <summary>The room for the video: between the panel, the arrows and the thumbnails.</summary>
    public void SetVideoViewport(double width, double height)
    {
        (videoViewportWidth, videoViewportHeight) = (Math.Max(0, width), Math.Max(0, height));
        RaiseVideoFrame();
    }

    /// <summary>The video's own size once Windows has opened it (upright, after the turn in its track).</summary>
    public void SetVideoNaturalSize(double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        (videoNaturalWidth, videoNaturalHeight) = VideoRotationDegrees is 90 or 270 ? (height, width) : (width, height);
        RaiseVideoFrame();
    }

    /// <summary>The length Windows reports once the video is open.</summary>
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

    /// <summary>Shift+← / Shift+→: 5 s back or on, inside the video.</summary>
    public void SeekVideoBy(TimeSpan delta)
    {
        if (!IsVideo)
        {
            return;
        }

        var target = videoPosition + delta;
        target = target < TimeSpan.Zero ? TimeSpan.Zero : videoDuration > TimeSpan.Zero && target > videoDuration ? videoDuration : target;
        SetVideoPosition(target);
        VideoSeekRequested?.Invoke(this, target);
    }

    /// <summary>The video played to its end: it rests on its last frame with Play shown; Play starts it over.</summary>
    public void VideoEnded() => IsPlaying = false;

    private void TogglePlayback()
    {
        if (!IsVideo)
        {
            return;
        }

        if (!IsPlaying && videoDuration > TimeSpan.Zero && videoPosition >= videoDuration - TimeSpan.FromMilliseconds(150))
        {
            SetVideoPosition(TimeSpan.Zero);
            VideoSeekRequested?.Invoke(this, TimeSpan.Zero);
        }

        IsPlaying = !IsPlaying;
    }

    /// <summary>A new file: the player starts over, paused on its first frame.</summary>
    private void ResetVideoState()
    {
        videoPosition = TimeSpan.Zero;
        videoDuration = TimeSpan.Zero;
        (videoNaturalWidth, videoNaturalHeight) = (0, 0);
        isPlaying = false;
        RaiseVideoState();
        RaiseVideoClock();
        RaiseVideoFrame();
    }

    private (double Width, double Height) FitVideo()
    {
        var (width, height) = videoNaturalWidth > 0 && videoNaturalHeight > 0 ? (videoNaturalWidth, videoNaturalHeight) : (16d, 9d);
        var (viewportWidth, viewportHeight) = (videoViewportWidth, videoViewportHeight);
        if (viewportWidth <= 0 || viewportHeight <= 0)
        {
            return (width, height);
        }

        var scale = Math.Min(viewportWidth / width, viewportHeight / height);
        return (Math.Floor(width * scale), Math.Floor(height * scale));
    }

    private void RaiseVideoState()
    {
        foreach (var name in new[] { nameof(IsPlaying), nameof(ShowVideoBigPlay), nameof(AreVideoControlsVisible), nameof(PlayPauseToolTip) })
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
        OnPropertyChanged(nameof(IsVideoVolumeSliderVisible));
    }

    // Live Photo -------------------------------------------------------------------------------------------------------

    /// <summary>The Live Photo's motion: LIVE on the photo, its ring turning while the motion plays.</summary>
    public QuickViewMotion Motion { get; } = new();

    /// <summary>A still with its motion beside it: LIVE on the photo; a click on it or Space plays the motion.</summary>
    public bool IsLivePhoto => IsPhoto && MotionPath is not null;

    /// <summary>The turn stored in the motion's track header.</summary>
    public int MotionRotationDegrees
    {
        get => motionRotationDegrees;
        private set => SetProperty(ref motionRotationDegrees, value);
    }

    private void ToggleMotion()
    {
        if (!IsLivePhoto)
        {
            return;
        }

        if (!Motion.IsPlaying && !zoom.IsFit)
        {
            // The motion plays over the whole still.
            ZoomToFit();
        }

        Motion.IsPlaying = !Motion.IsPlaying;
    }

    /// <summary>The motion played to its end: the still again.</summary>
    public void MotionEnded() => Motion.IsPlaying = false;

    private void ResetMotion() => Motion.IsPlaying = false;

    private void ReadMotionRotation(QuickViewItem item)
    {
        MotionRotationDegrees = 0;
        if (item.MotionPath is not { } motion)
        {
            return;
        }

        var shownVersion = version;
        _ = ReadAsync();

        async Task ReadAsync()
        {
            var rotation = await Task.Run(() => PearlPhotos.Media.QuickTimeVideoRotation.ReadRotationDegrees(motion)).ConfigureAwait(true);
            if (shownVersion == version)
            {
                MotionRotationDegrees = rotation;
            }
        }
    }
}

/// <summary>A Live Photo's motion playing or not (the LIVE badge's ring binds to <see cref="IsPlaying"/>).</summary>
public sealed class QuickViewMotion : ObservableObject
{
    private bool isPlaying;

    public bool IsPlaying
    {
        get => isPlaying;
        set => SetProperty(ref isPlaying, value);
    }
}
