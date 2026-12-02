using System.ComponentModel;
using System.IO;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

/// <summary>T103: an animated GIF plays in the viewer once its first frame is on screen; leaving it stops it.</summary>
public sealed partial class ViewerViewModel
{
    private GifPlayback? gif;
    private CancellationTokenSource? gifOpening;
    private ICommand? toggleGifCommand;

    /// <summary>The GIF playing on screen (null for anything else).</summary>
    public GifPlayback? Gif => gif;

    /// <summary>A GIF that isn't playing (Windows' animations off, or it played to its end): the big Play is on it.</summary>
    public bool IsGifPlayButtonVisible => gif is { IsPlaying: false } && ShowImage;

    public ICommand ToggleGifCommand => toggleGifCommand ??= new RelayCommand(() => gif?.Toggle(), () => gif is not null);

    internal static bool IsGif(string? path) => string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);

    /// <summary>The photo's first frame is on screen: a GIF with more frames starts playing in its place.</summary>
    private async Task StartGifAsync(string path, int version)
    {
        StopGif();
        var opening = gifOpening = new CancellationTokenSource();
        var playback = await GifPlayback.OpenAsync(path, opening.Token).ConfigureAwait(true);
        if (playback is null)
        {
            return;
        }

        if (version != loadVersion || opening.IsCancellationRequested || !string.Equals(DisplayImagePath, path, StringComparison.OrdinalIgnoreCase))
        {
            playback.Dispose();
            return;
        }

        gif = playback;
        gif.PropertyChanged += Gif_PropertyChanged;
        shownImage = new ViewerImage(playback.Bitmap, playback.PixelWidth, playback.PixelHeight, IsReduced: false);
        DisplayImageSource = playback.Bitmap;
        SetImageNaturalSize(playback.PixelWidth, playback.PixelHeight);
        RaiseGifState();
    }

    /// <summary>Leaving the GIF (another photo, the window closing): its timer stops and its file and frames are let go.</summary>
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
