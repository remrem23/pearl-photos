using System.IO;
using PearlPhotos.Core.Localization;
using System.Windows;
using System.Windows.Media;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// What lies over the photo (T57b, D21): the panel at the top, the arrows at the sides and the thumbnails at the bottom
/// come when the mouse moves and go <see cref="ChromeIdleDelay"/> after it rests, unless the pointer is on them, the
/// info card is open or a message is shown. Zoom: the wheel and + − towards a point, Fit and 100 % on a double-click,
/// dragging past Fit (<see cref="QuickViewZoom"/>). Full screen, and the info card (ⓘ).
/// </summary>
public sealed partial class QuickViewViewModel
{
    /// <summary>How long the panel, arrows and thumbnails stay after the mouse last moved.</summary>
    public static readonly TimeSpan ChromeIdleDelay = TimeSpan.FromSeconds(2);

    private readonly QuickViewZoom zoom = new();
    private double dpiScaleX = 1;
    private double dpiScaleY = 1;
    private bool isChromeVisible = true;
    private DateTime chromeWokenUtc = DateTime.UtcNow;
    private bool isInfoOpen;
    private bool isFullScreen;
    private string infoDetails = "";
    private string infoDate = "";

    /// <summary>The panel, the arrows and the thumbnails (and the pointer) are shown.</summary>
    public bool IsChromeVisible
    {
        get => isChromeVisible;
        private set
        {
            if (SetProperty(ref isChromeVisible, value))
            {
                OnPropertyChanged(nameof(AreVideoControlsVisible));
            }
        }
    }

    /// <summary>More than one file in the folder: the arrows and the thumbnails have something to show.</summary>
    public bool HasNeighbours => isFolderListed && items.Count > 1;

    /// <summary>The mouse moved (or pressed): the panel comes back, and goes again 2 s after it rests.</summary>
    public void WakeChrome(DateTime nowUtc)
    {
        chromeWokenUtc = nowUtc;
        IsChromeVisible = true;
    }

