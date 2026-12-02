using System.Windows;

namespace PearlPhotos.Desktop;

public sealed class ViewerWindowService : IViewerWindowService
{
    public void ShowViewer(ViewerViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        var window = new ViewerWindow
        {
            DataContext = viewModel,
            Owner = Application.Current?.MainWindow
        };
        viewModel.CloseRequested += (_, _) => window.Close();
        window.Closed += (_, _) => viewModel.NotifyClosed();
        window.Show();
    }
}
