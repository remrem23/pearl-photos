using System.Windows;
using System.Windows.Controls;

namespace PearlPhotos.Desktop;

/// <summary>
/// T190: Home's four notes ("iPhone import", "Duplicates skipped"...): all in one row when they fit, otherwise two by two
/// in even columns, never three and one left alone on a second row (a WrapPanel did that at 1280).
/// </summary>
public sealed class RowOrPairsPanel : Panel
{
    /// <summary>The notes are in two columns now (tests).</summary>
    public bool IsInPairs { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToList();
        foreach (var child in children)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }

        var rowWidth = children.Sum(child => child.DesiredSize.Width);
        IsInPairs = !double.IsInfinity(availableSize.Width) && rowWidth > availableSize.Width && children.Count > 2;
        if (!IsInPairs)
        {
            return new Size(rowWidth, children.Count == 0 ? 0 : children.Max(child => child.DesiredSize.Height));
        }

        var (left, right) = ColumnWidths(children);
        var height = 0.0;
        for (var index = 0; index < children.Count; index += 2)
        {
            height += children.Skip(index).Take(2).Max(child => child.DesiredSize.Height);
        }

        return new Size(left + right, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToList();
        if (!IsInPairs)
        {
            var x = 0.0;
            foreach (var child in children)
            {
                child.Arrange(new Rect(x, 0, child.DesiredSize.Width, child.DesiredSize.Height));
                x += child.DesiredSize.Width;
            }

            return finalSize;
        }

        var (left, _) = ColumnWidths(children);
        var y = 0.0;
        for (var index = 0; index < children.Count; index += 2)
        {
            var pair = children.Skip(index).Take(2).ToList();
            var height = pair.Max(child => child.DesiredSize.Height);
            pair[0].Arrange(new Rect(0, y, pair[0].DesiredSize.Width, height));
            if (pair.Count > 1)
            {
                pair[1].Arrange(new Rect(left, y, pair[1].DesiredSize.Width, height));
            }

            y += height;
        }

        return finalSize;
    }

    private static (double Left, double Right) ColumnWidths(List<UIElement> children)
    {
        double left = 0, right = 0;
        for (var index = 0; index < children.Count; index++)
        {
            if (index % 2 == 0)
            {
                left = Math.Max(left, children[index].DesiredSize.Width);
            }
            else
            {
                right = Math.Max(right, children[index].DesiredSize.Width);
            }
        }

        return (left, right);
    }
}
