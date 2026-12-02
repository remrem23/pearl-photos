using System.Collections.ObjectModel;
using System.Windows.Input;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// The iPhone page's help (texts: docs/pm/IPHONE_HELP_RU.md and IPHONE_HELP_EN.md, approved by the owner).
/// <list type="bullet">
/// <item>T139: when the iPhone showed Pearl only part of its photos, a red bar across the top of the page says so, how
/// much was shown when it is known, and what to do, step by step (with locking the iPhone); it stays while the problem
/// is there, and the import's result says it too. When Pearl thinks the photos are only in iCloud (T140, a signal from
/// Media), the bar says that instead of asking to reconnect.</item>
/// <item>T141: "Not every photo? What to check": the four reasons, each with how to tell, what to do and a button where
/// one helps, and how to compare the numbers. Always there; it opens by itself on the point a signal points to.</item>
/// <item>T142: "Before your first import": once for each new iPhone, before its first scan; again from the help.</item>
/// </list>
/// The signals Media gives (likely iCloud, JPEG copies, Windows doesn't see the iPhone, a new iPhone, the photo counts)
/// are set here; until Media sets them, the page uses what it knows already (a short list, months not shown, no saved
/// list of the iPhone).
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const string AppleDevicesStoreLink = "ms-windows-store://search/?query=Apple%20Devices";
    private const string FirstTipsSetting = "IPhoneFirstTips";

    private bool iphoneICloudSuspected;
    private bool iphoneJpegCopiesSuspected;
    private bool iphoneWindowsBlindSuspected;
    private bool? iphoneIsNewForTips;
    private int? iphonePhotosShown;
    private int? iphonePhotosExpected;
    private bool isIPhoneHelpOpen;
    private string? iphoneHelpAutoOpenedFor;
    private bool iphoneHelpOpenedByItself;
    private string? iphoneUnknownDeviceId;
    private bool iphoneFirstTipsReopened;
    private bool iphoneFirstTipsClosedThisVisit;
    private bool iphoneFirstTipsDontShow;
    private readonly HashSet<string> iphoneFirstTipsDismissedNow = new(StringComparer.Ordinal);
    private ObservableCollection<IPhoneHelpItemViewModel>? iphoneHelpItems;
    private ICommand? toggleIPhoneHelpCommand;
    private ICommand? showIPhoneFirstTipsCommand;
    private ICommand? iphoneFirstTipsDoneCommand;
    private ICommand? iphoneFirstTipsSkipCommand;

    // Signals (Media sets them; tests too) -----------------------------------------------------------------------------

    /// <summary>T140: the counts stay the same and short: the photos are likely only in iCloud.</summary>
    public bool IPhoneICloudSuspected
    {
        // Media's sign (T140) or a test's.
        get => iphoneICloudSuspected || IsIPhoneProbablyICloud;
        internal set => SetIPhoneSignal(ref iphoneICloudSuspected, value);
    }

    /// <summary>T133: the iPhone gives JPEG copies instead of the originals.</summary>
    public bool IPhoneJpegCopiesSuspected
    {
        // Media's sign: the last import found converted copies (T133).
        get => iphoneJpegCopiesSuspected || HasIPhoneConvertedText;
        internal set => SetIPhoneSignal(ref iphoneJpegCopiesSuspected, value);
    }

    /// <summary>T136: Windows doesn't see the iPhone (no Apple device, no driver) although one seems to be plugged in.</summary>
    public bool IPhoneWindowsBlindSuspected
    {
        // Media's survey of what Windows sees (T136).
        get => iphoneWindowsBlindSuspected || IsIPhoneNotSeenByWindows || IsAppleDriverMissing;
        internal set => SetIPhoneSignal(ref iphoneWindowsBlindSuspected, value);
    }

    /// <summary>T142: tests may say whether the connected iPhone is new (null: the page decides by its saved list, T143).</summary>
    internal bool? IPhoneIsNewForTips
    {
        get => iphoneIsNewForTips;
        set
        {
            iphoneIsNewForTips = value;
            RaiseIPhoneHelpState();
        }
    }

    /// <summary>How many photos the iPhone showed, of how many it has (both known: the bar says "N of about M").</summary>
    internal void SetIPhonePhotoCounts(int? shown, int? expected)
    {
        iphonePhotosShown = shown;
        iphonePhotosExpected = expected;
        RaiseIPhoneHelpState();
    }

    private void SetIPhoneSignal(ref bool field, bool value)
    {
        if (field != value)
        {
            field = value;
            RaiseIPhoneHelpState();
        }
    }

    // T139: the red bar ------------------------------------------------------------------------------------------------

    /// <summary>The iPhone showed only part of its list: a short listing, or months or folders it doesn't show now.</summary>
    public bool IsIPhoneListShort => iphoneWait == IPhoneWait.Replug || iphoneHidden is { Paths.Count: > 0 };

    /// <summary>The bar is on the page while the iPhone is there (or its list or the import's result is on screen).</summary>
    public bool IsIPhoneProblemBannerVisible
        => HasLibrary && (IPhoneICloudSuspected || IsIPhoneListShort)
           && (HasIPhoneDevices || IsIPhoneGridVisible || HasIPhoneImportCompleted);

    public bool IsIPhoneProblemICloud => IPhoneICloudSuspected;

    public string IPhoneProblemTitle => IPhoneICloudSuspected ? Strings.IPhoneBanner_ICloudTitle : Strings.IPhoneBanner_NotAllTitle;

    /// <summary>"Shown: 650 of about 1,000 photos", or of the months or folders Pearl has seen; empty when not known.</summary>
    public string IPhoneProblemShownText
    {
        get
        {
            if (iphonePhotosShown is { } shown && iphonePhotosExpected is { } expected && expected > shown)
            {
                return PearlText.Format(Strings.IPhoneBanner_ShownPhotos, shown, expected);
            }

            if (iphoneHidden is { Paths.Count: > 0 } hidden)
            {
                return PearlText.Format(IPhoneKeepsMonths ? Strings.IPhoneBanner_ShownMonths : Strings.IPhoneBanner_ShownFolders, hidden.Shown, hidden.Shown + hidden.Paths.Count);
            }

            return "";
        }
    }

    public bool HasIPhoneProblemShownText => IPhoneProblemShownText.Length > 0;

    /// <summary>Before the steps: why (iCloud), or "Do this, in order:".</summary>
    public string IPhoneProblemIntro => IPhoneICloudSuspected ? Strings.IPhoneHelp_ICloudWhy : Strings.IPhoneBanner_NotAllText;

    /// <summary>The numbered steps: reconnect with locking (the owner's), or keep the originals on the phone (iCloud).</summary>
    public IReadOnlyList<string> IPhoneProblemSteps => Numbered(IPhoneICloudSuspected ? Strings.IPhoneHelp_ICloudSteps : Strings.IPhoneHelp_ListSteps);

    // T141: "Not every photo? What to check" ----------------------------------------------------------------------------

    public ObservableCollection<IPhoneHelpItemViewModel> IPhoneHelpItems => iphoneHelpItems ??= CreateIPhoneHelpItems();

    public IReadOnlyList<string> IPhoneHelpCompareLines => Lines(Strings.IPhoneHelp_CompareLines);

    public bool IsIPhoneHelpOpen
    {
        get => isIPhoneHelpOpen;
        set => SetProperty(ref isIPhoneHelpOpen, value);
    }

    public ICommand ToggleIPhoneHelpCommand => toggleIPhoneHelpCommand ??= new RelayCommand(_ =>
    {
        iphoneHelpOpenedByItself = false;
        IsIPhoneHelpOpen = !IsIPhoneHelpOpen;
    });

    /// <summary>The point a signal points to (null: none).</summary>
    internal string? IPhoneHelpSignal
        => IPhoneICloudSuspected ? IPhoneHelpItemViewModel.ICloud
            : IsIPhoneListShort ? IPhoneHelpItemViewModel.List
            : IPhoneJpegCopiesSuspected ? IPhoneHelpItemViewModel.Copies
            : IPhoneWindowsBlindSuspected ? IPhoneHelpItemViewModel.Windows
            : null;

    private ObservableCollection<IPhoneHelpItemViewModel> CreateIPhoneHelpItems() =>
    [
        new(IPhoneHelpItemViewModel.ICloud, Strings.IPhoneHelp_ICloudTitle, Strings.IPhoneHelp_ICloudTell, Strings.IPhoneHelp_ICloudWhy,
            Numbered(Strings.IPhoneHelp_ICloudSteps), Strings.IPhone_ScanAgain, ScanIPhoneCommand),
        new(IPhoneHelpItemViewModel.List, Strings.IPhoneHelp_ListTitle, Strings.IPhoneHelp_ListTell, null,
            Numbered(Strings.IPhoneHelp_ListSteps), Strings.IPhone_ScanAgain, ScanIPhoneCommand),
        new(IPhoneHelpItemViewModel.Copies, Strings.IPhoneHelp_CopiesTitle, Strings.IPhoneHelp_CopiesTell, null,
            Lines(Strings.IPhoneHelp_CopiesSteps), null, null),
        new(IPhoneHelpItemViewModel.Windows, Strings.IPhoneHelp_WindowsTitle, Strings.IPhoneHelp_WindowsTell, null,
            Numbered(Strings.IPhoneHelp_WindowsSteps), Strings.IPhoneHelp_OpenStore, new RelayCommand(_ => OpenLink(AppleDevicesStoreLink)))
    ];

    /// <summary>
    /// A new signal opens the help on its point (once per signal: closing it again is the person's choice). T161: not while
    /// the red bar is on the page: it already says the same steps, and both open left no room for the list on a low
    /// screen. The help stays one line then, its point ready for a click; one it opened by itself closes.
    /// </summary>
    private void AutoOpenIPhoneHelp()
    {
        var signal = IPhoneHelpSignal;
        if (signal is null || signal == iphoneHelpAutoOpenedFor)
        {
            iphoneHelpAutoOpenedFor = signal;
            CloseIPhoneHelpForTheBar();
            return;
        }

        iphoneHelpAutoOpenedFor = signal;
        foreach (var item in IPhoneHelpItems)
        {
            item.IsExpanded = item.Key == signal;
        }

        if (IsIPhoneProblemBannerVisible)
        {
            CloseIPhoneHelpForTheBar();
            return;
        }

        iphoneHelpOpenedByItself = true;
        IsIPhoneHelpOpen = true;
    }

    private void CloseIPhoneHelpForTheBar()
    {
        if (IsIPhoneProblemBannerVisible && iphoneHelpOpenedByItself)
        {
            iphoneHelpOpenedByItself = false;
            IsIPhoneHelpOpen = false;
        }
    }

    // T142: "Before your first import" ----------------------------------------------------------------------------------

    private string? ConnectedIPhoneId => IPhoneDevices.FirstOrDefault()?.Device.DeviceId;

    /// <summary>
    /// The connected iPhone is new to Pearl: this library has no saved list of it (T143: the one rule; Beta 5 also had
    /// Media's second copy of it, merged here).
    /// </summary>
    private bool IsConnectedIPhoneNew
        => ConnectedIPhoneId is { } id && (iphoneIsNewForTips ?? string.Equals(iphoneUnknownDeviceId, id, StringComparison.Ordinal));

    private bool IsFirstTipsDismissed(string id)
        => iphoneFirstTipsDismissedNow.Contains(id) || appSettings.IPhoneFirstTipsDismissed.Contains(id, StringComparer.Ordinal);

    /// <summary>The card: a new iPhone, before its first scan, not skipped; or opened again from the help.</summary>
    public bool IsIPhoneFirstTipsVisible
        => HasLibrary && ConnectedIPhoneId is { } id && !IsIPhoneScanning && !IsIPhoneImportInProgress
           && (iphoneFirstTipsReopened
               || (IsConnectedIPhoneNew && !hasIPhoneScanAttempted && !iphoneFirstTipsClosedThisVisit && !IsFirstTipsDismissed(id)
                   && IPhoneImportState is IPhoneImportState.ReadyToScan or IPhoneImportState.NotReady));

    /// <summary>The start's button hides while the card is there: its Done does the same, and a state has one main button.</summary>
    public bool IsIPhoneStartButtonVisible => !IsIPhoneFirstTipsVisible;

    public bool IPhoneFirstTipsDontShow
    {
        get => iphoneFirstTipsDontShow;
        set => SetProperty(ref iphoneFirstTipsDontShow, value);
    }

    public ICommand ShowIPhoneFirstTipsCommand => showIPhoneFirstTipsCommand ??= new RelayCommand(_ =>
    {
        iphoneFirstTipsReopened = true;
        RaiseIPhoneHelpState();
    });

    /// <summary>Done — scan the iPhone: the card goes, the scan starts (and "don't show again" is kept when ticked).</summary>
    public ICommand IPhoneFirstTipsDoneCommand => iphoneFirstTipsDoneCommand ??= new RelayCommand(_ =>
    {
        CloseIPhoneFirstTips(remember: IPhoneFirstTipsDontShow);
        if (ScanIPhoneCommand.CanExecute(null))
        {
            ScanIPhoneCommand.Execute(null);
        }
    });

    /// <summary>Skip: the card goes and is not shown for this iPhone again.</summary>
    public ICommand IPhoneFirstTipsSkipCommand => iphoneFirstTipsSkipCommand ??= new RelayCommand(_ => CloseIPhoneFirstTips(remember: true));

    private void CloseIPhoneFirstTips(bool remember)
    {
        iphoneFirstTipsReopened = false;
        iphoneFirstTipsClosedThisVisit = true;
        if (remember && ConnectedIPhoneId is { } id && iphoneFirstTipsDismissedNow.Add(id))
        {
            SaveUserSetting(FirstTipsSetting, settings => settings with
            {
                IPhoneFirstTipsDismissed = settings.IPhoneFirstTipsDismissed.Append(id).Distinct(StringComparer.Ordinal).ToList()
            });
        }

        RaiseIPhoneHelpState();
    }

    /// <summary>Pearl found no saved list of this iPhone when it was detected: a new iPhone (until Media says).</summary>
    private void NoteIPhoneUnknown(string deviceId)
    {
        iphoneUnknownDeviceId = deviceId;
        iphoneFirstTipsClosedThisVisit = false;
        RaiseIPhoneHelpState();
    }

    // Shared -----------------------------------------------------------------------------------------------------------

    private void RaiseIPhoneHelpState()
    {
        foreach (var name in new[]
                 {
                     nameof(IsIPhoneListShort), nameof(IsIPhoneProblemBannerVisible), nameof(IsIPhoneProblemICloud), nameof(IPhoneProblemTitle),
                     nameof(IPhoneProblemShownText), nameof(HasIPhoneProblemShownText), nameof(IPhoneProblemIntro), nameof(IPhoneProblemSteps),
                     nameof(IsIPhoneFirstTipsVisible), nameof(IsIPhoneStartButtonVisible), nameof(IsIPhoneAboutCompareInLine)
                 })
        {
            OnPropertyChanged(name);
        }

        AutoOpenIPhoneHelp();
    }

    private static IReadOnlyList<string> Lines(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IReadOnlyList<string> Numbered(string text)
        => Lines(text).Select((line, index) => $"{index + 1}. {line}").ToList();
}

/// <summary>One point of "Not every photo? What to check": how to tell, why, what to do, and a button where one helps.</summary>
public sealed class IPhoneHelpItemViewModel(string key, string title, string tell, string? why, IReadOnlyList<string> steps, string? actionText, ICommand? action)
    : ObservableObject
{
    public const string ICloud = "icloud";
    public const string List = "list";
    public const string Copies = "copies";
    public const string Windows = "windows";

    private bool isExpanded;

    public string Key => key;

    public string Title => title;

    public string Tell => tell;

    public string? Why => why;

    public bool HasWhy => !string.IsNullOrEmpty(why);

    public IReadOnlyList<string> Steps => steps;

    public string? ActionText => actionText;

    public ICommand? Action => action;

    public bool HasAction => action is not null;

    public bool IsExpanded
    {
        get => isExpanded;
        set => SetProperty(ref isExpanded, value);
    }

    public ICommand ToggleCommand => new RelayCommand(_ => IsExpanded = !IsExpanded);
}
