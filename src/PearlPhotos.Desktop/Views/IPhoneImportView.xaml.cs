using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PearlPhotos.Desktop.Views;

public partial class IPhoneImportView : UserControl
{
    /// <summary>Room the grid's scroll bar takes on the right, before the list has measured itself.</summary>
    private const double ScrollBarAllowance = 14;

    private LibraryShellViewModel? viewModel;
    private ScrollViewer? gridScroller;
    private IPhonePickerGroup? stickyMonth;
    private IPhoneMediaCandidateRowViewModel? topTile;
    private bool isRestoringTop;
    private double? listTop;

    public IPhoneImportView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (viewModel is not null)
            {
                viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            }

            viewModel = e.NewValue as LibraryShellViewModel;
            if (viewModel is not null)
            {
                viewModel.PropertyChanged += ViewModel_PropertyChanged;
            }
        };
    }

    /// <summary>The scroller of the grid (its rows are virtualized: only those in view and a page around exist).</summary>
    internal ScrollViewer? GridScroller => gridScroller ??= FindChild<ScrollViewer>(IPhoneGrid);

    private VirtualizingStackPanel? GridPanel => FindChild<VirtualizingStackPanel>(IPhoneGrid);

    /// <summary>
    /// A tile came on screen: its thumbnail is wanted. The grid virtualizes its rows, so only the rows in view (and a
    /// little around them) have tiles; a row scrolled away unloads its tiles, and a recycled row gets new ones.
    /// </summary>
    private void IPhoneTile_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement tile && tile.DataContext is IPhoneMediaCandidateRowViewModel row && viewModel is not null)
        {
            tile.DataContextChanged -= IPhoneTile_DataContextChanged;
            tile.DataContextChanged += IPhoneTile_DataContextChanged;
            viewModel.ShowIPhoneTile(row);
        }
    }

    private void IPhoneTile_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement tile)
        {
            tile.DataContextChanged -= IPhoneTile_DataContextChanged;
            if (tile.DataContext is IPhoneMediaCandidateRowViewModel row && viewModel is not null)
            {
                viewModel.HideIPhoneTile(row);
            }
        }
    }

    /// <summary>A loaded tile that now shows another item.</summary>
    private void IPhoneTile_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (viewModel is null)
        {
            return;
        }

        if (e.OldValue is IPhoneMediaCandidateRowViewModel previous)
        {
            viewModel.HideIPhoneTile(previous);
        }

        if (e.NewValue is IPhoneMediaCandidateRowViewModel next)
        {
            viewModel.ShowIPhoneTile(next);
        }
    }

    /// <summary>A click ticks the tile (Shift: everything from the last one clicked); the grid takes the keyboard.</summary>
    private void IPhoneTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: IPhoneMediaCandidateRowViewModel row } && viewModel is not null)
        {
            viewModel.ClickIPhoneTile(row, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            IPhoneGrid.Focus();
        }
    }

    /// <summary>The grid's rows hold as many tiles as fit its width.</summary>
    private void IPhoneGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        KeepListStillWhenItsTopMoves();
        if (e.WidthChanged)
        {
            TellGridWidth();
        }
    }

    /// <summary>
    /// Something over the list came or went (the check's bar, New since last visit): the list's top moved, so the tiles
    /// would jump by that much. The scroll takes it up and they stay where they are on screen (T73d).
    /// </summary>
    private void KeepListStillWhenItsTopMoves()
    {
        if (!IPhoneGrid.IsVisible)
        {
            listTop = null;
            return;
        }

        var top = IPhoneGrid.TranslatePoint(new Point(), this).Y;
        var moved = listTop is { } last ? top - last : 0;
        listTop = top;
        if (Math.Abs(moved) >= 0.5 && GridScroller is { VerticalOffset: > 0 } scroller)
        {
            scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset + moved));
        }
    }

    private void TellGridWidth()
    {
        var width = GridScroller is { ViewportWidth: > 0 } scroller && scroller.ViewportWidth <= IPhoneGrid.ActualWidth
            ? scroller.ViewportWidth
            : IPhoneGrid.ActualWidth - ScrollBarAllowance;
        viewModel?.SetIPhoneGridWidth(width);
    }

    private void IPhoneGrid_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0)
        {
            TellGridWidth();
        }

        UpdateStickyMonth();
    }

    /// <summary>
    /// The month of the row at the top stays pinned there (the month header with its box), until the next month's header
    /// comes up and pushes it away. The month list on the right lights that month.
    /// </summary>
    internal void UpdateStickyMonth()
    {
        var height = IPhoneStickyHost.Height;
        object? first = null;
        var firstBottom = double.MaxValue;
        var nextMonthTop = double.MaxValue;
        if (GridPanel is { } panel)
        {
            foreach (UIElement child in panel.Children)
            {
                if (child is not FrameworkElement { DataContext: var row } element || element.ActualHeight <= 0)
                {
                    continue;
                }

                var top = element.TranslatePoint(new Point(), IPhoneGrid).Y;
                var bottom = top + element.ActualHeight;
                if (bottom <= 0.5)
                {
                    continue;
                }

                if (top < 0.5 && (first is null || bottom < firstBottom))
                {
                    first = row;
                    firstBottom = bottom;
                }
                else if (row is IPhonePickerGroup { IsMonth: true } && top >= 0.5 && top < nextMonthTop)
                {
                    nextMonthTop = top;
                }
            }

            // At the very top nothing is above the first row: the first month is pinned where its own header is.
            if (first is null && viewModel?.IPhonePickerRows.Count > 0 && GridScroller?.VerticalOffset < 0.5)
            {
                first = viewModel.IPhonePickerRows[0];
            }
        }

        var month = first switch
        {
            IPhonePickerGroup group => group.Month,
            IPhonePickerTileRow tiles => tiles.Month,
            _ => null
        };
        topTile = first is IPhonePickerTileRow topRow ? topRow.Tiles[0] : topTile;
        if (!ReferenceEquals(month, stickyMonth))
        {
            if (stickyMonth is not null)
            {
                stickyMonth.IsAtTop = false;
            }

            stickyMonth = month;
            if (month is not null)
            {
                month.IsAtTop = true;
            }

            IPhoneStickyMonth.Content = month;
        }

        IPhoneStickyMonth.Visibility = month is null ? Visibility.Collapsed : Visibility.Visible;
        IPhoneStickyMonth.Width = Math.Max(0, GridScroller?.ViewportWidth ?? IPhoneGrid.ActualWidth);
        IPhoneStickyOffset.Y = Math.Min(0, nextMonthTop - height);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LibraryShellViewModel.IPhonePickerRows) || isRestoringTop)
        {
            return;
        }

        // The rows were cut again (another width, tile size or filter) or a reading step's list replaced them (T73b): the
        // tile that was at the top, or the same file's tile in the new list, stays there.
        var keep = topTile;
        isRestoringTop = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            isRestoringTop = false;
            if (keep is not null && viewModel?.FindIPhoneTileOfSameFile(keep) is { } same && viewModel.IPhonePicker.RowIndexOf(same) is >= 0 and var index)
            {
                ScrollToRow(index, IPhoneStickyHost.Height);
            }
            else
            {
                GridScroller?.ScrollToVerticalOffset(0);
            }

            UpdateStickyMonth();
        });
    }

    /// <summary>A month on the right: the grid goes there, its header at the top.</summary>
    private void IPhoneJumpMonth_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: IPhonePickerGroup month } && viewModel is not null)
        {
            JumpTo(month);
        }
    }

    internal void JumpTo(IPhonePickerGroup month)
    {
        if (viewModel?.IPhonePicker.RowOf(month) is >= 0 and var index)
        {
            ScrollToRow(index, 0);
            UpdateStickyMonth();
        }
    }

    /// <summary>Puts a row at the top of the grid, <paramref name="below"/> under it (the pinned month's height).</summary>
    internal void ScrollToRow(int index, double below)
    {
        IPhoneGrid.UpdateLayout();
        if (GridPanel is not { } panel || GridScroller is not { } scroller || index < 0 || index >= IPhoneGrid.Items.Count)
        {
            return;
        }

        panel.BringIndexIntoViewPublic(index);
        IPhoneGrid.UpdateLayout();
        if (IPhoneGrid.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
        {
            var top = container.TranslatePoint(new Point(), scroller).Y;
            scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset + top - below));
            IPhoneGrid.UpdateLayout();
        }
    }

    /// <summary>Brings a row into sight: nothing moves when it is in view already (and not under the pinned month).</summary>
    private void ShowRow(int index)
    {
        if (GridPanel is not { } panel || GridScroller is not { } scroller || index < 0 || index >= IPhoneGrid.Items.Count)
        {
            return;
        }

        panel.BringIndexIntoViewPublic(index);
        IPhoneGrid.UpdateLayout();
        if (IPhoneGrid.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
        {
            var top = container.TranslatePoint(new Point(), scroller).Y;
            var bottom = top + container.ActualHeight;
            var pinned = IPhoneStickyHost.Height;
            if (top < pinned)
            {
                scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset + top - pinned));
            }
            else if (bottom > scroller.ViewportHeight)
            {
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset + bottom - scroller.ViewportHeight);
            }
        }
    }

    /// <summary>
    /// The keyboard in the grid: arrows move the ring (Shift ticks the range from where it started), Space ticks the
    /// tile, Page Up / Page Down / Home / End scroll.
    /// </summary>
    private void IPhoneGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (viewModel is null)
        {
            return;
        }

        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        (int Dx, int Dy)? move = e.Key switch
        {
            Key.Left => (-1, 0),
            Key.Right => (1, 0),
            Key.Up => (0, -1),
            Key.Down => (0, 1),
            _ => null
        };
        if (move is { } step)
        {
            if (viewModel.MoveIPhoneCurrent(step.Dx, step.Dy, shift) is { } current && viewModel.IPhonePicker.RowIndexOf(current) is >= 0 and var row)
            {
                ShowRow(row);
            }

            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Space:
                viewModel.ToggleIPhoneCurrent();
                if (viewModel.IPhonePicker.Current is { } tile && viewModel.IPhonePicker.RowIndexOf(tile) is >= 0 and var tileRow)
                {
                    ShowRow(tileRow);
                }

                e.Handled = true;
                break;
            case Key.PageDown:
                GridScroller?.PageDown();
                e.Handled = true;
                break;
            case Key.PageUp:
                GridScroller?.PageUp();
                e.Handled = true;
                break;
            case Key.Home:
                GridScroller?.ScrollToTop();
                e.Handled = true;
                break;
            case Key.End:
                GridScroller?.ScrollToBottom();
                e.Handled = true;
                break;
        }
    }

    private void IPhoneSelectAllButton_Click(object sender, RoutedEventArgs e) => IPhoneSelectAllMenu.IsOpen = !IPhoneSelectAllMenu.IsOpen;

    private void IPhoneMenuItem_Click(object sender, RoutedEventArgs e) => IPhoneSelectAllMenu.IsOpen = false;

    /// <summary>The slider was let go (or moved with the keyboard): the size is kept for next time.</summary>
    private void IPhoneTileSize_Committed(object sender, RoutedEventArgs e) => viewModel?.SaveIPhoneTileSize();

    private static T? FindChild<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                return match;
            }

            if (FindChild<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }
}
