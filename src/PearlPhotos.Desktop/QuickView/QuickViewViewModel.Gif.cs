using System.ComponentModel;
using System.IO;
using System.Windows.Input;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>T103: an animated GIF plays in the quick viewer once its first frame is on screen; leaving it stops it.</summary>
public sealed partial class QuickViewViewModel
{
    private GifPlayback? gif;
    private CancellationTokenSource? gifOpening;
    private ICommand? toggleGifCommand;

    /// <summary>The GIF playing on screen (null for anything else).</summary>
    public GifPlayback? Gif => gif;

    /// <summary>A GIF that isn't playing (Windows' animations off, or it played to its end): the big Play is on it.</summary>
    public bool IsGifPlayButtonVisible => gif is { IsPlaying: false } && IsPhoto && ImageSource is not null;

    public ICommand ToggleGifCommand => toggleGifCommand ??= new RelayCommand(() => gif?.Toggle(), () => gif is not null);

    private static bool IsGif(string path) => string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);

    private async Task StartGifAsync(string path, int shownVersion)
    {
        StopGif();
        var opening = gifOpening = new CancellationTokenSource();
        var playback = await GifPlayback.OpenAsync(path, opening.Token).ConfigureAwait(true);
        if (playback is null)
        {
            return;
        }

        if (shownVersion != version || opening.IsCancellationRequested)
        {
            playback.Dispose();
            return;
        }

        gif = playback;
        gif.PropertyChanged += Gif_PropertyChanged;
        // The GIF's own size: zoom and 100 % work on it as on a photo decoded whole.
        currentPicture = new QuickViewPicture(new ViewerImage(playback.Bitmap, playback.PixelWidth, playback.PixelHeight, IsReduced: false), playback.PixelWidth, playback.PixelHeight);
        IsFullResolution = true;
        ImageSource = playback.Bitmap;
        RaiseGifState();
    }

    /// <summary>Leaving the GIF (another file, the window closing): its timer stops and its file and frames are let go.</summary>
    public void StopGif()
    {
        gifOpening?.Cancel();
        gifOpening = null;
        if (gif is null)
        {
            return;
        }

        gif.PropertyChanged -= Gif_PropertyChanged;
        gif.Dispose();
        gif = null;
        RaiseGifState();
    }

    private void Gif_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GifPlayback.IsPlaying))
        {
            OnPropertyChanged(nameof(IsGifPlayButtonVisible));
        }
    }

    private void RaiseGifState()
    {
        OnPropertyChanged(nameof(Gif));
        OnPropertyChanged(nameof(IsGifPlayButtonVisible));
        (toggleGifCommand as RelayCommand)?.RaiseCanExecuteChanged();
        CommandManager.InvalidateRequerySuggested();
    }
}
