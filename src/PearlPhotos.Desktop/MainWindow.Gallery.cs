using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PearlPhotos.Desktop;

/// <summary>
/// The library page's gallery toolbar (T41): Home and All Photos are one page with two anchors. The toolbar stands under
/// the hero (at <c>PhotoGridAnchor</c>, which keeps its room in the page) and is drawn over the scroller, so once it
/// reaches the top it sticks there for as long as the grid is on screen; it moves only with a render transform from the
/// scroll handler, in the same frame as the grid. The scroll moves the sidebar's highlight between Home and All Photos.
/// </summary>
public partial class MainWindow
{
    /// <summary>How far the toolbar slides up once it is at the top (T44: none; the capsule floats 10 px under the top).</summary>
    internal const double GalleryToolbarFold = 0;

    /// <summary>The toolbar sticks (All Photos) when the anchor reaches the top, and comes loose (Home) only this many
    /// pixels below it, so the highlight never flickers on the threshold.</summary>
    internal const double GalleryUnstickDistance = 5;

    private bool galleryToolbarStuck;
    private bool libraryHeroOutOfView;

    /// <summary>The toolbar is stuck to the top (the compact look; on Home/All Photos: All Photos is highlighted).</summary>
    internal bool IsGalleryToolbarStuck => galleryToolbarStuck;

    /// <summary>
    /// How much of the view's top the stuck toolbar covers: the grid's visible top is that far below the scroller's top.
    /// Constant while the toolbar's content stays (it changes when the Filters row, the banner or a selection bar shows).
    /// </summary>
    internal double GalleryTopInset
        => GalleryToolbarHost.IsVisible ? Math.Max(0, GalleryToolbar.ActualHeight - GalleryToolbarFold) : 0;

