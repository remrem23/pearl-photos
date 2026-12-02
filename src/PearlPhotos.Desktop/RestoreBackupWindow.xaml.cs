using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

public partial class RestoreBackupWindow : Window
{
    public RestoreBackupWindow(RestoreBackupDialogViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    /// <summary>Cancel has the focus: Enter and Esc both cancel; only Restore backup goes on.</summary>
    private void Window_Loaded(object sender, RoutedEventArgs e) => CancelButton.Focus();

    private void Restore_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
