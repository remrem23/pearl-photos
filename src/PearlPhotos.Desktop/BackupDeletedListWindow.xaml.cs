using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

public partial class BackupDeletedListWindow : Window
{
    public BackupDeletedListWindow(BackupDeletedListViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => CloseButton.Focus();

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
