using System.Windows;

namespace PearlPhotos.Desktop;

/// <summary>The title bar's Report a problem button (T112): its label goes when the window is too narrow for it.</summary>
public partial class MainWindow
{
    /// <summary>Below this window width the button shows its icon only (its tooltip says what it does).</summary>
    internal const double ReportProblemLabelMinWindowWidth = 1240;

    private void UpdateReportProblemLabel()
        => ReportProblemLabel.Visibility = ActualWidth >= ReportProblemLabelMinWindowWidth ? Visibility.Visible : Visibility.Collapsed;
}
