using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

public partial class MissingItemsWindow : Window
{
    public MissingItemsWindow(MissingItemsDialogViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    /// <summary>Cancel has the focus: Enter and Esc both cancel; only the red button goes on.</summary>
    private void Window_Loaded(object sender, RoutedEventArgs e) => CancelButton.Focus();

    private void Remove_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    /// <summary>"Backups": nothing is removed; Settings → Backups opens behind the dialog.</summary>
    private void Backups_Click(object sender, RoutedEventArgs e)
    {
        ((MissingItemsDialogViewModel)DataContext).OpenBackupsRequested = true;
        DialogResult = false;
    }

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
