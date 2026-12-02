using System.Windows;
using System.Windows.Controls;

namespace PearlPhotos.Desktop;

/// <summary>
/// One row of the photo grid, whatever its kind: a day header, a row of tiles or a list row. The grid recycles row
/// elements while it scrolls, and a recycled element often gets a row of another kind (a header's element comes back as
/// a row of tiles). With a template per kind that meant building a whole new row of tiles (dozens of elements, their
/// bindings and triggers) in the middle of a scroll frame; this element keeps one part per kind it has shown, built once,
/// and only shows the part the row needs (the others keep their trees, collapsed). Only the DataContext's own row is
/// bound: the shown part gets it as content, the others let go of theirs.
/// </summary>
public sealed class PhotoGridRowPresenter : Panel
{
    public static readonly DependencyProperty HeaderTemplateProperty = DependencyProperty.Register(
        nameof(HeaderTemplate), typeof(DataTemplate), typeof(PhotoGridRowPresenter), new FrameworkPropertyMetadata(null, (owner, _) => ((PhotoGridRowPresenter)owner).OnTemplatesChanged()));

    public static readonly DependencyProperty TileTemplateProperty = DependencyProperty.Register(
        nameof(TileTemplate), typeof(DataTemplate), typeof(PhotoGridRowPresenter), new FrameworkPropertyMetadata(null, (owner, _) => ((PhotoGridRowPresenter)owner).OnTemplatesChanged()));

    public static readonly DependencyProperty ListRowTemplateProperty = DependencyProperty.Register(
        nameof(ListRowTemplate), typeof(DataTemplate), typeof(PhotoGridRowPresenter), new FrameworkPropertyMetadata(null, (owner, _) => ((PhotoGridRowPresenter)owner).OnTemplatesChanged()));

    private ContentPresenter? header;
    private PhotoTileRowPanel? tiles;
    private ContentPresenter? list;
    private UIElement? shown;

    public PhotoGridRowPresenter()
    {
        DataContextChanged += (_, _) => ShowRow();
    }

    /// <summary>A day header (its content is the <see cref="PhotoGridDateRow"/>).</summary>
    public DataTemplate? HeaderTemplate
    {
        get => (DataTemplate?)GetValue(HeaderTemplateProperty);
        set => SetValue(HeaderTemplateProperty, value);
    }

    /// <summary>One tile of a row of tiles (its content is the tile's view model).</summary>
    public DataTemplate? TileTemplate
    {
        get => (DataTemplate?)GetValue(TileTemplateProperty);
        set => SetValue(TileTemplateProperty, value);
    }

    /// <summary>A list row (its content is the <see cref="PhotoGridListRow"/>).</summary>
    public DataTemplate? ListRowTemplate
    {
        get => (DataTemplate?)GetValue(ListRowTemplateProperty);
        set => SetValue(ListRowTemplateProperty, value);
    }

    /// <summary>How many parts this element has built (tests: a recycled element builds each kind once).</summary>
    internal int PartsBuilt { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (shown is null)
        {
            return default;
        }

        shown.Measure(availableSize);
        return shown.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        shown?.Arrange(new Rect(finalSize));
        return finalSize;
    }

    private void OnTemplatesChanged()
    {
        if (header is not null)
        {
            header.ContentTemplate = HeaderTemplate;
        }

        if (tiles is not null)
        {
            tiles.TileTemplate = TileTemplate;
        }

        if (list is not null)
        {
            list.ContentTemplate = ListRowTemplate;
        }

        ShowRow();
    }

    private void ShowRow()
    {
        UIElement? next = null;
        switch (DataContext)
        {
            case PhotoGridDateRow date:
                header ??= Add(new ContentPresenter { ContentTemplate = HeaderTemplate });
                header.Content = date;
                next = header;
                break;
            case PhotoGridTileRow row:
                tiles ??= Add(new PhotoTileRowPanel { TileTemplate = TileTemplate });
                tiles.Tiles = row.Tiles as System.Collections.IList ?? row.Tiles.ToList();
                next = tiles;
                break;
            case PhotoGridListRow listRow:
                list ??= Add(new ContentPresenter { ContentTemplate = ListRowTemplate });
                list.Content = listRow;
                next = list;
                break;
        }

        // The parts not shown let go of their rows (no bindings to rows that left), and keep their trees.
        if (!ReferenceEquals(next, header) && header is not null)
        {
            header.Content = null;
        }

        if (!ReferenceEquals(next, tiles) && tiles is not null)
        {
            tiles.Tiles = null;
        }

        if (!ReferenceEquals(next, list) && list is not null)
        {
            list.Content = null;
        }

        foreach (UIElement child in InternalChildren)
        {
            child.Visibility = ReferenceEquals(child, next) ? Visibility.Visible : Visibility.Collapsed;
        }

        shown = next;
        InvalidateMeasure();
    }

    private T Add<T>(T part) where T : UIElement
    {
        InternalChildren.Add(part);
        PartsBuilt++;
        return part;
    }
}