    /// <summary>Called a few times a second by the window: hides the panel once the mouse has rested 2 s off it.</summary>
    public void UpdateChromeIdle(DateTime nowUtc, bool isPointerOverChrome)
    {
        if (!IsChromeVisible)
        {
            return;
        }

        if (isPointerOverChrome || IsInfoOpen || HasError)
        {
            chromeWokenUtc = nowUtc;
            return;
        }

        if (nowUtc - chromeWokenUtc >= ChromeIdleDelay)
        {
            IsChromeVisible = false;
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

    public string FullScreenToolTip => IsFullScreen ? Strings.QuickView_ExitFullScreenTip : Strings.QuickView_FullScreenTip;

    // Zoom ------------------------------------------------------------------------------------------------------------

    /// <summary>Turns, scales and centres the photo (its top left corner at 0, 0 at 100 %) in the window.</summary>
    public Matrix PhotoTransform => zoom.Transform;

    /// <summary>The photo's size at 100 % in device-independent units, before its turn.</summary>
    public double PhotoWidth => zoom.PhotoWidth;

    public double PhotoHeight => zoom.PhotoHeight;

    /// <summary>Where the photo is in the window now.</summary>
    public Rect PhotoBounds => zoom.Bounds;

    /// <summary>"Fit", or "200%".</summary>
    public string ZoomLabel => zoom.Label;

    /// <summary>1 is 100 %.</summary>
    public double ZoomScale => zoom.Scale;

    public bool IsZoomFit => zoom.IsFit;

    /// <summary>Larger than the window: the mouse drags it.</summary>
    public bool IsZoomedBeyondFit => zoom.IsBeyondFit;

    /// <summary>LIVE sits 12 px into the photo's top left corner, below the panel and inside the window.</summary>
    public Thickness LiveBadgeMargin
    {
        get
        {
            var bounds = zoom.Bounds;
            return new Thickness(Math.Max(bounds.Left, 0) + 12, Math.Max(Math.Max(bounds.Top, 0) + 12, 68), 0, 0);
        }
    }

    /// <summary>The window's photo area, in device-independent units.</summary>
    public void SetViewport(double width, double height)
    {
        zoom.SetViewport(width, height);
        RaiseZoom();
    }

    /// <summary>The screen's scale: 100 % is one photo pixel to one screen pixel.</summary>
    public void SetDpiScale(double scaleX, double scaleY)
    {
        if (scaleX <= 0 || scaleY <= 0 || (Math.Abs(scaleX - dpiScaleX) < 1e-6 && Math.Abs(scaleY - dpiScaleY) < 1e-6))
        {
            return;
        }

        (dpiScaleX, dpiScaleY) = (scaleX, scaleY);
        ResetZoom();
    }

    /// <summary>Zooms by <paramref name="factor"/> towards <paramref name="at"/> (the window's centre without it).</summary>
    public void ZoomBy(double factor, Point? at = null)
    {
        if (!IsPhoto || ImageSource is null)
        {
            return;
        }

        zoom.ZoomBy(factor, at);
        AfterZoom();
    }

    /// <summary>The wheel zooms (D21), one notch a step of <see cref="QuickViewZoom.Step"/>; it never changes the file shown.</summary>
    public void ZoomByWheel(int delta, Point at) => ZoomBy(Math.Pow(QuickViewZoom.Step, delta / 120.0), at);

    public void ZoomToFit()
    {
        zoom.ToFit();
        AfterZoom();
    }

    /// <summary>Double-click: Fit and 100 % (at the pointer).</summary>
    public void ToggleFitActual(Point? at = null)
    {
        if (!IsPhoto || ImageSource is null)
        {
            return;
        }

        zoom.ToggleFitActual(at);
        AfterZoom();
    }

    /// <summary>Drags the photo while it is larger than the window.</summary>
    public void PanBy(double dx, double dy)
    {
        zoom.PanBy(dx, dy);
        RaiseZoom();
    }

    private void AfterZoom()
    {
        if (!zoom.IsFit)
        {
            Motion.IsPlaying = false;
        }

        RaiseZoom();
        EnsureFullResolution();
    }

    private void Turn(int degrees)
    {
        RotationDegrees = (RotationDegrees + degrees) % 360;
        Motion.IsPlaying = false;
        ResetZoom();
    }

    private void ResetZoom()
    {
        zoom.SetPhoto(ImagePixelWidth / dpiScaleX, ImagePixelHeight / dpiScaleY, RotationDegrees);
        RaiseZoom();
    }

    private void RaiseZoom()
    {
        foreach (var name in new[]
                 {
                     nameof(PhotoTransform), nameof(PhotoWidth), nameof(PhotoHeight), nameof(PhotoBounds), nameof(ZoomLabel),
                     nameof(ZoomScale), nameof(IsZoomFit), nameof(IsZoomedBeyondFit), nameof(LiveBadgeMargin)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    // Info (ⓘ) -------------------------------------------------------------------------------------------------------

    /// <summary>The small card with the file's name, size and date; the panel stays while it is open.</summary>
    public bool IsInfoOpen
    {
        get => isInfoOpen;
        set
        {
            if (value)
            {
                ReadInfo();
            }

            if (SetProperty(ref isInfoOpen, value))
            {
                WakeChrome(DateTime.UtcNow);
            }
        }
    }

    /// <summary>"4 032 × 3 024 · 2,4 MB".</summary>
    public string InfoDetails
    {
        get => infoDetails;
        private set => SetProperty(ref infoDetails, value);
    }

    /// <summary>"Changed 12 July 2024 · 18:41", "Changed today · 9:15".</summary>
    public string InfoDate
    {
        get => infoDate;
        private set => SetProperty(ref infoDate, value);
    }

    /// <summary>The folder the file is in.</summary>
    public string InfoFolder => Path.GetDirectoryName(Current?.Path ?? "") ?? "";

    private void ReadInfo()
    {
        OnPropertyChanged(nameof(InfoFolder));
        if (Current is not { } item)
        {
            InfoDetails = "";
            InfoDate = "";
            return;
        }

        var parts = new List<string>();
        if (IsPhoto && ImagePixelWidth > 0)
        {
            parts.Add($"{PearlFormat.Number((long)ImagePixelWidth)} × {PearlFormat.Number((long)ImagePixelHeight)}");
        }
        else if (IsVideo && VideoDuration > TimeSpan.Zero)
        {
            parts.Add(DesktopMetadataFormatter.FormatClock(VideoDuration));
        }

        try
        {
            // Read only: the file's size and the time it was last changed, as Explorer shows them.
            var info = new FileInfo(item.Path);
            parts.Add(DesktopMetadataFormatter.FormatFileSize(info.Length));
            InfoDate = PearlText.Format(Strings.QuickView_ChangedOn, DesktopMetadataFormatter.FormatDateInSentence(new DateTimeOffset(info.LastWriteTime), DateTimeOffset.Now));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            InfoDate = "";
        }

        InfoDetails = string.Join(" · ", parts);
    }
}
