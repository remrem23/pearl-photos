using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

public partial class DuplicateRemovalWindow : Window
{
    public DuplicateRemovalWindow(DuplicateRemovalDialogViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    /// <summary>Cancel has the focus: Enter and Esc both cancel; only the red button goes on.</summary>
    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        CancelButton.Focus();
        UpdateRemoveButton();
    }

    /// <summary>T179: an option ticked or unticked: "Remove" works only with one of them ticked (when they show).</summary>
    private void Option_Changed(object sender, RoutedEventArgs e) => UpdateRemoveButton();

    /// <summary>
    /// ↑/↓ (and ←/→) on one option choose the other, as in a radio group: both options show the one Mode, so the arrows
    /// set it and the focus follows (an option that cannot be chosen, the Recycle Bin without one, is skipped).
    /// </summary>
    private void FolderChoice_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right) || DataContext is not DuplicateRemovalDialogViewModel dialog
            || !(RecycleBinOption.IsKeyboardFocusWithin || PearlOnlyOption.IsKeyboardFocusWithin))
        {
            return;
        }

        var next = RecycleBinOption.IsKeyboardFocusWithin ? PearlOnlyOption : RecycleBinOption;
        e.Handled = true;
        if (!next.IsEnabled)
        {
            return;
        }

        dialog.Mode = ReferenceEquals(next, RecycleBinOption) ? PearlPhotos.Storage.DuplicateRemovalMode.WindowsRecycleBin : PearlPhotos.Storage.DuplicateRemovalMode.PearlTrashOnly;
        next.Focus();
    }

    private void UpdateRemoveButton()
    {
        if (RemoveButton is null || RecycleBinOption is null || PearlOnlyOption is null || FolderChoice is null)
        {
            return;
        }

        RemoveButton.IsEnabled = FolderChoice.Visibility != Visibility.Visible || RecycleBinOption.IsChecked == true || PearlOnlyOption.IsChecked == true;
    }

    private void Remove_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
