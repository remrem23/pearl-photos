using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

public enum PearlIconVariant
{
    /// <summary>Lines: navigation, toolbars, the details panel, lists.</summary>
    Regular,

    /// <summary>Solid: the active navigation item and the favorite heart.</summary>
    Fill,

    /// <summary>Lines over a low-opacity accent layer: large icons of empty states and hero cards.</summary>
    Duotone
}

/// <summary>
/// One icon of Pearl's icon set (Phosphor Icons, see <see cref="PearlIconKind"/>). The only way the app draws an
/// icon: <c>&lt;desktop:PearlIcon Kind="Trash" /&gt;</c>.
/// </summary>
/// <remarks>
/// <para>The colour is <see cref="Foreground"/>, inherited like text, so hover, active and disabled colours come from
/// the button that holds the icon. The duotone layer uses <see cref="DuotoneBrush"/> (the theme's
/// <c>PearlIconDuotoneBrush</c> when not set).</para>
/// <para>Sizes are 16, 20 and 24 px for the interface and 32 or 40 px for empty states. Each size has its own geometry,
/// converted ahead of time to that size and snapped to the pixel grid (tools/icons): nothing is scaled at run time (no
/// LayoutTransform, no Viewbox), and the element always occupies exactly Size x Size with layout rounding, so the
/// lines stay on the pixels they were snapped to.</para>
/// <para>The element draws its frozen, shared geometries directly in <see cref="OnRender"/> (no template, no child
/// elements), so it is cheap enough for every tile of the virtualized photo grid.</para>
/// </remarks>
public sealed class PearlIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind),
        typeof(PearlIconKind),
        typeof(PearlIcon),
        new FrameworkPropertyMetadata(PearlIconKind.Info, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant),
        typeof(PearlIconVariant),
        typeof(PearlIcon),
        new FrameworkPropertyMetadata(PearlIconVariant.Regular, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size),
        typeof(double),
        typeof(PearlIcon),
        new FrameworkPropertyMetadata(20d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender),
        IsSupportedSize);

    /// <summary>The icon colour: inherited from the parent like text colour (<see cref="TextElement.ForegroundProperty"/>).</summary>
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(PearlIcon),
        new FrameworkPropertyMetadata(
            SystemColors.ControlTextBrush,
            FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DuotoneBrushProperty = DependencyProperty.Register(
        nameof(DuotoneBrush),
        typeof(Brush),
        typeof(PearlIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>The sizes an icon can have (px): 16, 20 and 24 for the interface, 32 and 40 for empty states.</summary>
    public static IReadOnlyList<int> SupportedSizes { get; } = [16, 20, 24, 32, 40];

    private Pen? pen;

    public PearlIcon()
    {
        // Whole-pixel position, so the snapped lines land on pixels (the window rounds layout too; this keeps it
        // true inside hosts that do not).
        UseLayoutRounding = true;
    }

    public PearlIconKind Kind
    {
        get => (PearlIconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public PearlIconVariant Variant
    {
        get => (PearlIconVariant)GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    /// <summary>Width and height in pixels: 16, 20 (default) or 24; 32 or 40 for empty states.</summary>
    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public Brush? Foreground
    {
        get => (Brush?)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>The colour of the Duotone layer; the theme's <c>PearlIconDuotoneBrush</c> when not set.</summary>
    public Brush? DuotoneBrush
    {
        get => (Brush?)GetValue(DuotoneBrushProperty);
        set => SetValue(DuotoneBrushProperty, value);
    }

    /// <summary>
    /// After a theme change (T14b): icons that take their duotone tint from the theme draw again (their colours follow
    /// by themselves through DynamicResource; the tint is looked up when the icon draws).
    /// </summary>
    public static void RefreshThemedLookups(DependencyObject root)
    {
        if (root is PearlIcon { DuotoneBrush: null } icon)
        {
            icon.InvalidateVisual();
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            RefreshThemedLookups(VisualTreeHelper.GetChild(root, index));
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    protected override Size ArrangeOverride(Size finalSize) => new(Size, Size);

    protected override void OnRender(DrawingContext drawingContext)
    {
        var parts = PearlIconGeometries.Get(Kind, Variant, (int)Size);
        var brush = Foreground;
        if (parts is null || brush is null)
        {
            return;
        }

        // The element is always Size x Size (a larger slot centres it, as for any element that cannot stretch).
        if (parts.Tint is not null)
        {
            var tint = DuotoneBrush ?? TryFindResource("PearlIconDuotoneBrush") as Brush;
            if (tint is not null)
            {
                drawingContext.DrawGeometry(tint, null, parts.Tint);
            }
        }

        if (parts.Fill is not null)
        {
            drawingContext.DrawGeometry(brush, null, parts.Fill);
        }

        if (parts.Stroke is not null)
        {
            drawingContext.DrawGeometry(null, GetPen(brush, parts.StrokeThickness), parts.Stroke);
        }
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty)
        {
            pen = null;
        }
    }

    private Pen GetPen(Brush brush, double thickness)
    {
        if (pen is not null && ReferenceEquals(pen.Brush, brush) && pen.Thickness == thickness)
        {
            return pen;
        }

        pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        if (pen.CanFreeze)
        {
            pen.Freeze();
        }

        return pen;
    }

    // A pattern, not SupportedSizes: this runs while the static fields are still being initialised.
    private static bool IsSupportedSize(object value) => value is 16d or 20d or 24d or 32d or 40d;
}

/// <summary>The layers of one icon at one size: drawn as Tint, then Fill, then Stroke.</summary>
public sealed record PearlIconParts(Geometry? Stroke, Geometry? Fill, Geometry? Tint, double StrokeThickness);

/// <summary>
/// The converted Phosphor geometries (Themes/PearlIconGeometries.xaml, generated by tools/icons), loaded once and
/// shared by every icon. A missing variant falls back to Regular, a missing size to the nearest generated size.
/// </summary>
public static class PearlIconGeometries
{
    private static readonly Lazy<Dictionary<(PearlIconKind Kind, PearlIconVariant Variant, int Size), PearlIconParts>> Icons = new(Load);

    public static PearlIconParts? Get(PearlIconKind kind, PearlIconVariant variant, int size)
    {
        var icons = Icons.Value;
        if (icons.TryGetValue((kind, variant, size), out var parts)
            || (variant != PearlIconVariant.Regular && icons.TryGetValue((kind, PearlIconVariant.Regular, size), out parts)))
        {
            return parts;
        }

        return null;
    }

    /// <summary>Whether the icon exists at that variant and size exactly (no fallback).</summary>
    public static bool Has(PearlIconKind kind, PearlIconVariant variant, int size) => Icons.Value.ContainsKey((kind, variant, size));

    public static IReadOnlyCollection<(PearlIconKind Kind, PearlIconVariant Variant, int Size)> All => Icons.Value.Keys;

    private static Dictionary<(PearlIconKind, PearlIconVariant, int), PearlIconParts> Load()
    {
        var dictionary = (ResourceDictionary)Application.LoadComponent(
            new Uri("/PearlPhotos.Desktop;component/Themes/PearlIconGeometries.xaml", UriKind.Relative));
        var layers = new Dictionary<(PearlIconKind, PearlIconVariant, int), (Geometry? Stroke, Geometry? Fill, Geometry? Tint)>();
        foreach (var key in dictionary.Keys.OfType<string>())
        {
            // Kind.Variant.Size.Layer
            var parts = key.Split('.');
            if (parts.Length != 4
                || !Enum.TryParse<PearlIconKind>(parts[0], out var kind)
                || !Enum.TryParse<PearlIconVariant>(parts[1], out var variant)
                || !int.TryParse(parts[2], out var size)
                || dictionary[key] is not Geometry geometry)
            {
                continue;
            }

            if (geometry.CanFreeze)
            {
                geometry.Freeze();
            }

            layers.TryGetValue((kind, variant, size), out var entry);
            entry = parts[3] switch
            {
                "Stroke" => entry with { Stroke = geometry },
                "Fill" => entry with { Fill = geometry },
                "Tint" => entry with { Tint = geometry },
                _ => entry
            };
            layers[(kind, variant, size)] = entry;
        }

        return layers.ToDictionary(
            pair => pair.Key,
            pair => new PearlIconParts(pair.Value.Stroke, pair.Value.Fill, pair.Value.Tint, PearlIconData.StrokeThickness(pair.Key.Item3)));
    }
}
