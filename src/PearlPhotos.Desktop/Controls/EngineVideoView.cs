using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PearlPhotos.Media.Dvd;
using PearlPhotos.Media.Video;

namespace PearlPhotos.Desktop;

/// <summary>
/// T100: a video played by Windows' Media Foundation player (<see cref="MediaEnginePlayer"/>), shown through a D3DImage:
/// for what WPF's MediaElement cannot open: DVD movies (several VOBs as one), VOB and MPG (with Pearl's own MPEG-2
/// decoder, D28) and WEBM. It answers the calls the viewer makes of a MediaElement (play, pause, position, size, length,
/// sound) so the controls over it stay those of D21. Opens when <see cref="Path"/> is set, closes when it is cleared or the
/// element leaves the window.
/// </summary>
public sealed class EngineVideoView : Image
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(
        nameof(Path), typeof(string), typeof(EngineVideoView), new PropertyMetadata(null, (d, e) => ((EngineVideoView)d).OnPathChanged((string?)e.NewValue)));

    /// <summary>T100 stage C: a DVD movie (several VOBs played as one); takes the place of <see cref="Path"/>.</summary>
    public static readonly DependencyProperty MovieProperty = DependencyProperty.Register(
        nameof(Movie), typeof(DvdMovie), typeof(EngineVideoView), new PropertyMetadata(null, (d, e) => ((EngineVideoView)d).OnMovieChanged((DvdMovie?)e.NewValue)));

    public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(
        nameof(IsMuted), typeof(bool), typeof(EngineVideoView), new PropertyMetadata(false, (d, e) => ((EngineVideoView)d).ApplySound()));

    public static readonly DependencyProperty VolumeProperty = DependencyProperty.Register(
        nameof(Volume), typeof(double), typeof(EngineVideoView), new PropertyMetadata(0.8, (d, e) => ((EngineVideoView)d).ApplySound()));

    private readonly D3DImage surface = new();
    private MediaEnginePlayer? player;
    private bool rendering;
    private bool opened;

    public EngineVideoView()
    {
        Source = surface;
        Stretch = Stretch.Uniform;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        surface.IsFrontBufferAvailableChanged += Surface_IsFrontBufferAvailableChanged;
        Unloaded += (_, _) => Close();
        Loaded += (_, _) =>
        {
            if (player is null && Movie is { } movie)
            {
                OnMovieChanged(movie);
            }
            else if (player is null && Path is { } path)
            {
                OnPathChanged(path);
            }
        };
    }

    /// <summary>The video opened: its size on screen and its length are known.</summary>
    public event EventHandler? MediaOpened;

    public event EventHandler? MediaEnded;

    /// <summary>The video could not be opened or played; the text is for the log.</summary>
    public event EventHandler<string>? MediaFailed;

    /// <summary>A video file, or a DVD movie's first VOB (see <see cref="OpenMovie"/> for a movie of several parts).</summary>
    public string? Path
    {
        get => (string?)GetValue(PathProperty);
        set => SetValue(PathProperty, value);
    }

    public DvdMovie? Movie
    {
        get => (DvdMovie?)GetValue(MovieProperty);
        set => SetValue(MovieProperty, value);
    }

    public bool IsMuted
    {
        get => (bool)GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    public double Volume
    {
        get => (double)GetValue(VolumeProperty);
        set => SetValue(VolumeProperty, value);
    }

    /// <summary>The size on screen, its pixel proportions applied (0 until opened).</summary>
    public int NaturalVideoWidth { get; private set; }

    public int NaturalVideoHeight { get; private set; }

    public TimeSpan? NaturalDuration => player is { Duration: > 0 } p ? TimeSpan.FromSeconds(p.Duration) : null;

    public TimeSpan Position
    {
        get => player is null ? TimeSpan.Zero : TimeSpan.FromSeconds(player.Position);
        set
        {
            if (player is not null)
            {
                player.Position = value.TotalSeconds;
            }
        }
    }

    public void Play() => Run(p => p.Play());

    public void Pause() => Run(p => p.Pause());

    /// <summary>A DVD movie: its VOB parts played as one video, the slider across the whole movie.</summary>
    public void OpenMovie(DvdMovie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);
        if (Start() is { } started)
        {
            Run(_ => started.OpenStream(new DvdMovieStream(movie), "movie.vob"));
        }
    }

    public void Close()
    {
        StopRendering();
        opened = false;
        NaturalVideoWidth = NaturalVideoHeight = 0;
        if (player is not null)
        {
            player.EventRaised -= Player_EventRaised;
            player.Dispose();
            player = null;
        }

        surface.Lock();
        surface.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
        surface.Unlock();
    }

    private void OnMovieChanged(DvdMovie? movie)
    {
        Close();
        if (movie is null)
        {
            if (Path is { } path)
            {
                OnPathChanged(path);
            }

            return;
        }

        if (IsLoaded)
        {
            OpenMovie(movie);
        }
    }

    private void OnPathChanged(string? path)
    {
        if (Movie is not null)
        {
            return; // the movie plays; a path that came with it is its first part
        }

        Close();
        if (string.IsNullOrEmpty(path) || !IsLoaded)
        {
            return;
        }

        if (Start() is { } started)
        {
            Run(_ => started.OpenFile(path));
        }
    }

    private MediaEnginePlayer? Start()
    {
        Close();
        player = MediaEnginePlayer.TryCreate(out var error);
        if (player is null)
        {
            MediaFailed?.Invoke(this, error ?? "Media Foundation is not available.");
            return null;
        }

        player.EventRaised += Player_EventRaised;
        ApplySound();
        StartRendering();
        return player;
    }

    private void Run(Action<MediaEnginePlayer> action)
    {
        if (player is null)
        {
            return;
        }

        try
        {
            action(player);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            MediaFailed?.Invoke(this, ex.Message);
        }
    }

    private void ApplySound()
    {
        if (player is not null)
        {
            player.Muted = IsMuted;
            player.Volume = Volume;
        }
    }

    private void Player_EventRaised(MediaEngineEvent value)
    {
        // From Media Foundation's threads: handled on the window's.
        Dispatcher.BeginInvoke(() =>
        {
            if (player is null)
            {
                return;
            }

            switch (value)
            {
                case MediaEngineEvent.Ended:
                    MediaEnded?.Invoke(this, EventArgs.Empty);
                    break;
                case MediaEngineEvent.Failed:
                    MediaFailed?.Invoke(this, player.ErrorText ?? "The video could not be played.");
                    break;
            }
        });
    }

    private void StartRendering()
    {
        if (!rendering)
        {
            rendering = true;
            CompositionTarget.Rendering += CompositionTarget_Rendering;
        }
    }

    private void StopRendering()
    {
        if (rendering)
        {
            rendering = false;
            CompositionTarget.Rendering -= CompositionTarget_Rendering;
        }
    }

    /// <summary>Once a screen refresh: the frame due now, if it is a new one, drawn into the shared surface.</summary>
    private void CompositionTarget_Rendering(object? sender, EventArgs e)
    {
        if (player is null || !surface.IsFrontBufferAvailable)
        {
            return;
        }

        surface.Lock();
        try
        {
            if (!player.RenderFrame(out var surfaceChanged))
            {
                return;
            }

            var (width, height) = player.DisplaySize;
            if (surfaceChanged)
            {
                surface.SetBackBuffer(D3DResourceType.IDirect3DSurface9, player.Surface);
            }

            surface.AddDirtyRect(new Int32Rect(0, 0, width, height));
            if (!opened || width != NaturalVideoWidth || height != NaturalVideoHeight)
            {
                opened = true;
                NaturalVideoWidth = width;
                NaturalVideoHeight = height;
                MediaOpened?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            MediaFailed?.Invoke(this, ex.Message);
            StopRendering();
        }
        finally
        {
            surface.Unlock();
        }
    }

    /// <summary>The screen's device was lost (a locked session, a driver change): the surface is given again when back.</summary>
    private void Surface_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (surface.IsFrontBufferAvailable && player is { Surface: var pointer } && pointer != IntPtr.Zero)
        {
            surface.Lock();
            surface.SetBackBuffer(D3DResourceType.IDirect3DSurface9, pointer);
            surface.Unlock();
        }
    }
}
