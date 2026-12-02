using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

public enum GridKeyAction
{
    None,
    Move,
    MoveToFirst,
    MoveToLast,
    Open,
    ToggleSelection,
    SelectAll,
    ToggleFavorite
}

/// <summary>What a key press does in the photo grid.</summary>
/// <param name="Move">For <see cref="GridKeyAction.Move"/>: the direction.</param>
/// <param name="ExtendSelection">Shift: select from the anchor to the new photo.</param>
/// <param name="KeepSelection">Ctrl: move the focus only (with Shift: add the range to the selection).</param>
public readonly record struct GridKeyCommand(GridKeyAction Action, PhotoGridMove Move = PhotoGridMove.Right, bool ExtendSelection = false, bool KeepSelection = false)
{
    public static GridKeyCommand None { get; } = new(GridKeyAction.None);
}

/// <summary>
/// Keyboard use of the photo grid. Keys are read before any focused tile button sees them (a WPF button would take Enter
/// as a click), only while the grid is on screen and never while a text field, list or menu has the keyboard. Keyboard
/// focus then stays on the grid itself (a stable element), while the focused photo is a view model state with its own
/// ring, so rows being recycled or pages being loaded and dropped cannot lose it.
/// </summary>
public partial class MainWindow
{
    private bool gridKeyRunning;

    /// <summary>
    /// The grid's key map. <paramref name="focusInGrid"/>: the keyboard is in the grid (or nowhere in particular); Enter and
    /// Ctrl+Space need it, so they keep working on buttons elsewhere. Moving keys also work from the page's other
    /// non-input controls (for example right after choosing All Photos in the sidebar).
    /// </summary>
    internal static GridKeyCommand ClassifyGridKey(Key key, ModifierKeys modifiers, object? focusedElement, bool focusInGrid)
    {
        if ((modifiers & ModifierKeys.Alt) != 0 || OwnsKeyboard(focusedElement))
        {
            return GridKeyCommand.None;
        }

        var shift = (modifiers & ModifierKeys.Shift) != 0;
        var ctrl = (modifiers & ModifierKeys.Control) != 0;
        return key switch
        {
            Key.Left => new(GridKeyAction.Move, PhotoGridMove.Left, shift, ctrl),
            Key.Right => new(GridKeyAction.Move, PhotoGridMove.Right, shift, ctrl),
            Key.Up => new(GridKeyAction.Move, PhotoGridMove.Up, shift, ctrl),
            Key.Down => new(GridKeyAction.Move, PhotoGridMove.Down, shift, ctrl),
            Key.PageUp => new(GridKeyAction.Move, PhotoGridMove.PageUp, shift, ctrl),
            Key.PageDown => new(GridKeyAction.Move, PhotoGridMove.PageDown, shift, ctrl),
            Key.Home => new(GridKeyAction.MoveToFirst, ExtendSelection: shift, KeepSelection: ctrl),
            Key.End => new(GridKeyAction.MoveToLast, ExtendSelection: shift, KeepSelection: ctrl),
            Key.Enter when modifiers == ModifierKeys.None && focusInGrid => new(GridKeyAction.Open),
            Key.Space when modifiers == ModifierKeys.Control && focusInGrid => new(GridKeyAction.ToggleSelection),
            Key.A when modifiers == ModifierKeys.Control => new(GridKeyAction.SelectAll),
            Key.F when modifiers == ModifierKeys.None && focusInGrid => new(GridKeyAction.ToggleFavorite),
            _ => GridKeyCommand.None
        };
    }

    /// <summary>A text field, list, menu or similar control that uses these keys itself.</summary>
    internal static bool OwnsKeyboard(object? focusedElement)
    {
        for (var element = focusedElement as DependencyObject; element is not null; element = Parent(element))
        {
            if (element is TextBoxBase or PasswordBox or ComboBox or ListBox or DataGrid or Slider or MenuBase or MenuItem or TreeView)
            {
                return true;
            }

            if (element is Window)
            {
                return false;
            }
        }

        return false;

        static DependencyObject? Parent(DependencyObject element)
            => element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
    }

    private bool TryHandleGridKey(KeyEventArgs e)
    {
        if (DataContext is not LibraryShellViewModel { HasLibrary: true, IsCatalogViewVisible: true } viewModel)
        {
            return false;
        }

        var focused = Keyboard.FocusedElement;
        var focusInGrid = focused is null || ReferenceEquals(focused, this)
            || (focused is Visual element && (ReferenceEquals(element, TimelineGroupsControl) || TimelineGroupsControl.IsAncestorOf(element)));
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var command = ClassifyGridKey(key, Keyboard.Modifiers, focused, focusInGrid);
        if (command.Action == GridKeyAction.None)
        {
            return false;
        }

        if (!gridKeyRunning)
        {
            RunGridKey(viewModel, command);
        }

        // Taken even while a page is loading: the outer scroller must not scroll, nor a tile button click.
        return true;
    }