    /// <summary>Where the toolbar's place in the page is, in the view (null when it is not laid out).</summary>
    private double? GetGalleryAnchorTopInView()
    {
        if (!PhotoGridAnchor.IsVisible || !LibraryScrollViewer.IsAncestorOf(PhotoGridAnchor))
        {
            return null;
        }

        try
        {
            return PhotoGridAnchor.TransformToAncestor(LibraryScrollViewer).Transform(new Point(0, 0)).Y;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The scroller offset of All Photos: the grid's first row right under the stuck toolbar.</summary>
    internal double? GetGalleryAnchorOffset()
        => GetGalleryAnchorTopInView() is { } top ? Math.Max(0, LibraryScrollViewer.VerticalOffset + top + GalleryToolbarFold) : null;

    /// <summary>
    /// Per scroll tick: the toolbar follows its place in the page until that reaches the top (then it stays there, folded
    /// by <see cref="GalleryToolbarFold"/>); the stuck look and the sidebar's highlight change with hysteresis.
    /// </summary>
    private void UpdateGalleryToolbar(LibraryShellViewModel viewModel)
    {
        if (!GalleryToolbarHost.IsVisible || GetGalleryAnchorTopInView() is not { } anchorTop)
        {
            return;
        }

        var y = SnapToDevicePixels(GalleryToolbarY(anchorTop));
        if (GalleryToolbarOffset.Y != y)
        {
            GalleryToolbarOffset.Y = y;
        }

        // The hero above the view is not drawn (its room stays): its shadow effect and picture cost every scroll frame
        // even off screen.
        var heroOut = anchorTop < -GalleryToolbarFold;
        if (heroOut != libraryHeroOutOfView)
        {
            libraryHeroOutOfView = heroOut;
            foreach (UIElement part in LibraryHero.Children)
            {
                part.Visibility = heroOut ? Visibility.Hidden : Visibility.Visible;
            }
        }

        var stuck = NextGalleryStuck(galleryToolbarStuck, anchorTop, LibraryScrollViewer.VerticalOffset);
        if (stuck == galleryToolbarStuck)
        {
            return;
        }

        galleryToolbarStuck = stuck;
        ApplyGalleryToolbarLook();
        // Only a change of side moves the highlight, so a click on Home or All Photos keeps its highlight during the
        // glide to its anchor.
        viewModel.SetLibraryAnchor(atGallery: stuck);
    }

    /// <summary>The toolbar's place in the view: with its place in the page, never higher than folded at the top.</summary>
    internal static double GalleryToolbarY(double anchorTop) => Math.Max(anchorTop, -GalleryToolbarFold);

    /// <summary>
    /// Stuck once its place reaches the top (the page scrolled at all), loose again only <see cref="GalleryUnstickDistance"/>
    /// pixels below it (or back at the very top): the highlight does not flicker on the threshold.
    /// </summary>
    internal static bool NextGalleryStuck(bool wasStuck, double anchorTop, double offset)
        => wasStuck
            ? anchorTop < GalleryUnstickDistance && offset >= 0.5
            : anchorTop <= 0 && offset >= 1;

    private int galleryToolbarLook;

    /// <summary>
    /// Stuck: the glass capsule fades in under the toolbar's content (150 ms; at once with Windows animations off); in the
    /// page it fades out. Only the capsule's opacity changes: nothing inside moves or changes size.
    /// </summary>
    private void ApplyGalleryToolbarLook()
    {
        // Stuck, the toolbar stands still over moving photos: drawn once into a bitmap (the capsule, its shadow and the text)
        // instead of again in every scroll frame. Not while the capsule fades: a bitmap redrawn in every frame of the fade
        // costs more than drawing the toolbar live.
        var look = ++galleryToolbarLook;
        GalleryToolbar.CacheMode = null;
        var target = galleryToolbarStuck ? 1d : 0d;
        if (SmoothScrollViewer.MotionAllowed())
        {
            var fade = new System.Windows.Media.Animation.DoubleAnimation(target, TimeSpan.FromMilliseconds(150)) { EasingFunction = new System.Windows.Media.Animation.QuadraticEase() };
            fade.Completed += (_, _) =>
            {
                if (look == galleryToolbarLook && galleryToolbarStuck)
                {
                    GalleryToolbar.CacheMode = NewGalleryToolbarCache();
                }
            };
            GalleryCapsuleLayer.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            GalleryCapsuleLayer.BeginAnimation(OpacityProperty, null);
            GalleryCapsuleLayer.Opacity = target;
            GalleryToolbar.CacheMode = galleryToolbarStuck ? NewGalleryToolbarCache() : null;
        }
    }

    private static BitmapCache NewGalleryToolbarCache() => new() { EnableClearType = true, SnapsToDevicePixels = true };

    /// <summary>
    /// The room under a short grid: enough for the view to reach All Photos (the grid right under the stuck toolbar) with
    /// any number of photos, so a filter that leaves a few never brings the hero back.
    /// </summary>
    private void UpdateGalleryBottomFiller()
    {
        var needed = 0d;
        if (GalleryToolbarHost.IsVisible && GetGalleryAnchorTopInView() is { } anchorTop && LibraryScrollViewer.ViewportHeight > 0)
        {
            var anchorBottom = LibraryScrollViewer.VerticalOffset + anchorTop + PhotoGridAnchor.ActualHeight;
            var below = LibraryScrollViewer.ExtentHeight - GalleryBottomFiller.ActualHeight - anchorBottom;
            needed = Math.Max(0, Math.Ceiling(LibraryScrollViewer.ViewportHeight - GalleryTopInset - below));
        }

        if (NextBottomFillerHeight(GalleryBottomFiller.Height, needed) is { } next)
        {
            GalleryBottomFiller.Height = next;
        }
    }

    /// <summary>
    /// The filler's new height, or null to keep it. It grows at once and shrinks only by more than a pixel and a half
    /// (T108): with the display scaled (125 %), a height of 289 lays out as 288.8, which made the room needed 288, then
    /// 289 again, and so on: the page changed height on every frame, and every change refreshed the year scrubber and
    /// laid the window out again, one core busy for as long as a short search result was on screen.
    /// </summary>
    internal static double? NextBottomFillerHeight(double current, double needed)
    {
        if (double.IsNaN(current))
        {
            return needed;
        }

        return needed > current + 0.5 || needed < current - 1.5 ? needed : null;
    }

    /// <summary>The toolbar's room in the page is its height (the Filters row, the banner or a selection bar change it).</summary>
    private void GalleryToolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged && Math.Abs(PhotoGridAnchor.Height - e.NewSize.Height) > 0.01)
        {
            PhotoGridAnchor.Height = e.NewSize.Height;
        }

        if (DataContext is LibraryShellViewModel viewModel)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                UpdateGalleryBottomFiller();
                UpdateGalleryToolbar(viewModel);
                SchedulePhotoYearTimelineRefresh();
            });
        }
    }

    /// <summary>The wheel over the toolbar scrolls the page, as anywhere over the grid.</summary>
    private void GalleryToolbar_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<System.Windows.Controls.ComboBoxItem>(source) is not null)
        {
            return;
        }

        LibraryScrollViewer.ScrollByWheel(e.Delta);
        e.Handled = true;
    }

    private bool galleryAtStart;

    /// <summary>
    /// T161: the view at the start of All Photos (the toolbar stuck, the grid's first day right under it) stays there when
    /// the page is laid out again: the window made wider or narrower (the hero above changes height, the Filters row wraps
    /// or not), the details opened. Before, the view kept its old offset and the first day slid behind the capsule ("29
    /// March" showed through the glass). True when it moved the view.
    /// </summary>
    private bool KeepGalleryStart(System.Windows.Controls.ScrollChangedEventArgs e)
    {
        var laidOut = e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0 || e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0;
        var start = GetGalleryAnchorOffset();
        if (laidOut && galleryAtStart && start is { } anchor && Math.Abs(LibraryScrollViewer.VerticalOffset - anchor) >= 0.5)
        {
            LibraryScrollViewer.JumpTo(anchor);
            return true;
        }

        galleryAtStart = galleryToolbarStuck && start is { } at && Math.Abs(LibraryScrollViewer.VerticalOffset - at) < 1;
        return false;
    }

    /// <summary>A filter was applied while the toolbar is stuck: the start of the filtered grid, under the toolbar (the hero
    /// does not come back). With the toolbar in the page (Home), the view stays where it is.</summary>
    private void ViewModel_CatalogFiltered(object? sender, EventArgs e)
    {
        if (!galleryToolbarStuck)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            LibraryScrollViewer.UpdateLayout();
            if (galleryToolbarStuck && GetGalleryAnchorOffset() is { } anchor)
            {
                LibraryScrollViewer.JumpTo(anchor);
            }

            SchedulePhotoYearTimelineRefresh();
        });
    }
}
