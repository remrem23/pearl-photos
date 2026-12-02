using System.Windows;
using PearlPhotos.Core.Localization;
using System.Windows.Media;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// The quick viewer's zoom and pan (T57b, D21): Fit shows the whole photo, never larger than 100 % (one photo pixel to
/// one screen pixel); the wheel and + / − zoom towards a point that stays under the pointer; past Fit the photo is
/// dragged, and never so far that an edge comes away from the window's edge. All in device-independent units; the
/// photo's turn (on screen only) is part of it. Pure arithmetic: the window applies <see cref="Transform"/>.
/// </summary>
public sealed class QuickViewZoom
{
    /// <summary>One wheel notch, one + or −.</summary>
    public const double Step = 1.25;

    /// <summary>The closest the zoom goes: 800 %.</summary>
    public const double MaxScale = 8.0;

    private double viewportWidth;
    private double viewportHeight;
    private double photoWidth;
    private double photoHeight;
    private int rotation;
    private double scale = 1;
    private double offsetX;
    private double offsetY;

    /// <summary>True while the photo follows the window's size at Fit.</summary>
    public bool IsFit { get; private set; } = true;

    /// <summary>1 is 100 %.</summary>
    public double Scale => IsFit ? FitScale : scale;

    public double OffsetX => IsFit ? 0 : offsetX;

    public double OffsetY => IsFit ? 0 : offsetY;

    /// <summary>The whole photo in the window, never above 100 %.</summary>
    public double FitScale
    {
        get
        {
            var (width, height) = TurnedSize;
            if (width <= 0 || height <= 0 || viewportWidth <= 0 || viewportHeight <= 0)
            {
                return 1;
            }

            return Math.Min(1, Math.Min(viewportWidth / width, viewportHeight / height));
        }
    }

    /// <summary>Zoomed in past Fit: the photo is larger than the window and can be dragged.</summary>
    public bool IsBeyondFit => !IsFit && scale > FitScale + 1e-6;

    /// <summary>"Fit", or "200%".</summary>
    public string Label => IsFit ? Strings.QuickView_Fit : $"{Math.Round(scale * 100, MidpointRounding.AwayFromZero):0}%";

    /// <summary>The window's photo area.</summary>
    public double ViewportWidth => viewportWidth;

    public double ViewportHeight => viewportHeight;

    /// <summary>The photo's size at 100 % before its turn.</summary>
    public double PhotoWidth => photoWidth;

    public double PhotoHeight => photoHeight;

    private (double Width, double Height) TurnedSize => rotation is 90 or 270 ? (photoHeight, photoWidth) : (photoWidth, photoHeight);

    /// <summary>
    /// Places a photo of <paramref name="width"/> × <paramref name="height"/> (at 100 %) at the window's centre: the
    /// photo's top left corner is (0, 0) before this transform, which turns, scales and centres it.
    /// </summary>
    public Matrix Transform
    {
        get
        {
            var matrix = Matrix.Identity;
            matrix.Translate(-photoWidth / 2, -photoHeight / 2);
            matrix.Rotate(rotation);
            var current = Scale;
            matrix.Scale(current, current);
            matrix.Translate(viewportWidth / 2 + OffsetX, viewportHeight / 2 + OffsetY);
            return matrix;
        }
    }

    /// <summary>Where the photo is in the window now (after its turn and zoom).</summary>
    public Rect Bounds
    {
        get
        {
            var (width, height) = TurnedSize;
            var current = Scale;
            var shownWidth = width * current;
            var shownHeight = height * current;
            return new Rect(viewportWidth / 2 + OffsetX - shownWidth / 2, viewportHeight / 2 + OffsetY - shownHeight / 2, shownWidth, shownHeight);
        }
    }

    public void SetViewport(double width, double height)
    {
        viewportWidth = Math.Max(0, width);
        viewportHeight = Math.Max(0, height);
        if (!IsFit && scale <= FitScale + 1e-6)
        {
            ToFit();
            return;
        }

        Clamp();
    }

    /// <summary>A new photo, or the same one turned: back to Fit.</summary>
    public void SetPhoto(double width, double height, int rotationDegrees)
    {
        photoWidth = Math.Max(0, width);
        photoHeight = Math.Max(0, height);
        rotation = ((rotationDegrees % 360) + 360) % 360;
        ToFit();
    }

    public void ToFit()
    {
        IsFit = true;
        scale = FitScale;
        offsetX = 0;
        offsetY = 0;
    }

    /// <summary>Zooms by <paramref name="factor"/> keeping <paramref name="point"/> (window coordinates) where it is; the window's centre without one.</summary>
    public void ZoomBy(double factor, Point? point = null) => ZoomTo(Scale * factor, point);

    /// <summary>Zooms to <paramref name="target"/> (1 is 100 %), from Fit up to 800 %; at or below Fit it is Fit.</summary>
    public void ZoomTo(double target, Point? point = null)
    {
        var fit = FitScale;
        var before = Scale;
        target = Math.Min(Math.Max(MaxScale, fit), target);
        if (target <= fit + 1e-6)
        {
            ToFit();
            return;
        }

        var anchor = point ?? new Point(viewportWidth / 2, viewportHeight / 2);
        // The photo point under the anchor stays under it: offset' = anchor - centre - (anchor - centre - offset) * s'/s.
        var centreX = viewportWidth / 2;
        var centreY = viewportHeight / 2;
        var ratio = target / before;
        var newOffsetX = anchor.X - centreX - (anchor.X - centreX - OffsetX) * ratio;
        var newOffsetY = anchor.Y - centreY - (anchor.Y - centreY - OffsetY) * ratio;
        IsFit = false;
        scale = target;
        offsetX = newOffsetX;
        offsetY = newOffsetY;
        Clamp();
    }

    /// <summary>Double-click: Fit becomes 100 % at the point, anything else goes back to Fit.</summary>
    public void ToggleFitActual(Point? point = null)
    {
        if (IsFit && FitScale < 1 - 1e-6)
        {
            ZoomTo(1, point);
        }
        else
        {
            ToFit();
        }
    }

    /// <summary>Drags the photo by (<paramref name="dx"/>, <paramref name="dy"/>) while it is larger than the window.</summary>
    public void PanBy(double dx, double dy)
    {
        if (!IsBeyondFit)
        {
            return;
        }

        offsetX += dx;
        offsetY += dy;
        Clamp();
    }

    /// <summary>A photo smaller than the window on a side stays centred on it; a larger one never shows a gap at an edge.</summary>
    private void Clamp()
    {
        if (IsFit)
        {
            return;
        }

        var (width, height) = TurnedSize;
        var slackX = Math.Max(0, (width * scale - viewportWidth) / 2);
        var slackY = Math.Max(0, (height * scale - viewportHeight) / 2);
        offsetX = Math.Clamp(offsetX, -slackX, slackX);
        offsetY = Math.Clamp(offsetY, -slackY, slackY);
    }
}
