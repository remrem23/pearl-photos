using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace PearlPhotos.Desktop;

/// <summary>
/// One row of photo tiles. It keeps its tile elements when the row is reused for other photos (the grid recycles row
/// elements while scrolling) and only changes which photo each element shows: the tile's visual tree is built once,
/// and afterwards scrolling only rebinds it. Tiles are laid out left to right at their own size.
/// </summary>
public sealed class PhotoTileRowPanel : Panel
{
    public static readonly DependencyProperty TilesProperty = DependencyProperty.Register(
        nameof(Tiles),
        typeof(IList),
        typeof(PhotoTileRowPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure, (owner, _) => ((PhotoTileRowPanel)owner).SyncTiles()));

    public static readonly DependencyProperty TileTemplateProperty = DependencyProperty.Register(
        nameof(TileTemplate),
        typeof(DataTemplate),
        typeof(PhotoTileRowPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure, (owner, _) => ((PhotoTileRowPanel)owner).OnTemplateChanged()));

    public IList? Tiles
    {
        get => (IList?)GetValue(TilesProperty);
        set => SetValue(TilesProperty, value);
    }

    public DataTemplate? TileTemplate
    {
        get => (DataTemplate?)GetValue(TileTemplateProperty);
        set => SetValue(TileTemplateProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            width += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var x = 0d;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            child.Arrange(new Rect(x, 0, child.DesiredSize.Width, child.DesiredSize.Height));
            x += child.DesiredSize.Width;
        }

        return finalSize;
    }

    private void OnTemplateChanged()
    {
        foreach (ContentPresenter presenter in InternalChildren)
        {
            presenter.ContentTemplate = TileTemplate;
        }
    }

    /// <summary>Points the existing tile elements at this row's photos; adds elements only when a row is wider.</summary>
    private void SyncTiles()
    {
        var tiles = Tiles;
        var count = tiles?.Count ?? 0;
        for (var index = 0; index < count; index++)
        {
            ContentPresenter presenter;
            if (index < InternalChildren.Count)
            {
                presenter = (ContentPresenter)InternalChildren[index];
            }
            else
            {
                presenter = new ContentPresenter { ContentTemplate = TileTemplate };
                InternalChildren.Add(presenter);
            }

            // Same template, new photo: the presenter keeps its visual tree and only its bindings change.
            presenter.Content = tiles![index];
            presenter.Visibility = Visibility.Visible;
        }

        for (var index = count; index < InternalChildren.Count; index++)
        {
            // A shorter row (end of a day) hides the extra tiles instead of dropping them; the next full row reuses them.
            var presenter = (ContentPresenter)InternalChildren[index];
            presenter.Content = null;
            presenter.Visibility = Visibility.Collapsed;
        }
    }
}
