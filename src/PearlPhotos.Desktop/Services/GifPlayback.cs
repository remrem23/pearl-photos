using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearlPhotos.Media.Gif;

namespace PearlPhotos.Desktop;

/// <summary>
/// T103: an animated GIF on screen in the viewer or the quick viewer. Frames are drawn one at a time off the UI thread
/// (<see cref="GifCompositor"/>): the next one is ready while the current one shows, and goes on screen when its delay
/// is up. It plays as many times as the GIF says, then stays on its last frame. With Windows' animations off it shows
/// the first frame and waits for Play. Disposing stops the timer and lets go of the file and the pixels.
/// </summary>
public sealed class GifPlayback : ObservableObject, IDisposable
{
    private readonly GifFile file;
    private readonly GifCompositor compositor;
    private readonly object gate = new();
    private readonly DispatcherTimer timer;
    private readonly Int32Rect area;
    private Task<bool>? nextFrame;
    private DateTime shownAtUtc;
    private int shownIndex;
    private int playsDone;
    private bool isPlaying;
    private bool startOver;
    private bool disposed;

    private GifPlayback(GifFile file, GifCompositor compositor)
    {
        this.file = file;
        this.compositor = compositor;
        area = new Int32Rect(0, 0, file.Width, file.Height);
        Bitmap = new WriteableBitmap(file.Width, file.Height, 96, 96, PixelFormats.Bgra32, null);
        Bitmap.WritePixels(area, compositor.Canvas, file.Width * 4, 0);
        timer = new DispatcherTimer(DispatcherPriority.Render);
        timer.Tick += (_, _) => _ = OnTickAsync();
    }

    /// <summary>Windows' "Show animations" (Settings → Accessibility → Visual effects); tests replace it.</summary>
    internal static Func<bool> AnimationsOn { get; set; } = () => SystemParameters.ClientAreaAnimation;

    /// <summary>The picture on screen; its pixels change frame by frame.</summary>
    public WriteableBitmap Bitmap { get; }

    public int PixelWidth => file.Width;

    public int PixelHeight => file.Height;

    public int FrameCount => file.Frames.Count;

    /// <summary>The frame on screen.</summary>
    public int FrameIndex => shownIndex;

    /// <summary>How many times it has played to its end.</summary>
    public int PlaysDone => playsDone;

    public bool IsPlaying
    {
        get => isPlaying;
        private set => SetProperty(ref isPlaying, value);
    }

    /// <summary>
    /// Opens a GIF with more than one frame and shows its first; null for one frame, a GIF too large to animate, or a file
    /// that can't be read as a GIF (the usual still picture is shown then). Call on the UI thread.
    /// </summary>
    public static async Task<GifPlayback?> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        (GifFile File, GifCompositor Compositor)? opened;
        try
        {
            opened = await Task.Run<(GifFile, GifCompositor)?>(() =>
            {
                var gif = GifFile.Open(path, cancellationToken);
                try
                {
                    if (gif.Frames.Count < 2 || cancellationToken.IsCancellationRequested)
                    {
                        gif.Dispose();
                        return null;
                    }

                    var compositor = new GifCompositor(gif);
                    compositor.Render(0);
                    return (gif, compositor);
                }
                catch
                {
                    gif.Dispose();
                    throw;
                }
            }, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or OutOfMemoryException or OperationCanceledException)
        {
            return null;
        }

        if (opened is not { } value)
        {
            return null;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            value.File.Dispose();
            return null;
        }

        var playback = new GifPlayback(value.File, value.Compositor);
        if (AnimationsOn())
        {
            playback.Play();
        }

        return playback;
    }

    public void Play()
    {
        if (disposed || IsPlaying)
        {
            return;
        }

        if (file.PlayCount is { } plays && playsDone >= plays)
        {
            // Played to its end: Play starts it again from the first frame.
            playsDone = 0;
            startOver = true;
        }

        IsPlaying = true;
        shownAtUtc = DateTime.UtcNow;
        PrepareNext();
        Schedule();
    }

    public void Pause()
    {
        timer.Stop();
        IsPlaying = false;
    }

    public void Toggle()
    {
        if (IsPlaying)
        {
            Pause();
        }
        else
        {
            Play();
        }
    }

    /// <summary>
    /// The next frame on screen now (the timer calls it when the delay is up; tests call it directly). False when the
    /// animation has played as many times as it says (it stays on its last frame) or is closed.
    /// </summary>
    internal async Task<bool> ShowNextAsync()
    {
        if (disposed)
        {
            return false;
        }

        if (shownIndex == FrameCount - 1 && !startOver)
        {
            playsDone++;
            if (file.PlayCount is { } plays && playsDone >= plays)
            {
                Pause();
                return false;
            }
        }

        var next = nextFrame ?? PrepareNextTask();
        nextFrame = null;
        startOver = false;
        if (!await next.ConfigureAwait(true) || disposed)
        {
            return false;
        }

        shownIndex = compositor.FrameIndex;
        Bitmap.WritePixels(area, compositor.Canvas, file.Width * 4, 0);
        shownAtUtc = DateTime.UtcNow;
        OnPropertyChanged(nameof(FrameIndex));
        if (IsPlaying)
        {
            PrepareNext();
        }

        return true;
    }

    private async Task OnTickAsync()
    {
        timer.Stop();
        if (!IsPlaying)
        {
            return;
        }

        if (await ShowNextAsync().ConfigureAwait(true) && IsPlaying)
        {
            Schedule();
        }
    }

    /// <summary>The frame on screen stays its delay, counted from when it went on screen.</summary>
    private void Schedule()
    {
        if (disposed)
        {
            return;
        }

        var due = shownAtUtc + TimeSpan.FromMilliseconds(file.Frames[shownIndex].DelayMilliseconds);
        var wait = due - DateTime.UtcNow;
        timer.Interval = wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        timer.Start();
    }

    /// <summary>The next frame is drawn while this one shows (unless it is the last of the last play).</summary>
    private void PrepareNext()
    {
        if (nextFrame is null && (startOver || !(shownIndex == FrameCount - 1 && file.PlayCount is { } plays && playsDone + 1 >= plays)))
        {
            nextFrame = PrepareNextTask();
        }
    }

    private Task<bool> PrepareNextTask()
    {
        var next = shownIndex + 1 >= FrameCount ? 0 : shownIndex + 1;
        return Task.Run(() =>
        {
            lock (gate)
            {
                if (disposed)
                {
                    return false;
                }

                compositor.Render(next);
                return true;
            }
        });
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        timer.Stop();
        IsPlaying = false;
        lock (gate)
        {
            // A frame being drawn finishes first (a few milliseconds); then the file is let go.
            disposed = true;
            file.Dispose();
        }
    }
}
