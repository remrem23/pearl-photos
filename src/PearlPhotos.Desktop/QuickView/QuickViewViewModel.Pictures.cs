namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// The quick viewer's pictures (T57b, D21): the photo before and after the one on screen are decoded ahead, so ← →
/// shows them at once; at most <see cref="KeptDecodes"/> screen-size decodes are held, in memory only. A photo zoomed
/// past Fit gets its full decode in the background, once, in place of the screen-size one.
/// </summary>
public sealed partial class QuickViewViewModel
{
    /// <summary>The screen-size decodes held at once: the one on screen, its two neighbours, one more of the way back.</summary>
    public const int KeptDecodes = 4;

    private readonly Dictionary<string, Task<QuickViewPicture>> decodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> decodeOrder = [];
    private int decodeCount;
    private QuickViewPicture? currentPicture;
    private string? fullDecodePath;
    private bool isFullResolution;

    /// <summary>How many screen-size decodes were started (tests: a step to a neighbour decoded ahead starts none).</summary>
    public int DecodeCount => decodeCount;

    /// <summary>The paths decoded or being decoded now (tests: never more than <see cref="KeptDecodes"/>).</summary>
    public IReadOnlyCollection<string> HeldDecodes => decodeOrder;

    /// <summary>The photo at <paramref name="path"/> is decoded ahead and ready to show (tests).</summary>
    internal bool IsDecodedAhead(string path) => decodes.TryGetValue(path, out var decode) && decode.IsCompletedSuccessfully;

    /// <summary>The photo on screen is its full decode (after a zoom past Fit), not the screen-size one.</summary>
    public bool IsFullResolution
    {
        get => isFullResolution;
        private set => SetProperty(ref isFullResolution, value);
    }

    private Task<QuickViewPicture> Decode(string path)
    {
        if (decodes.TryGetValue(path, out var known))
        {
            decodeOrder.Remove(path);
            decodeOrder.Add(path);
            return known;
        }

        decodeCount++;
        Task<QuickViewPicture> decode;
        if (StartedDecode is { } early && string.Equals(early.Path, path, StringComparison.OrdinalIgnoreCase))
        {
            // The first photo has been decoding since the process started (QuickViewHost.StartDecoding).
            decode = early.Decode.ContinueWith(task => QuickViewImageLoader.Measure(path, task.GetAwaiter().GetResult()), TaskScheduler.Default);
        }
        else
        {
            var limit = DisplayPixelLimit;
            decode = Task.Run(() => QuickViewImageLoader.LoadPicture(path, limit));
        }

        StartedDecode = null;
        // A failure is reported when the photo is shown; never as an unobserved task.
        _ = decode.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        decodes[path] = decode;
        decodeOrder.Add(path);
        TrimDecodes();
        return decode;
    }

    private void Forget(string path)
    {
        decodes.Remove(path);
        decodeOrder.Remove(path);
    }

    /// <summary>The photo after and before this one (the way the user is going first), decoded while they look at this one.</summary>
    private void PreloadNeighbours()
    {
        foreach (var offset in lastStep >= 0 ? new[] { 1, -1 } : [-1, 1])
        {
            var neighbour = index + offset;
            if (neighbour >= 0 && neighbour < items.Count && items[neighbour].Kind == QuickViewKind.Photo)
            {
                Decode(items[neighbour].Path);
            }
        }
    }

    /// <summary>Drops the decodes held longest, never the one on screen or its neighbours.</summary>
    private void TrimDecodes()
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var offset = -1; offset <= 1; offset++)
        {
            var position = index + offset;
            if (position >= 0 && position < items.Count)
            {
                keep.Add(items[position].Path);
            }
        }

        for (var position = 0; decodeOrder.Count > KeptDecodes && position < decodeOrder.Count;)
        {
            var path = decodeOrder[position];
            if (keep.Contains(path))
            {
                position++;
                continue;
            }

            Forget(path);
        }
    }

    private void ShowPicture(QuickViewPicture picture)
    {
        currentPicture = picture;
        fullDecodePath = null;
        IsFullResolution = !picture.IsReduced;
        ImagePixelWidth = picture.PixelWidth;
        ImagePixelHeight = picture.PixelHeight;
        ImageSource = picture.Decoded.Image;
        ResetZoom();
    }

    /// <summary>Zoomed past Fit on a screen-size decode: the full photo is decoded in the background and takes its place.</summary>
    private void EnsureFullResolution()
    {
        if (currentPicture is not { IsReduced: true } || zoom.IsFit || Current is not { } item || fullDecodePath is not null)
        {
            return;
        }

        var path = fullDecodePath = item.Path;
        var shownVersion = version;
        _ = LoadFullAsync();

        async Task LoadFullAsync()
        {
            ViewerImage full;
            try
            {
                full = await Task.Run(() => QuickViewImageLoader.Load(path, 0)).ConfigureAwait(true);
            }
            catch (Exception ex) when (IsDecodeFailure(ex) || ex is OutOfMemoryException)
            {
                // The screen-size picture stays; it is only less sharp close up.
                return;
            }

            if (shownVersion == version && string.Equals(Current?.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                ImageSource = full.Image;
                IsFullResolution = true;
            }
        }
    }
}
