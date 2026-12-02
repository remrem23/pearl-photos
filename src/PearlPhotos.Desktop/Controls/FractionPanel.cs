using System.Windows;
using System.Windows.Controls;

namespace PearlPhotos.Desktop;

/// <summary>
/// T206: places each child by fractions of the panel (0..1): the face frames over a photo, whatever size the photo is
/// shown at. A child's label below its frame may stand outside the frame (the panel does not clip).
/// </summary>
public sealed class FractionPanel : Panel
{
    public static readonly DependencyProperty LeftProperty = DependencyProperty.RegisterAttached("Left", typeof(double), typeof(FractionPanel), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static readonly DependencyProperty TopProperty = DependencyProperty.RegisterAttached("Top", typeof(double), typeof(FractionPanel), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static readonly DependencyProperty WidthFractionProperty = DependencyProperty.RegisterAttached("WidthFraction", typeof(double), typeof(FractionPanel), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static readonly DependencyProperty HeightFractionProperty = DependencyProperty.RegisterAttached("HeightFraction", typeof(double), typeof(FractionPanel), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static double GetLeft(DependencyObject element) => (double)element.GetValue(LeftProperty);

    public static void SetLeft(DependencyObject element, double value) => element.SetValue(LeftProperty, value);

    public static double GetTop(DependencyObject element) => (double)element.GetValue(TopProperty);

    public static void SetTop(DependencyObject element, double value) => element.SetValue(TopProperty, value);

    public static double GetWidthFraction(DependencyObject element) => (double)element.GetValue(WidthFractionProperty);

    public static void SetWidthFraction(DependencyObject element, double value) => element.SetValue(WidthFractionProperty, value);

    public static double GetHeightFraction(DependencyObject element) => (double)element.GetValue(HeightFractionProperty);

    public static void SetHeightFraction(DependencyObject element, double value) => element.SetValue(HeightFractionProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(Math.Max(0, GetWidthFraction(child) * width), double.PositiveInfinity));
        }

        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement child in InternalChildren)
        {
            var width = GetWidthFraction(child) * finalSize.Width;
            var height = GetHeightFraction(child) * finalSize.Height;
            // The frame is the box; what the child has below it (its name) may go further down.
            child.Arrange(new Rect(GetLeft(child) * finalSize.Width, GetTop(child) * finalSize.Height, width, Math.Max(height, child.DesiredSize.Height)));
        }

        return finalSize;
    }
}
