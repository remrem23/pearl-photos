using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

public partial class DiagnosticExportWindow : Window
{
    public DiagnosticExportWindow(DiagnosticExportDialogViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => CancelButton.Focus();

    private void Export_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
