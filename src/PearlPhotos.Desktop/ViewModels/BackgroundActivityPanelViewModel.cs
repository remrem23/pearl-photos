using System.Collections.ObjectModel;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T128: what Pearl is doing in the background, said where the person looks (the card at the bottom of the sidebar:
/// the main work and "N more"), and in the panel "What Pearl is doing now" it opens: each work on a line with how far it
/// is, about how long is left, and the file it is on when it is stuck; Pause all / Resume. Nothing going on: "Pearl isn't
/// doing anything". The work comes from an <see cref="IBackgroundActivityFeed"/> (the Platform's, or the shell's own
/// until then); its Changed may come from any thread.
/// </summary>
public sealed class BackgroundActivityPanelViewModel : ObservableObject
{
    private readonly Func<string> idleText;
    private readonly Func<double> idleFraction;
    private readonly Func<string> idleTip;
    private IBackgroundActivityFeed? feed;
    private SynchronizationContext? context;
    private int refreshQueued;
    private bool isOpen;
    private ICommand? pauseResumeCommand;
    private ICommand? toggleCommand;

    /// <param name="idleText">The card's line when nothing goes on (the storage line).</param>
    /// <param name="idleFraction">The card's bar then (the drive's used share).</param>
    /// <param name="idleTip">T174: the idle line's tooltip (which drive it is), empty for none.</param>
    public BackgroundActivityPanelViewModel(Func<string> idleText, Func<double> idleFraction, Func<string>? idleTip = null)
    {
        this.idleTip = idleTip ?? (() => "");
        this.idleText = idleText ?? throw new ArgumentNullException(nameof(idleText));
        this.idleFraction = idleFraction ?? throw new ArgumentNullException(nameof(idleFraction));
    }

    /// <summary>The work, the main one first.</summary>
    public ObservableCollection<BackgroundActivityRowViewModel> Items { get; } = [];

    public bool HasActivity => Items.Count > 0;

    public bool IsEmpty => Items.Count == 0;

    public string Title => Strings.Activity_PanelTitle;

    public string NothingText => Strings.Activity_Nothing;

    /// <summary>The card's words: the main work's title, or the storage line when nothing goes on.</summary>
    public string CardLabel => Items.FirstOrDefault() is { } main ? main.Title : idleText();

    /// <summary>T174: the line's tooltip when it is the storage line ("The drive where Pearl puts new photos").</summary>
    public string? CardTip => HasActivity || idleTip() is not { Length: > 0 } tip ? null : tip;

    /// <summary>The card's count ("12 400 of 62 544"), or nothing.</summary>
    /// <summary>"17 900 of 48 189"; the backups' line ends with the time left once known (T114: " · 4 h left").</summary>
    public string CardCount => Items.FirstOrDefault() is { } main ? main.CountText + main.BackupLeftText : "";

    public bool HasCardCount => CardCount.Length > 0;

    /// <summary>"2 more" when more than one work goes on.</summary>
    public string MoreText => Items.Count > 1 ? PearlText.Format(Strings.Activity_More, Items.Count - 1) : "";

    public bool HasMore => Items.Count > 1;

    public double CardFraction => Items.FirstOrDefault() is { HasTotal: true } main ? main.Fraction : HasActivity ? 0 : idleFraction();

    /// <summary>Some work is paused: the button resumes.</summary>
    public bool IsPaused => Items.Any(item => item.IsPaused);

    public string PauseResumeText => IsPaused ? Strings.Activity_ResumeAll : Strings.Activity_PauseAll;

    public ICommand PauseResumeCommand => pauseResumeCommand ??= new RelayCommand(_ =>
    {
        if (feed is null)
        {
            return;
        }

        if (IsPaused)
        {
            feed.ResumeAll();
        }
        else
        {
            feed.PauseAll();
        }

        Refresh();
    }, () => HasActivity);

    public bool IsOpen
    {
        get => isOpen;
        set
        {
            if (SetProperty(ref isOpen, value) && value)
            {
                Refresh();
            }
        }
    }

    public ICommand ToggleCommand => toggleCommand ??= new RelayCommand(_ => IsOpen = !IsOpen);

    /// <summary>Shows this feed's work from now on (the old one is let go).</summary>
    public void Attach(IBackgroundActivityFeed? source)
    {
        if (feed is not null)
        {
            feed.Changed -= Feed_Changed;
        }

        feed = source;
        context = SynchronizationContext.Current;
        if (feed is not null)
        {
            feed.Changed += Feed_Changed;
        }

        Refresh();
    }

    /// <summary>Reads the feed again (on the thread the panel was attached on).</summary>
    public void Refresh()
    {
        Interlocked.Exchange(ref refreshQueued, 0);
        var now = feed?.Snapshot() ?? [];
        for (var index = 0; index < now.Count; index++)
        {
            if (index < Items.Count && Items[index].Kind == now[index].Kind)
            {
                Items[index].Update(now[index]);
            }
            else if (index < Items.Count)
            {
                Items[index] = new BackgroundActivityRowViewModel(now[index]);
            }
            else
            {
                Items.Add(new BackgroundActivityRowViewModel(now[index]));
            }
        }

        while (Items.Count > now.Count)
        {
            Items.RemoveAt(Items.Count - 1);
        }

        foreach (var name in new[]
                 {
                     nameof(HasActivity), nameof(IsEmpty), nameof(CardLabel), nameof(CardTip), nameof(CardCount), nameof(HasCardCount), nameof(MoreText),
                     nameof(HasMore), nameof(CardFraction), nameof(IsPaused), nameof(PauseResumeText)
                 })
        {
            OnPropertyChanged(name);
        }

        (pauseResumeCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>The idle line (storage) changed: the card says it again.</summary>
    internal void RefreshIdle()
    {
        OnPropertyChanged(nameof(CardLabel));
        OnPropertyChanged(nameof(CardTip));
        OnPropertyChanged(nameof(CardFraction));
    }

    private void Feed_Changed(object? sender, EventArgs e)
    {
        // Many changes in a row make one refresh.
        if (Interlocked.Exchange(ref refreshQueued, 1) == 1)
        {
            return;
        }

        if (context is null || context == SynchronizationContext.Current)
        {
            Refresh();
        }
        else
        {
            context.Post(_ => Refresh(), null);
        }
    }
}

/// <summary>One work on the panel: its title, "N of M", about how long is left, paused, and the file it is stuck on.</summary>
public sealed class BackgroundActivityRowViewModel : ObservableObject
{
    private BackgroundActivity activity;

    public BackgroundActivityRowViewModel(BackgroundActivity activity) => this.activity = activity;

    public string Kind => activity.Kind;

    public string Title => activity.Title;

    public bool HasTotal => activity.Total > 0;

    public string CountText => HasTotal
        ? PearlText.Format(Strings.Library_CountOfTotal, Math.Min(activity.Done, activity.Total), activity.Total)
        : activity.Done > 0 ? PearlText.Format(Strings.Activity_DoneSoFar, activity.Done) : "";

    /// <summary>T114: " · 4 h left" for the photo backups (the card's short line); empty for other work.</summary>
    public string BackupLeftText => BackupTrayText.SidebarLeft(activity);

    public double Fraction => HasTotal ? Math.Clamp(activity.Done / (double)activity.Total, 0, 1) : 0;

    public bool IsIndeterminate => !HasTotal && !activity.IsPaused;

    public string RemainingText => activity.IsPaused ? Strings.Activity_Paused : FormatRemaining(activity.Remaining);

    public bool HasRemaining => RemainingText.Length > 0;

    public bool IsPaused => activity.IsPaused;

    public string CurrentItemText => string.IsNullOrWhiteSpace(activity.CurrentItem) ? "" : PearlText.Format(Strings.Activity_CurrentItem, activity.CurrentItem);

    public bool HasCurrentItem => CurrentItemText.Length > 0;

    internal void Update(BackgroundActivity next)
    {
        activity = next;
        foreach (var name in new[]
                 {
                     nameof(Title), nameof(HasTotal), nameof(CountText), nameof(Fraction), nameof(IsIndeterminate), nameof(RemainingText),
                     nameof(HasRemaining), nameof(IsPaused), nameof(CurrentItemText), nameof(HasCurrentItem)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>"less than a minute left", "about 5 min left", "about 2 h 10 min left"; nothing when it can't be said.</summary>
    internal static string FormatRemaining(TimeSpan? remaining)
    {
        if (remaining is not { } left || left < TimeSpan.Zero)
        {
            return "";
        }

        if (left < TimeSpan.FromMinutes(1))
        {
            return Strings.Activity_LeftLessThanMinute;
        }

        var minutes = (int)Math.Round(left.TotalMinutes);
        return minutes < 60
            ? PearlText.Format(Strings.Activity_LeftMinutes, minutes)
            : PearlText.Format(Strings.Activity_LeftHours, minutes / 60, minutes % 60);
    }
}
