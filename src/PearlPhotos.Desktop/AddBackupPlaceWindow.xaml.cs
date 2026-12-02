using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

public partial class AddBackupPlaceWindow : Window
{
    private readonly AddBackupPlaceViewModel viewModel;

    public AddBackupPlaceWindow(AddBackupPlaceViewModel viewModel)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        DataContext = viewModel;
        viewModel.Started += OnStarted;
        Closed += (_, _) => viewModel.Started -= OnStarted;
    }

    /// <summary>Start copying worked: the window closes; the place shows in the list with its progress.</summary>
    private void OnStarted(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            return;
        }

        try
        {
            DialogResult = true;
        }
        catch (InvalidOperationException)
        {
            // Shown without ShowDialog (pictures): closed instead.
            Close();
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => ChooseBackupFolderButton.Focus();

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
