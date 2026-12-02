using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop.Views;

/// <summary>T203: the "Detailed maps" window (<see cref="CountryMapsViewModel"/>), over Pearl's window.</summary>
public partial class CountryMapsWindow : Window
{
    public CountryMapsWindow(CountryMapsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    /// <summary>Shows the window over Pearl's main window until it is closed (downloads go on after it).</summary>
    public static void ShowOver(CountryMapsViewModel viewModel)
    {
        var window = new CountryMapsWindow(viewModel);
        if (Application.Current?.MainWindow is { IsVisible: true } owner && !ReferenceEquals(owner, window))
        {
            window.Owner = owner;
        }

        window.ShowDialog();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
