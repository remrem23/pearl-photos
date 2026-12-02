using System.Windows;
using System.Windows.Input;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public partial class AlbumPickerWindow : Window
{
    private readonly AlbumPickerViewModel viewModel;

    public AlbumPickerWindow(IReadOnlyList<AlbumSummary> albums)
    {
        InitializeComponent();
        viewModel = new AlbumPickerViewModel(albums);
        DataContext = viewModel;
    }

    public AlbumSelection? Selection { get; private set; }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (!viewModel.CanSubmit)
        {
            return;
        }

        Selection = viewModel.CreateSelection();
        DialogResult = true;
    }

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
