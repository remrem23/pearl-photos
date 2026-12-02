using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

/// <summary>Report a problem (T112): the window of <see cref="ReportProblemDialogViewModel"/>. Esc and the close button close it.</summary>
public partial class ReportProblemWindow : Window
{
    public ReportProblemWindow(ReportProblemDialogViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
    }

    public ReportProblemDialogViewModel ViewModel { get; }

    private void Window_Loaded(object sender, RoutedEventArgs e) => ReportProblemText.Focus();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}

/// <summary>Shows the Report a problem window (tests replace it).</summary>
public interface IReportProblemDialogService
{
    void Show(ReportProblemDialogViewModel viewModel);
}

public sealed class ReportProblemDialogService : IReportProblemDialogService
{
    public void Show(ReportProblemDialogViewModel viewModel) => PearlDialogScrim.ShowModal(new ReportProblemWindow(viewModel));
}
