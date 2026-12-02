using System.Windows;
using System.Windows.Controls;

namespace PearlPhotos.Desktop;

public sealed class ResponsivePhotoWrapPanel : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty =
        DependencyProperty.Register(
            nameof(MinItemWidth),
            typeof(double),
            typeof(ResponsivePhotoWrapPanel),
            new FrameworkPropertyMetadata(190d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxItemWidthProperty =
        DependencyProperty.Register(
            nameof(MaxItemWidth),
            typeof(double),
            typeof(ResponsivePhotoWrapPanel),
            new FrameworkPropertyMetadata(340d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemSpacingProperty =
        DependencyProperty.Register(
            nameof(ItemSpacing),
            typeof(double),
            typeof(ResponsivePhotoWrapPanel),
            new FrameworkPropertyMetadata(14d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty AspectRatioProperty =
        DependencyProperty.Register(
            nameof(AspectRatio),
            typeof(double),
            typeof(ResponsivePhotoWrapPanel),
            new FrameworkPropertyMetadata(0.67d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double MaxItemWidth
    {
        get => (double)GetValue(MaxItemWidthProperty);
        set => SetValue(MaxItemWidthProperty, value);
    }

    public double ItemSpacing
    {
        get => (double)GetValue(ItemSpacingProperty);
        set => SetValue(ItemSpacingProperty, value);
    }

    public double AspectRatio
    {
        get => (double)GetValue(AspectRatioProperty);
        set => SetValue(AspectRatioProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var itemSize = CalculateItemSize(availableSize.Width);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(itemSize);
        }

        var columns = CalculateColumns(availableSize.Width);
        var rows = InternalChildren.Count == 0
            ? 0
            : (int)Math.Ceiling(InternalChildren.Count / (double)columns);
        var height = rows * itemSize.Height + Math.Max(0, rows - 1) * ItemSpacing;
        return new Size(double.IsInfinity(availableSize.Width) ? itemSize.Width : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = CalculateColumns(finalSize.Width);
        var itemSize = CalculateItemSize(finalSize.Width);
        for (var index = 0; index < InternalChildren.Count; index++)
        {
            var row = index / columns;
            var column = index % columns;
            var x = column * (itemSize.Width + ItemSpacing);
            var y = row * (itemSize.Height + ItemSpacing);
            InternalChildren[index].Arrange(new Rect(new Point(x, y), itemSize));
        }

        return finalSize;
    }

    private int CalculateColumns(double width)
    {
        if (double.IsInfinity(width) || double.IsNaN(width) || width <= 0)
        {
            return 1;
        }

        var columns = Math.Max(1, (int)Math.Floor((width + ItemSpacing) / (MinItemWidth + ItemSpacing)));
        while (columns > 1)
        {
            var candidate = Math.Floor((width - (columns - 1) * ItemSpacing) / columns);
            if (candidate <= MaxItemWidth)
            {
                return columns;
            }

            columns++;
            if (columns > 24)
            {
                break;
            }
        }

        return Math.Max(1, (int)Math.Floor((width + ItemSpacing) / (MinItemWidth + ItemSpacing)));
    }

    private Size CalculateItemSize(double width)
    {
        var columns = CalculateColumns(width);
        var itemWidth = double.IsInfinity(width) || double.IsNaN(width) || width <= 0
            ? MinItemWidth
            : Math.Floor((width - (columns - 1) * ItemSpacing) / columns);
        itemWidth = Math.Min(MaxItemWidth, itemWidth);
        if (!double.IsInfinity(width) && !double.IsNaN(width) && width > 0)
        {
            itemWidth = Math.Min(width, itemWidth);
        }

        itemWidth = Math.Max(1, itemWidth);
        return new Size(itemWidth, Math.Round(itemWidth * AspectRatio));
    }
}