    private async void RunGridKey(LibraryShellViewModel viewModel, GridKeyCommand command)
    {
        gridKeyRunning = true;
        try
        {
            switch (command.Action)
            {
                case GridKeyAction.Move:
                    var rowsPerPage = Math.Max(1, (int)Math.Floor(LibraryScrollViewer.ViewportHeight / Math.Max(1, viewModel.PhotoGridRowHeight)));
                    await viewModel.MoveGridFocusAsync(command.Move, command.ExtendSelection, command.KeepSelection, rowsPerPage, FirstVisibleTile(viewModel))
                        .ConfigureAwait(true);
                    break;
                case GridKeyAction.MoveToFirst:
                case GridKeyAction.MoveToLast:
                    await viewModel.MoveGridFocusToEdgeAsync(command.Action == GridKeyAction.MoveToLast, command.ExtendSelection, command.KeepSelection)
                        .ConfigureAwait(true);
                    if (command.Action == GridKeyAction.MoveToFirst && command.KeepSelection)
                    {
                        // Ctrl+Home: the very top of the page (on Home and All Photos: the hero).
                        if (!LibraryScrollViewer.ScrollSmoothlyTo(0))
                        {
                            FadeInGrid();
                        }

                        // T181b: sent to the top (the library's start comes in one load), not scrolled there.
                        LibraryScrollViewer.MovedByHand = false;
                    }

                    break;
                case GridKeyAction.Open:
                    await viewModel.OpenFocusedAssetAsync().ConfigureAwait(true);
                    break;
                case GridKeyAction.ToggleSelection:
                    viewModel.ToggleFocusedSelection();
                    break;
                case GridKeyAction.SelectAll:
                    viewModel.SelectAllInGrid();
                    break;
                case GridKeyAction.ToggleFavorite:
                    await viewModel.ToggleFocusedFavoriteAsync().ConfigureAwait(true);
                    break;
            }
        }
        catch (Exception)
        {
            // A failed page load leaves the grid as it was; the next key press tries again.
        }
        finally
        {
            gridKeyRunning = false;
        }
    }

    /// <summary>The first photo on screen: where the first key press lands when nothing is focused yet.</summary>
    private LibraryAssetTileViewModel? FirstVisibleTile(LibraryShellViewModel viewModel)
    {
        if (PhotoRowsPanel is not { } panel)
        {
            return null;
        }

        viewModel.FlushPhotoGridRows();
        var rows = viewModel.PhotoGridRows;
        for (var index = Math.Max(0, panel.GetFirstVisibleRowIndex(GalleryTopInset)); index < rows.Count; index++)
        {
            switch (rows[index])
            {
                case PhotoGridTileRow { Tiles.Count: > 0 } tileRow:
                    return tileRow.Tiles[0];
                case PhotoGridListRow listRow:
                    return listRow.Tile;
            }
        }

        return null;
    }

    private void ViewModel_GridFocusMoved(object? sender, LibraryAssetTileViewModel tile)
    {
        if (DataContext is not LibraryShellViewModel viewModel)
        {
            return;
        }

        // Keyboard focus on the grid itself: tile elements are recycled for other photos as the view scrolls.
        if (!ReferenceEquals(Keyboard.FocusedElement, TimelineGroupsControl))
        {
            if (!IsActive)
            {
                Activate();
            }

            Keyboard.Focus(TimelineGroupsControl);
        }

        EnsureTileVisible(viewModel, tile);
    }

    /// <summary>Scrolls the least needed for the focused photo's row (with its day header, when it is the first row of a day).</summary>
    private void EnsureTileVisible(LibraryShellViewModel viewModel, LibraryAssetTileViewModel tile)
    {
        if (PhotoRowsPanel is not { } panel || LibraryScrollViewer.ViewportHeight <= 0)
        {
            return;
        }

        viewModel.FlushPhotoGridRows();
        var localIndex = viewModel.IndexOfLoadedAsset(tile.AssetId);
        var rows = viewModel.PhotoGridRows;
        if (localIndex < 0 || rows.Count == 0)
        {
            return;
        }

        var firstRow = PhotoGridRowBuilder.FindRowForTile(rows, viewModel.CatalogPageOffset + localIndex);
        var tileRow = firstRow;
        while (tileRow < rows.Count - 1 && rows[tileRow] is PhotoGridDateRow)
        {
            tileRow++;
        }

        if (panel.GetScrollOffsetForRow(firstRow) is not { } top || panel.GetScrollOffsetForRowEnd(tileRow) is not { } bottom)
        {
            return;
        }

        // The least move, eased (T37); from where a move in progress is going, so quick presses don't fight it. A move
        // of several screens lands at once with a short fade instead.
        // The view's top is under the stuck gallery toolbar (T41); the first rows stop at All Photos (the toolbar stays stuck).
        const double margin = 12;
        var inset = GalleryTopInset;
        var viewTop = LibraryScrollViewer.TargetOffset + inset;
        var viewBottom = LibraryScrollViewer.TargetOffset + LibraryScrollViewer.ViewportHeight;
        double? target = null;
        if (top - margin < viewTop)
        {
            target = Math.Max(GetGalleryAnchorOffset() ?? 0, top - margin - inset);
        }
        else if (bottom + margin > viewBottom)
        {
            target = bottom + margin - LibraryScrollViewer.ViewportHeight;
        }

        if (target is { } offset && !LibraryScrollViewer.ScrollSmoothlyTo(offset))
        {
            FadeInGrid();
        }
    }
}
