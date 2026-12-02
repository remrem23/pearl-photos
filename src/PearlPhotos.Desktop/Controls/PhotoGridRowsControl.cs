using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

/// <summary>
/// The photo grid's list of rows (T173). Rows leaving the list (a new catalog window: the year scrubber landing somewhere
/// else, a page dropped at the far end) used to take their elements with them: the panel can recycle an element only
/// while its row is still in the list, and a removed row's element was thrown away. The next rows then built new elements,
/// each a whole row of tiles (8 ms and more a row, 100 ms and more a landing). Here a removed row's element is kept and
/// given to the next new row: it keeps its tiles and only shows other photos.
/// </summary>
public sealed class PhotoGridRowsControl : ItemsControl
{
    /// <summary>At most this many elements wait for new rows (about three screens of rows).</summary>
    private const int PoolLimit = 64;

    private readonly Stack<ContentPresenter> pool = new();

    /// <summary>Elements given to a new row from the pool, and made new (tests).</summary>
    internal int Reused { get; private set; }

    internal int Made { get; private set; }

    protected override DependencyObject GetContainerForItemOverride()
    {
        while (pool.Count > 0)
        {
            var kept = pool.Pop();
            // Only an element that has left the panel can be placed again.
            if (VisualTreeHelper.GetParent(kept) is null)
            {
                Reused++;
                return kept;
            }
        }

        Made++;
        return new ContentPresenter();
    }

    /// <summary>
    /// The panel lets go of the element of a row removed from the list (not of one it recycles itself: those go back to
    /// the generator, which hands them out on its own).
    /// </summary>
    internal void Keep(UIElement element)
    {
        if (element is ContentPresenter presenter && pool.Count < PoolLimit && !pool.Contains(presenter))
        {
            pool.Push(presenter);
        }
    }
}
