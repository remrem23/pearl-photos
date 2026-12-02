using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace PearlPhotos.Desktop.Views;

public partial class DuplicatesView : UserControl
{
    private LibraryShellViewModel? viewModel;

    public DuplicatesView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as LibraryShellViewModel);
    }

    private void Attach(LibraryShellViewModel? next)
    {
        if (viewModel is not null)
        {
            viewModel.DuplicateGroupFocusRequested -= OnGroupFocusRequested;
        }

        viewModel = next;
        if (viewModel is not null)
        {
            viewModel.DuplicateGroupFocusRequested += OnGroupFocusRequested;
        }
    }

    /// <summary>The keyboard's group comes into view.</summary>
    private void OnGroupFocusRequested(object? sender, DuplicateGroupViewModel group)
        => DuplicateGroupList.ScrollIntoView(group);

    /// <summary>↑/↓, ←/→, Space, Enter and Delete on the page (not while a field or the sort list has the keys).</summary>
    private void DuplicatesView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (viewModel is null || e.OriginalSource is TextBox or ComboBox or ComboBoxItem || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        if (viewModel.HandleDuplicatesKey(e.Key))
        {
            e.Handled = true;
            if (!DuplicateGroupList.IsKeyboardFocusWithin)
            {
                DuplicateGroupList.Focus();
            }
        }
    }

    /// <summary>The next page of groups when the list nears its end.</summary>
    private void DuplicateGroupList_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (viewModel is { HasMoreDuplicateGroups: true } && e.ExtentHeight > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 600)
        {
            _ = viewModel.LoadMoreDuplicateGroupsAsync();
        }
    }

    /// <summary>
    /// T180: a click on a row, not on its buttons: its tick on or off; Shift+click ticks every row from the last one clicked.
    /// </summary>
    private void DuplicateRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (viewModel is null || sender is not FrameworkElement { DataContext: DuplicateGroupViewModel group })
        {
            return;
        }

        for (var source = e.OriginalSource as DependencyObject; source is not null && !ReferenceEquals(source, sender); source = System.Windows.Media.VisualTreeHelper.GetParent(source))
        {
            if (source is ButtonBase)
            {
                return;
            }
        }

        viewModel.PickDuplicateGroup(group, range: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        e.Handled = true;
    }

    /// <summary>A copy's ⋯: Open, Show in Explorer, Remove this copy… (the commands are the page's; the copy is the Tag).</summary>
    private void CopyMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DuplicateCopyViewModel } button || TryFindResource("DuplicateCopyMenu") is not ContextMenu menu)
        {
            return;
        }

        menu.DataContext = viewModel;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }
}
