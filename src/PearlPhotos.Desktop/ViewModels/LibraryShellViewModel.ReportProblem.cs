using System.Windows.Input;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>
/// "Report a problem" (T112, D33): the button in the window's title bar, on every page, opens the window where the person
/// writes what happened and can send a report to the developer themselves.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    // What the person writes and the report: ProblemReports (T110's ProblemReportService, LibraryHealthPage.cs).
    private ICommand? reportProblemCommand;

    /// <summary>Shows the window (tests set their own).</summary>
    internal IReportProblemDialogService ReportProblemDialogs { get; set; } = new ReportProblemDialogService();

    /// <summary>Opens a web link in the person's browser; a no-op unless the interactive app sets it.</summary>
    public Action<string> OpenLink { get; set; } = _ => { };

    /// <summary>
    /// T175: "Support the author" (Settings' Pearl Photos card, the "?" menu): the support page in the person's browser,
    /// in Pearl's language. Pearl itself goes nowhere on the internet: the person opens a page.
    /// </summary>
    public ICommand SupportAuthorCommand => supportAuthorCommand ??= new RelayCommand(_ => OpenLink(UpdateChecker.SupportPageFor(PearlPhotos.Core.Localization.PearlLanguage.Current)));

    private ICommand? supportAuthorCommand;

    public ICommand ReportProblemCommand => reportProblemCommand ??= new RelayCommand(_ => OpenReportProblem());

    /// <summary>The window opened last (tests).</summary>
    internal ReportProblemDialogViewModel? LastReportProblemDialog { get; private set; }

    /// <summary>Where the person is, kept with what they write: the page (and the section of All Photos, Settings…).</summary>
    internal string ProblemSection
        => IsSetupMode ? "Setup"
            : string.Equals(CurrentPage, ActiveNavigation, StringComparison.Ordinal) ? CurrentPage
            : $"{CurrentPage} / {ActiveNavigation}";

    private void OpenReportProblem()
    {
        var dialog = new ReportProblemDialogViewModel(ProblemReports, ProblemSection, assetFileActionService.RevealInExplorer, OpenLink);
        LastReportProblemDialog = dialog;
        ReportProblemDialogs.Show(dialog);
    }
}
