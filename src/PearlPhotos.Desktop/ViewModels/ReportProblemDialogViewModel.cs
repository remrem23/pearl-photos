using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// "Report a problem" (T112, D33): the person describes what happened and saves it (as often as they like); "Send to the
/// developer" builds the report, shows the file in Explorer and opens the developer's Telegram bot, where the person drags
/// the file. Pearl itself sends nothing, so nothing breaks without the internet.
/// </summary>
public sealed class ReportProblemDialogViewModel : ObservableObject
{
    public const string BotLink = "https://t.me/PearlPhotosBot";

    private readonly IProblemReportService service;
    private readonly string section;
    private readonly Action<string> revealFile;
    private readonly Action<string> openLink;
    private readonly AsyncRelayCommand saveCommand;
    private readonly AsyncRelayCommand sendCommand;
    private string text = "";
    private string status = "";
    private bool isWorking;

    /// <param name="section">The section of the app the person is in (kept with what they write).</param>
    /// <param name="revealFile">Shows a file selected in Explorer.</param>
    /// <param name="openLink">Opens a web link in the person's browser.</param>
    public ReportProblemDialogViewModel(IProblemReportService service, string section, Action<string> revealFile, Action<string> openLink)
    {
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.section = section ?? "";
        this.revealFile = revealFile ?? throw new ArgumentNullException(nameof(revealFile));
        this.openLink = openLink ?? throw new ArgumentNullException(nameof(openLink));
        saveCommand = new AsyncRelayCommand(SaveAsync, () => !IsWorking && HasText);
        sendCommand = new AsyncRelayCommand(SendAsync, () => !IsWorking);
    }

    public string Title => Strings.Shell_ReportProblem;

    public string Prompt => Strings.ReportProblem_Prompt;

    public string Hint => Strings.ReportProblem_Hint;

    public string SendHint => Strings.ReportProblem_SendHint;

    public string Text
    {
        get => text;
        set
        {
            if (SetProperty(ref text, value ?? ""))
            {
                OnPropertyChanged(nameof(HasText));
                OnPropertyChanged(nameof(IsHintVisible));
                saveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    /// <summary>The hint shows in the empty box.</summary>
    public bool IsHintVisible => Text.Length == 0;

    /// <summary>What happened last: saved, the report is ready, or what went wrong.</summary>
    public string Status
    {
        get => status;
        private set
        {
            if (SetProperty(ref status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => Status.Length > 0;

    public bool IsWorking
    {
        get => isWorking;
        private set
        {
            if (SetProperty(ref isWorking, value))
            {
                saveCommand.RaiseCanExecuteChanged();
                sendCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public ICommand SaveCommand => saveCommand;

    public ICommand SendCommand => sendCommand;

    /// <summary>The path of the last report built (tests).</summary>
    internal string? LastReportPath { get; private set; }

    internal Task SaveAsync() => RunAsync(async () =>
    {
        if (!HasText)
        {
            return;
        }

        await service.SaveFeedbackAsync(Text, section).ConfigureAwait(true);
        Text = "";
        Status = Strings.ReportProblem_Saved;
    });

    /// <summary>
    /// What is in the box is saved first, so it goes with the report (T115: the owner wrote, pressed Send, and the box
    /// emptied at once, before the report was even gathered: it looked as if the description had been thrown away). The
    /// box now empties only once the report holds it, and the status says so. An empty box sends too (the logs help),
    /// with a word asking for a description.
    /// </summary>
    internal Task SendAsync() => RunAsync(async () =>
    {
        var note = HasText ? Text : null;
        if (note is not null)
        {
            await service.SaveFeedbackAsync(note, section).ConfigureAwait(true);
        }

        var report = await service.BuildReportAsync().ConfigureAwait(true);
        LastReportPath = report;
        if (note is not null && Text == note)
        {
            Text = "";
        }

        revealFile(report);
        var ready = PearlText.Format(note is null ? Strings.ReportProblem_ReadyNoNote : Strings.ReportProblem_ReadyWithNote, System.IO.Path.GetFileName(report), SendHint);
        try
        {
            openLink(BotLink);
            Status = ready;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No browser could be started: the file is ready all the same, and the link can be opened by hand.
            Status = PearlText.Format(Strings.ReportProblem_ReadyOpenBot, System.IO.Path.GetFileName(report), BotLink);
        }
    });

    private async Task RunAsync(Func<Task> work)
    {
        IsWorking = true;
        try
        {
            await work().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status = PearlText.Format(Strings.ReportProblem_Failed, ex.Message);
        }
        finally
        {
            IsWorking = false;
        }
    }
}
