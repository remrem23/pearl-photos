using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

/// <summary>
/// A path on one line that loses its middle to fit the width it is given (T185): "G:\PearlPhotos\…\Pearl Library", so the
/// drive and the last folder both stay (<see cref="TextFit.ShortenPath"/>). The whole path is the tooltip when it was cut.
/// </summary>
public sealed class PathText : Decorator
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(
        nameof(Path), typeof(string), typeof(PathText), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize), typeof(double), typeof(PathText), new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FontFamilyProperty = DependencyProperty.Register(
        nameof(FontFamily), typeof(FontFamily), typeof(PathText), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(PathText), new FrameworkPropertyMetadata(null, (sender, e) => ((PathText)sender).ApplyForeground()));

    private readonly TextBlock text = new() { TextWrapping = TextWrapping.NoWrap };

    public PathText()
    {
        Child = text;
    }

    public string? Path
    {
        get => (string?)GetValue(PathProperty);
        set => SetValue(PathProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontFamily FontFamily
    {
        get => (FontFamily)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public Brush? Foreground
    {
        get => (Brush?)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>The colour given (a theme brush); without one, the text keeps the app's text style.</summary>
    private void ApplyForeground()
    {
        if (Foreground is { } brush)
        {
            text.Foreground = brush;
        }
        else
        {
            text.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    /// <summary>The path as shown: whole, or shortened in the middle.</summary>
    public string Text => text.Text;

    protected override Size MeasureOverride(Size constraint)
    {
        text.FontSize = FontSize;
        text.FontFamily = FontFamily;
        Fit(constraint.Width);
        text.Measure(new Size(double.PositiveInfinity, constraint.Height));
        return new Size(Math.Min(text.DesiredSize.Width, constraint.Width), text.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        text.Arrange(new Rect(arrangeSize));
        return arrangeSize;
    }

    private void Fit(double width)
    {
        var path = Path ?? "";
        if (path.Length == 0 || double.IsInfinity(width) || Fits(path, width))
        {
            text.Text = path;
            ToolTip = null;
            return;
        }

        // The longest shortening that fits: fewer characters always fit in no more room.
        int low = 1, high = TextFit.Length(path) - 1;
        var best = TextFit.ShortenPath(path, 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var candidate = TextFit.ShortenPath(path, middle);
            if (Fits(candidate, width))
            {
                best = candidate;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        text.Text = best;
        ToolTip = path;
    }

    private bool Fits(string value, double width)
    {
        var formatted = new FormattedText(
            value,
            CultureInfo.CurrentUICulture,
            FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
            text.FontSize,
            text.Foreground,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace <= width;
    }
}
