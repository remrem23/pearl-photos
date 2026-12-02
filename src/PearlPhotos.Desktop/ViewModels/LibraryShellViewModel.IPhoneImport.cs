using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// iPhone Import's states (T32b), in the order a person goes through them. The page shows one at a time; each has at
/// most one primary button.
/// </summary>
public enum IPhoneImportState
{
    /// <summary>No iPhone: how to connect one, and Check for iPhone.</summary>
    NotConnected,

    /// <summary>An iPhone is connected but locked, not trusted or not sharing its photos: Check again.</summary>
    NotReady,

    /// <summary>A usable iPhone: Scan iPhone (nothing is copied while Pearl looks).</summary>
    ReadyToScan,

    /// <summary>Pearl is looking at the iPhone (read only): a moving bar, the time so far, and Stop.</summary>
    Scanning,

    /// <summary>The scan failed, ran out of time, or found nothing: what happened, and Scan again.</summary>
    ScanFailed,

    /// <summary>The scan's items in a grid: choose (nothing is chosen for you), choose where to save, then Import.</summary>
    Reviewed,

    /// <summary>Copying: the progress, the last photos copied, and Stop.</summary>
    Importing,

    /// <summary>The result: what was imported where, what failed and why, the photos, and the ways on.</summary>
    Done
}

/// <summary>The colour of the showcase's status chip: green (ready, done), amber (wait or act), grey (no iPhone).</summary>
public enum IPhoneStatusTone
{
    Good,
    Wait,
    Off,

    /// <summary>The iPhone is being checked (T73d): nothing is wrong, nothing is finished.</summary>
    Checking
}

public sealed partial class LibraryShellViewModel
{
    private readonly Dictionary<string, string> iphoneLivePartners = new(StringComparer.Ordinal);
    private readonly object iphoneResultGate = new();
    private readonly List<string> iphoneResultPaths = [];
    private DateTimeOffset? iphoneScanFinishedAt;
    private DateTimeOffset? iphoneImportFinishedAt;
    private string iphoneLastImportText = "";
    private string iphoneScanningTitle = "";
    private string iphoneNotice = "";
    private bool isIPhoneTroubleOpen;
    private CancellationTokenSource? iphoneImportStop;
    private bool isIPhoneImportStopping;
    private double iphoneImportProgressValue;
    private bool isIPhoneImportProgressIndeterminate = true;
    private string iphoneImportProgressTitle = "";
    private string iphoneResultTitle = "";
    private string iphoneResultSubtitle = "";
    private bool isIPhoneResultPartial;
    private bool isIPhoneResultFailed;
    private string iphoneFailureText = "";
    private bool isIPhoneResultDetailsOpen;
    private string? lastIPhoneImportSessionId;
    private string lastIPhoneImportDeviceName = "iPhone";
    private RelayCommand? iphoneStartCommand;
    private RelayCommand? stopIPhoneCommand;
    private RelayCommand? toggleIPhoneTroubleCommand;
    private RelayCommand? toggleIPhoneResultDetailsCommand;
    private RelayCommand? showIPhoneImportedPhotosCommand;
    private RelayCommand? iphoneImportMoreCommand;
    private IPhonePreviewThumbnailLoader? iphoneThumbnails;
    private bool iphoneLastScanStopped;
    private bool isIPhoneConnectionLost;
    private CancellationTokenSource? iphonePresenceWatch;

    // The running import's items (T34): each selected file's item (a Live Photo's two files are one item), by id and by
    // file name, what the import did with each file so far, and the motion files that are not shown as pictures.
    private readonly object iphoneImportItemsGate = new();
    private Dictionary<string, string> iphoneImportItemById = new(StringComparer.Ordinal);
    private Dictionary<string, string> iphoneImportItemByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IPhoneImportItemStatus> iphoneImportFileStatus = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> iphoneImportMotionNames = new(StringComparer.OrdinalIgnoreCase);

    public IPhoneImportState IPhoneImportState
    {
        get
        {
            if (IsIPhoneImportInProgress)
            {
                return IPhoneImportState.Importing;
            }

            if (HasIPhoneImportCompleted)
            {
                return IPhoneImportState.Done;
            }

            if (IsIPhoneScanInProgress)
            {
                return IPhoneImportState.Scanning;
            }

            if (IsIPhoneScanFailedOrEmpty)
            {
                return IPhoneImportState.ScanFailed;
            }

            if (HasActionableIPhoneSession)
            {
                return IPhoneImportState.Reviewed;
            }

            // On the way to a known iPhone's list the page offers nothing: Scan would read everything again.
            return !HasIPhoneDevices || IsIPhoneBeingTakenIn
                ? IPhoneImportState.NotConnected
                : CanScanIPhone ? IPhoneImportState.ReadyToScan : IPhoneImportState.NotReady;
        }
    }

    public bool IsIPhoneNotConnected => IPhoneImportState == IPhoneImportState.NotConnected;

    public bool IsIPhoneNotReady => IPhoneImportState == IPhoneImportState.NotReady;

    public bool IsIPhoneReadyToScan => IPhoneImportState == IPhoneImportState.ReadyToScan;

    public bool IsIPhoneScanning => IPhoneImportState == IPhoneImportState.Scanning;

    public bool IsIPhoneScanFailed => IPhoneImportState == IPhoneImportState.ScanFailed;

    public bool IsIPhoneReviewed => IPhoneImportState == IPhoneImportState.Reviewed;

    public bool IsIPhoneImporting => IPhoneImportState == IPhoneImportState.Importing;

    public bool IsIPhoneDone => IPhoneImportState == IPhoneImportState.Done;

    /// <summary>A failed or timed-out scan, or one that found nothing to show (a stopped scan is not a failure).</summary>
    private bool IsIPhoneScanFailedOrEmpty
        => HasIPhoneScanAttempted
           && !IsIPhoneScanInProgress
           && (IPhoneScanResultStatus is IPhoneMediaScanStatuses.Failed or IPhoneMediaScanStatuses.TimedOut
               || (IPhoneScanResultStatus is IPhoneMediaScanStatuses.Completed or IPhoneMediaScanStatuses.Partial && IPhoneMediaCandidates.Count == 0));

    /// <summary>The start of the page (not connected, not ready, ready, scan failed): its one button is in the card.</summary>
    public bool IsIPhoneStartVisible => IPhoneImportState is IPhoneImportState.NotConnected or IPhoneImportState.NotReady
        or IPhoneImportState.ReadyToScan or IPhoneImportState.ScanFailed;

    /// <summary>The grid of scanned items: chosen from (Reviewed), dimmed while copying (Importing).</summary>
    public bool IsIPhoneGridVisible => IPhoneImportState is IPhoneImportState.Reviewed or IPhoneImportState.Importing;

    /// <summary>The bar: where a choice is made (Reviewed) or work is running (Scanning, Importing).</summary>
    public bool IsIPhoneBarVisible => IPhoneImportState is IPhoneImportState.Reviewed or IPhoneImportState.Scanning or IPhoneImportState.Importing;

    /// <summary>The small device line (icon, name, status): from a connected iPhone to the import.</summary>
    public bool IsIPhoneDeviceStripVisible => IPhoneImportState is IPhoneImportState.NotReady or IPhoneImportState.ReadyToScan
        or IPhoneImportState.Scanning or IPhoneImportState.Reviewed or IPhoneImportState.Importing;

    public string IPhoneDeviceName => IPhoneDevices.FirstOrDefault()?.DisplayName ?? lastIPhoneImportDeviceName;

    /// <summary>The showcase's large name: the iPhone, or "No iPhone connected".</summary>
    public string IPhoneShowcaseName => IsIPhoneNotConnected ? Strings.IPhone_NoIPhoneConnected : IPhoneDeviceName;

    /// <summary>A long iPhone name inside a sentence: cut in the middle, never through an emoji (T56, W14).</summary>
    private static string ShortDeviceName(string name) => TextFit.ShortenMiddle(name, 32);

    /// <summary>The phone picture is drawn in colour once an iPhone is there (grey and faint before).</summary>
    public bool IsIPhoneShowcaseConnected => !IsIPhoneNotConnected;

    /// <summary>The showcase's status chip: one word or two, and its colour.</summary>
    public string IPhoneShowcaseStatusText => IPhoneImportState switch
    {
        IPhoneImportState.NotConnected => Strings.IPhone_StatusNotConnected,
        IPhoneImportState.NotReady => IPhoneDeviceStatusText,
        IPhoneImportState.Scanning => Strings.IPhone_StatusChecking,
        IPhoneImportState.ScanFailed => Strings.IPhone_StatusScanFailed,
        IPhoneImportState.Reviewed when iphoneWait == IPhoneWait.Disconnected => Strings.IPhone_StatusNotConnected,
        IPhoneImportState.Reviewed when iphoneWait == IPhoneWait.Locked || iphoneQuietRetry => Strings.IPhone_StatusWaiting,
        IPhoneImportState.Reviewed when iphoneWait == IPhoneWait.Replug => Strings.IPhone_StatusNotAllShown,
        IPhoneImportState.Reviewed when IsIPhoneChecking => Strings.IPhone_StatusChecking,
        IPhoneImportState.Reviewed when iphoneCheckEndedEarly => Strings.IPhone_StatusStopped,
        IPhoneImportState.Reviewed when HasIPhoneHiddenFolders => Strings.IPhone_StatusNotAllShown,
        IPhoneImportState.Importing => isIPhoneImportStopping ? Strings.IPhone_Stopping : Strings.IPhone_StatusImporting,
        IPhoneImportState.Done => IPhoneImportOutcome switch
        {
            ImportOutcome.Stopped or ImportOutcome.LostIPhone => Strings.IPhone_StatusImportStopped,
            ImportOutcome.WithProblems => Strings.IPhone_StatusNotAllCopied,
            ImportOutcome.NothingCopied => Strings.IPhone_StatusNothingCopied,
            _ => Strings.IPhone_StatusImportFinished
        },
        _ => Strings.IPhone_StatusReady
    };

    /// <summary>Green only when everything chosen is in the library; a stop is neutral, problems are amber (T55).</summary>
    public IPhoneStatusTone IPhoneShowcaseStatusTone => IPhoneImportState switch
    {
        IPhoneImportState.NotConnected => IPhoneStatusTone.Off,
        IPhoneImportState.Scanning => IPhoneStatusTone.Checking,
        IPhoneImportState.Reviewed when IsIPhoneChecking && iphoneWait == IPhoneWait.None => IPhoneStatusTone.Checking,
        IPhoneImportState.NotReady or IPhoneImportState.ScanFailed or IPhoneImportState.Importing => IPhoneStatusTone.Wait,
        IPhoneImportState.Reviewed when IsIPhoneReadingOn || HasIPhoneHiddenFolders => IPhoneStatusTone.Wait,
        IPhoneImportState.Done when IsIPhoneResultStopped => IPhoneStatusTone.Off,
        IPhoneImportState.Done when IsIPhoneResultProblem => IPhoneStatusTone.Wait,
        _ => IPhoneStatusTone.Good
    };

    /// <summary>
    /// The showcase's small line: the honest status of the scan (Reviewed, Importing; its tooltip says what it means),
    /// "Not scanned yet" (Ready), or when the import finished (Done).
    /// </summary>
    public string IPhoneShowcaseLine => IPhoneImportState switch
    {
        IPhoneImportState.Reviewed or IPhoneImportState.Importing => IPhoneScanStatusLine,
        IPhoneImportState.ReadyToScan => iphoneLastScanStopped ? Strings.IPhone_LastScanStopped : Strings.IPhone_NotScannedYet,
        IPhoneImportState.Done when iphoneImportFinishedAt is { } finished => IsIPhoneResultStopped ? PearlText.Format(Strings.IPhone_StoppedWhen, FormatWhen(finished)) : PearlText.Format(Strings.IPhone_CopiedWhen, FormatWhen(finished)),
        _ => ""
    };

    public bool HasIPhoneShowcaseLine => IPhoneShowcaseLine.Length > 0;

    /// <summary>The line is the scan's status: it has the ⓘ and its tooltip.</summary>
    public bool IsIPhoneShowcaseLineScan => IPhoneImportState is IPhoneImportState.Reviewed or IPhoneImportState.Importing;

    /// <summary>The grid's states (Reviewed, Importing): the device is one line with the numbers, the page has no title (T68).</summary>
    public bool IsIPhoneStatsVisible => IsIPhoneGridVisible;

    /// <summary>Ready: the last import from this iPhone (or the last iPhone import), when there is one.</summary>
    public string IPhoneLastImportText
    {
        get => iphoneLastImportText;
        private set
        {
            if (SetProperty(ref iphoneLastImportText, value))
            {
                OnPropertyChanged(nameof(HasIPhoneLastImport));
            }
        }
    }

    public bool HasIPhoneLastImport => IPhoneLastImportText.Length > 0;

    public bool IsIPhoneDeviceReady => IPhoneDevices.FirstOrDefault()?.CanAttemptScan == true;

    public string IPhoneDeviceStatusText => isIPhoneConnectionLost ? Strings.IPhone_StatusNotConnected : IPhoneDevices.FirstOrDefault()?.AccessStatus switch
    {
        null => Strings.IPhone_StatusNotConnected,
        IPhoneDeviceAccessStatus.Locked => Strings.IPhone_StatusLocked,
        IPhoneDeviceAccessStatus.NotTrusted => Strings.IPhone_StatusNotTrusted,
        IPhoneDeviceAccessStatus.MediaNotAccessible => Strings.IPhone_StatusPhotosNotAvailable,
        IPhoneDeviceAccessStatus.Error => Strings.IPhone_StatusConnectionProblem,
        IPhoneDeviceAccessStatus.NotConnected => Strings.IPhone_StatusNotConnected,
        _ => Strings.IPhone_StatusReady
    };

    /// <summary>The start's one button: Check for iPhone, Check again, Scan iPhone, or Scan again.</summary>
    public string IPhoneStartText => IPhoneImportState switch
    {
        IPhoneImportState.NotConnected => Strings.IPhone_StartCheckForIPhone,
        IPhoneImportState.NotReady => Strings.IPhone_StartCheckAgain,
        IPhoneImportState.ReadyToScan => Strings.IPhone_StartScan,
        IPhoneImportState.ScanFailed => Strings.IPhone_ScanAgain,
        _ => ""
    };

    public ICommand IPhoneStartCommand
        => iphoneStartCommand ??= new RelayCommand(_ => _ = RunIPhoneStartAsync(), () => HasLibrary && IsIPhoneStartVisible && !IsBusy);

    /// <summary>A line under the start (a stopped scan) or over the grid (an import that couldn't start).</summary>
    public string IPhoneNotice
    {
        get => iphoneNotice;
        private set
        {
            if (SetProperty(ref iphoneNotice, value ?? ""))
            {
                OnPropertyChanged(nameof(HasIPhoneNotice));
            }
        }
    }

    public bool HasIPhoneNotice => IPhoneNotice.Length > 0;

    /// <summary>"Having trouble?": the connection steps' details and the WPD diagnostics.</summary>
    public bool IsIPhoneTroubleOpen
    {
        get => isIPhoneTroubleOpen;
        set => SetProperty(ref isIPhoneTroubleOpen, value);
    }

    public ICommand ToggleIPhoneTroubleCommand
        => toggleIPhoneTroubleCommand ??= new RelayCommand(_ => IsIPhoneTroubleOpen = !IsIPhoneTroubleOpen);

    public string IPhoneScanFailedTitle
        => IPhoneScanTerminationReason == IPhoneScanTerminationReasons.ListedPartly
            ? Strings.IPhone_FailedTitleListedPartly
            : IPhoneScanResultStatus == IPhoneMediaScanStatuses.TimedOut
            ? Strings.IPhone_FailedTitleTimedOut
            : IPhoneScanResultStatus is IPhoneMediaScanStatuses.Completed or IPhoneMediaScanStatuses.Partial
                ? Strings.IPhone_FailedTitleNothingFound
                : IPhoneScanTerminationReason == IPhoneScanTerminationReasons.StorageShownEmpty
                    ? Strings.IPhone_FailedTitleStorageEmpty
                    : IPhoneScanTerminationReason == IPhoneScanTerminationReasons.AccessDenied
                        ? Strings.IPhone_FailedTitleAccessDenied
                        : Strings.IPhone_FailedTitleOther;

    public string IPhoneScanFailedText
        => IPhoneScanTerminationReason == IPhoneScanTerminationReasons.ListedPartly
            ? Strings.IPhone_FailedTextListedPartly
            : IPhoneScanResultStatus is IPhoneMediaScanStatuses.Completed or IPhoneMediaScanStatuses.Partial
            ? Strings.IPhone_FailedTextNothingFound
            // iOS 18 shows an empty Internal Storage while locked; an iPhone with no photos looks the same (T72).
            : IPhoneScanTerminationReason == IPhoneScanTerminationReasons.StorageShownEmpty
                ? Strings.IPhone_FailedTextStorageEmpty
                : IPhoneScanTerminationReason == IPhoneScanTerminationReasons.AccessDenied
                    ? Strings.IPhone_FailedTextAccessDenied
                    : Strings.IPhone_FailedTextOther;

    /// <summary>Scanning: "Looking at your iPhone… 2:14".</summary>
    public string IPhoneScanningTitle
    {
        get => iphoneScanningTitle;
        private set => SetProperty(ref iphoneScanningTitle, value);
    }

    /// <summary>
    /// Reviewed: when the scan finished, "Scanned today 00:38" (the tooltip says what a scan sees). The counts follow it
    /// on the device line.
    /// </summary>
    public string IPhoneScanStatusLine
    {
        get
        {
            var when = iphoneScanFinishedAt is { } finished ? FormatWhen(finished) : "";
            // While Pearl reads on, the line over the grid says how far; this one says what the list is (T73b).
            return IsIPhoneChecking ? Strings.IPhone_SavedListCheckingNow
                : iphoneCheckEndedEarly ? Strings.IPhone_CheckDidNotFinish
                : iphoneWait != IPhoneWait.None ? PearlText.Format(Strings.IPhone_SavedListReadWhen, when)
                : IsIPhoneScanPartial ? PearlText.Format(Strings.IPhone_ScanStoppedEarlyWhen, when) : PearlText.Format(Strings.IPhone_ScannedWhen, when);
        }
    }

    /// <summary>"today 14:05", "yesterday 09:10", "14 Oct 18:30"; the time on Windows' clock (D50).</summary>
    internal static string FormatWhen(DateTimeOffset moment, DateTimeOffset? now = null)
    {
        var local = moment.ToLocalTime();
        var today = (now ?? DateTimeOffset.Now).ToLocalTime().Date;
        var time = PearlFormat.Time(local);
        return local.Date == today
            ? PearlText.Format(Strings.IPhone_WhenToday, time)
            : local.Date == today.AddDays(-1)
                ? PearlText.Format(Strings.IPhone_WhenYesterday, time)
                : PearlText.Format(Strings.IPhone_WhenDay, PearlText.Date(local, "d MMM"), time);
    }

    /// <summary>The honest meaning of a finished scan (Completed/Exhausted is not a match with Apple Photos or iCloud).</summary>
    public string IPhoneScanStatusToolTip
        => Strings.IPhone_ScanStatusToolTip;

    /// <summary>An incomplete scan: why, in plain words, and that the list may be missing items.</summary>
    public string IPhonePartialText
    {
        get
        {
            var why = IPhoneScanTerminationReason switch
            {
                IPhoneScanTerminationReasons.DepthLimit => Strings.IPhone_PartialDepthLimit,
                IPhoneScanTerminationReasons.ExplicitItemLimit => Strings.IPhone_PartialItemLimit,
                IPhoneScanTerminationReasons.TimedOut => Strings.IPhone_PartialTimedOut,
                IPhoneScanTerminationReasons.DeviceDisconnected => Strings.IPhone_PartialDisconnected,
                IPhoneScanTerminationReasons.AccessDenied => Strings.IPhone_PartialAccessDenied,
                IPhoneScanTerminationReasons.Cancelled => Strings.IPhone_PartialCancelled,
                _ => Strings.IPhone_PartialOther
            };
            return IPhonePartialImportAcknowledged
                ? PearlText.Format(Strings.IPhone_PartialAcknowledged, why)
                : PearlText.Format(Strings.IPhone_PartialWarning, why);
        }
    }

    public bool IsIPhonePartialAcknowledgeVisible => IsIPhonePartialWarningVisible && !IPhonePartialImportAcknowledged;

    /// <summary>An incomplete list that stays so: while Pearl reads on, the line over the grid says how far instead (T73b).</summary>
    public bool IsIPhonePartialWarningVisible => IsIPhoneScanPartial && !IsIPhoneReadingOn;

    /// <summary>
    /// Why Import can't be used yet, in the order a person meets them: nothing chosen, nowhere to save, an
    /// incomplete scan not confirmed. Null when it can.
    /// </summary>
    public string? IPhoneImportBlockReason
        => isIPhoneConnectionLost
            ? Strings.IPhone_Disconnected
            : IsIPhoneShortListingWait
            ? ImportOpensAfterPluggingIn
            : IsIPhoneCheckUnfinished
            ? Strings.IPhone_BlockCheckUnfinished
            : IPhoneSelectedCount == 0
                ? Strings.IPhone_BlockSelectItems
                : string.IsNullOrWhiteSpace(IPhoneDestinationFolderPath) || !Directory.Exists(IPhoneDestinationFolderPath)
                    ? Strings.IPhone_BlockChooseFolder
                    : IsIPhoneScanPartial && !IPhonePartialImportAcknowledged && !IsIPhoneReadingOn
                        ? Strings.IPhone_BlockConfirmPartial
                        : null;

    private static string ImportOpensAfterPluggingIn => Strings.IPhone_BlockPlugInAgain;

    public bool HasIPhoneImportBlockReason => IsIPhoneReviewed && IPhoneImportBlockReason is not null;

    /// <summary>The bar's primary button: "Import 312 items" (Pearl asks before copying); "Import", unavailable, when nothing is ticked.</summary>
    public string IPhoneImportButtonText => IPhoneSelectedCount == 0 || IsIPhoneCheckUnfinished
        ? Strings.IPhone_ImportButton
        : PearlText.Plural(Strings.IPhone_ImportCountButton, IPhoneSelectedCount);

    /// <summary>The bar's left while scanning or copying (choosing, the picker's two lines say what is ticked).</summary>
    public string IPhoneBarText => IPhoneImportState switch
    {
        IPhoneImportState.Reviewed => IPhoneImportBlockReason
            ?? (IPhoneSelectedSizeDisplay.Length > 0 ? PearlText.Format(Strings.IPhone_SelectedWithSize, IPhoneSelectedCount, IPhoneSelectedSizeDisplay) : PearlText.Format(Strings.IPhone_Selected, IPhoneSelectedCount)),
        IPhoneImportState.Scanning => Strings.IPhone_BarScanning,
        IPhoneImportState.Importing => isIPhoneImportStopping
            ? Strings.IPhone_BarStopping
            : IsIPhoneImportWaiting
                ? Strings.IPhone_BarWaiting
                : Strings.IPhone_BarImporting,
        _ => ""
    };

    public bool HasIPhoneDestination => !string.IsNullOrWhiteSpace(IPhoneDestinationFolderPath);

    public bool HasNoIPhoneDestination => !HasIPhoneDestination;

    /// <summary>The save folder, shortened in the middle (the full path in the tooltip).</summary>
    public string IPhoneDestinationShort => ShortenPathMiddle(IPhoneDestinationFolderPath, 36);

    public string IPhoneStopText => isIPhoneImportStopping ? Strings.IPhone_Stopping : Strings.IPhone_Stop;

    public string? IPhoneStopHint => IsIPhoneImporting
        ? Strings.IPhone_StopImportHint
        : IsIPhoneScanning ? Strings.IPhone_StopScanHint : null;

    public ICommand StopIPhoneCommand
        => stopIPhoneCommand ??= new RelayCommand(_ => StopIPhone(), () => (IsIPhoneScanning || IsIPhoneImporting) && !isIPhoneImportStopping);

    public ImportRibbon IPhoneImportRibbon { get; } = new();

    public double IPhoneImportProgressValue
    {
        get => iphoneImportProgressValue;
        private set => SetProperty(ref iphoneImportProgressValue, value);
    }

    public bool IsIPhoneImportProgressIndeterminate
    {
        get => isIPhoneImportProgressIndeterminate;
        private set => SetProperty(ref isIPhoneImportProgressIndeterminate, value);
    }

    /// <summary>Importing: "Copying 120 of 842 · 2 duplicates skipped".</summary>
    public string IPhoneImportProgressTitle
    {
        get => iphoneImportProgressTitle;
        private set => SetProperty(ref iphoneImportProgressTitle, value);
    }

    public string IPhoneResultTitle
    {
        get => iphoneResultTitle;
        private set => SetProperty(ref iphoneResultTitle, value);
    }

    public string IPhoneResultSubtitle
    {
        get => iphoneResultSubtitle;
        private set => SetProperty(ref iphoneResultSubtitle, value);
    }

    /// <summary>Stopped, or some items failed: the check is drawn in outline.</summary>
    public bool IsIPhoneResultPartial
    {
        get => isIPhoneResultPartial;
        private set => SetProperty(ref isIPhoneResultPartial, value);
    }

    /// <summary>Nothing could be imported: a warning instead of the check.</summary>
    public bool IsIPhoneResultFailed
    {
        get => isIPhoneResultFailed;
        private set => SetProperty(ref isIPhoneResultFailed, value);
    }

    public ObservableCollection<ImportResultStat> IPhoneResultStats { get; } = [];

    /// <summary>The result's pictures (two rows at most), the last tile "+N".</summary>
    public ObservableCollection<object> IPhoneResultSamples { get; } = [];

    public string IPhoneFailureText
    {
        get => iphoneFailureText;
        private set => SetProperty(ref iphoneFailureText, value);
    }

    public bool HasIPhoneRecoveryActions => IPhoneImportRecoveryActions.Count > 0;

    public bool HasIPhoneImportWarningBanner => !string.IsNullOrEmpty(IPhoneImportWarningBanner);

    public bool IsIPhoneResultDetailsOpen
    {
        get => isIPhoneResultDetailsOpen;
        private set => SetProperty(ref isIPhoneResultDetailsOpen, value);
    }

    public ICommand ToggleIPhoneResultDetailsCommand
        => toggleIPhoneResultDetailsCommand ??= new RelayCommand(_ => IsIPhoneResultDetailsOpen = !IsIPhoneResultDetailsOpen);

    /// <summary>Done: the grid with this import's photos (its session as the filter).</summary>
    public ICommand ShowIPhoneImportedPhotosCommand
        => showIPhoneImportedPhotosCommand ??= new RelayCommand(_ => ShowIPhoneImportedPhotos(), () => IsIPhoneDone && lastIPhoneImportSessionId is not null);

    /// <summary>Done: back to the scan's grid, nothing selected, what was imported shown as in the library.</summary>
    public ICommand IPhoneImportMoreCommand
        => iphoneImportMoreCommand ??= new RelayCommand(_ => _ = ImportMoreFromIPhoneAsync(), () => IsIPhoneDone && !IsBusy);

    /// <summary>
    /// The last import from this iPhone, for the Ready step: the newest iPhone import session that imported something
    /// and whose device key (the scan's <c>SourcePath</c>: the device's connection id, else its id) is this iPhone's.
    /// When none matches (another iPhone, or the key changed) the newest iPhone import of any device is shown, worded
    /// as such. Nothing when there is none.
    /// </summary>
    internal static string DescribeLastIPhoneImport(IEnumerable<RecentImportView> sessions, string? deviceKey)
    {
        var imports = sessions
            .Where(session => string.Equals(session.SourceType, ImportSourceType.IPhone.ToString(), StringComparison.Ordinal)
                              && session.ImportedCount > 0)
            .OrderByDescending(session => session.FinishedAtUtc ?? session.StartedAtUtc)
            .ToArray();
        var mine = deviceKey is null
            ? null
            : imports.FirstOrDefault(session => string.Equals(session.SourcePath, deviceKey, StringComparison.Ordinal));
        var last = mine ?? imports.FirstOrDefault();
        if (last is null)
        {
            return "";
        }

        // "today", "yesterday" or "4 November 2026", as DesktopMetadataFormatter.FormatDayWords says it, in a sentence.
        var day = (last.FinishedAtUtc ?? last.StartedAtUtc).ToLocalTime().Date;
        var today = DateTimeOffset.Now.ToLocalTime().Date;
        var when = day == today ? Strings.IPhone_DayToday
            : day == today.AddDays(-1) ? Strings.IPhone_DayYesterday
            : PearlText.Date(day, "d MMMM yyyy");
        return mine is not null
            ? PearlText.Plural(Strings.IPhone_LastImportThis, last.ImportedCount, when)
            : PearlText.Plural(Strings.IPhone_LastImportAny, last.ImportedCount, when);
    }

    private async Task RefreshIPhoneLastImportAsync()
    {
        try
        {
            var sessions = await coordinator.GetRecentImportsAsync(RequirePaths(), limit: 200).ConfigureAwait(true);
            IPhoneLastImportText = DescribeLastIPhoneImport(sessions, IPhoneDevices.FirstOrDefault()?.SessionSourceKey);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            // Only a courtesy line: without it the Ready step is complete.
            IPhoneLastImportText = "";
        }
    }

    private async Task RunIPhoneStartAsync()
    {
        IPhoneNotice = "";
        switch (IPhoneImportState)
        {
            case IPhoneImportState.NotConnected or IPhoneImportState.NotReady:
                await RefreshIPhoneDevicesAsync().ConfigureAwait(true);
                break;
            case IPhoneImportState.ReadyToScan or IPhoneImportState.ScanFailed:
                await ScanIPhoneAsync().ConfigureAwait(true);
                break;
        }
    }

    private void StopIPhone()
    {
        if (IsIPhoneScanning)
        {
            CancelIPhoneScan();
            return;
        }

        if (iphoneImportStop is null || isIPhoneImportStopping)
        {
            return;
        }

        isIPhoneImportStopping = true;
        IPhoneImportProgressTitle = Strings.IPhone_StoppingAfterCurrent;
        iphoneImportStop.Cancel();
        StatusMessage = "Stopping the iPhone import after the current item. Copied items stay.";
        RaiseIPhoneImportState();
    }

    /// <summary>
    /// The grid's items, one tile each: every file, except that a Live Photo's two files are one tile. The tile stands
    /// for the photo; when the photo is already imported but its motion isn't (an import stopped between the two), it
    /// stands for the motion, so the rest of the Live Photo can still be chosen.
    /// </summary>
    private IEnumerable<IPhoneMediaCandidateRowViewModel> IPhoneItems => IPhoneMediaCandidates.Where(IsIPhoneTile);

    internal static bool IsIPhoneTile(IPhoneMediaCandidateRowViewModel row)
    {
        if (row.LivePartner is not { } partner)
        {
            return true;
        }

        var (still, motion) = row.IsLiveMotion ? (partner, row) : (row, partner);
        var motionTile = !still.IsSelectionEnabled && motion.IsSelectionEnabled;
        return ReferenceEquals(row, motionTile ? motion : still);
    }

    /// <summary>Selected items, a Live Photo once (its two files are selected together).</summary>
    private int CountSelectedIPhoneItems()
        => IPhoneItems.Count(row => row.IsSelected || row.LivePartner is { IsSelected: true });

    /// <summary>The thumbnails of the grid's tiles (T34): read only for tiles on screen, through the isolated helper.</summary>
    internal IPhonePreviewThumbnailLoader IPhoneThumbnails
        => iphoneThumbnails ??= new IPhonePreviewThumbnailLoader(
            (sessionId, ids, directory, onReady, cancellationToken)
                => coordinator.FetchIPhoneThumbnailsAsync(RequirePaths(), sessionId, ids, directory, onReady, cancellationToken),
            post: PostToUi);

    /// <summary>The cable was pulled while the scanned list was on screen (T75): Import waits, the list stays.</summary>
    public bool IsIPhoneConnectionLost => isIPhoneConnectionLost;

    /// <summary>How often the iPhone page looks whether the iPhone is still plugged in (T75).</summary>
    internal TimeSpan IPhonePresenceInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// One look whether the iPhone is still plugged in (T75), while its list is on screen and nothing reads it. A pulled
    /// cable shows at once and Import waits; when it is plugged in again (or unlocked, after a lock), Pearl goes on
    /// reading by itself (T73b): the list is matched to the iPhone by file, not by its numbers, so nothing is scanned
    /// again from the start.
    /// </summary>
    internal async Task CheckIPhoneConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || IsIPhoneScanInProgress || IsIPhoneImportInProgress || !iphoneCheckTask.IsCompleted || IsIPhoneBeingTakenIn
            || (!HasActionableIPhoneSession && iphoneWait == IPhoneWait.None && !AutoDetectIPhoneOnOpen && iphoneMemoryDeviceId is null))
        {
            return;
        }

        bool connected;
        try
        {
            connected = await coordinator.IsIPhoneConnectedAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A look that failed says nothing either way; the next one tries again.
            return;
        }

        // Its answer is about a moment ago: the button may have been pressed meanwhile, and what runs now goes first.
        if (IsBusy || IsIPhoneScanInProgress || IsIPhoneImportInProgress || !iphoneCheckTask.IsCompleted || IsIPhoneBeingTakenIn)
        {
            return;
        }

        if (!connected && HasIPhoneImportCompleted)
        {
            // What an import did stays on screen; the iPhone's list is gone from it already.
            if (isIPhoneConnectionLost)
            {
                return;
            }

            WaitForIPhone(IPhoneWait.Disconnected, Strings.IPhone_Disconnected);
        }
        else if (!connected)
        {
            if (!HasIPhoneDevices && !HasActionableIPhoneSession && iphoneWait == IPhoneWait.None)
            {
                // T136: no iPhone yet; now and then Windows is asked what it sees (an iPhone it doesn't show).
                await SurveyWindowsDevicesWhileWaitingAsync().ConfigureAwait(true);
                return;
            }

            LetGoOfIPhoneList();
        }
        else if (isIPhoneConnectionLost || (!HasIPhoneDevices && !HasActionableIPhoneSession))
        {
            isIPhoneConnectionLost = false;
            await TakeInIPhoneAsync(cancellationToken).ConfigureAwait(true);
        }
        else if (!ContinueIPhoneReadingIfWaiting(connected))
        {
            return;
        }

        OnPropertyChanged(nameof(IsIPhoneConnectionLost));
        OnPropertyChanged(nameof(IPhoneDeviceStatusText));
        OnPropertyChanged(nameof(CanImportIPhone));
        OnPropertyChanged(nameof(IPhoneImportBlockReason));
        OnPropertyChanged(nameof(HasIPhoneImportBlockReason));
        OnPropertyChanged(nameof(IPhoneBarText));
        UpdateIPhoneThumbnailPause();
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Looks every <see cref="IPhonePresenceInterval"/> while the iPhone page is open; stops when it is left.</summary>
    private void UpdateIPhonePresenceWatch()
    {
        if (IsImportIPhonePage && IPhonePresenceInterval > TimeSpan.Zero)
        {
            if (iphonePresenceWatch is null)
            {
                iphonePresenceWatch = new CancellationTokenSource();
                _ = WatchIPhonePresenceAsync(iphonePresenceWatch.Token);
            }
        }
        else
        {
            iphonePresenceWatch?.Cancel();
            iphonePresenceWatch?.Dispose();
            iphonePresenceWatch = null;
        }
    }

    private async Task WatchIPhonePresenceAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(IPhonePresenceInterval, cancellationToken).ConfigureAwait(true);
                await CheckIPhoneConnectionAsync(cancellationToken).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The view: a tile came on screen (its thumbnail is wanted).</summary>
    public void ShowIPhoneTile(IPhoneMediaCandidateRowViewModel row) => IPhoneThumbnails.Want(row);

    /// <summary>The view: a tile left the screen (scrolled away, or the grid was rebuilt).</summary>
    public void HideIPhoneTile(IPhoneMediaCandidateRowViewModel row) => iphoneThumbnails?.Unwant(row);

    /// <summary>Thumbnails are read only while the grid is there to choose from: not while copying, scanning, or elsewhere.</summary>
    private void UpdateIPhoneThumbnailPause()
    {
        if (iphoneThumbnails is { } thumbnails)
        {
            // Not while Pearl reads the iPhone (they take turns between its steps), nor while it is unplugged. After a
            // reconnect each thumbnail is found by its file, not by its old number (T73b, F). Nor while it waits for an unlock
            // or tries again: after the unlock they would come first, and the try waited 84 s behind them (T73e, 15 Pro). Nor
            // while Pearl asks to plug in again: the connection is about to go, and tiles keep what they have (T80).
            thumbnails.IsPaused = !(IsImportIPhonePage && IPhoneImportState == IPhoneImportState.Reviewed && !isIPhoneConnectionLost
                                    && (!IsIPhoneChecking || iphoneThumbnailTurn)
                                    && iphoneWait != IPhoneWait.Locked && !iphoneQuietRetry && !IsIPhoneShortListingWait);
        }
    }

    /// <summary>
    /// A Live Photo on an iPhone is a still and a motion file of the same name in the same folder (the scan reads no
    /// file contents, so its Apple identifier isn't known yet). They are one tile with the LIVE badge and are selected
    /// together, so both are copied; the library then pairs them by their Apple content identifier.
    /// </summary>
    private void PairIPhoneLivePhotos()
    {
        iphoneLivePartners.Clear();
        foreach (var (still, motion) in IPhoneLivePairing.Pair(IPhoneMediaCandidates, row => row.Candidate))
        {
            still.IsLive = true;
            motion.IsLive = true;
            still.LivePartner = motion;
            motion.LivePartner = still;
            iphoneLivePartners[still.CandidateId] = motion.CandidateId;
            iphoneLivePartners[motion.CandidateId] = still.CandidateId;
        }
    }

    /// <summary>Selected ids plus the motion halves of selected Live Photos (they are part of the photo, not videos).</summary>
    private string[] AddLivePartners(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids, StringComparer.Ordinal);
        var selectable = IPhoneMediaCandidates.Where(candidate => candidate.IsSelectionEnabled).Select(candidate => candidate.CandidateId).ToHashSet(StringComparer.Ordinal);
        foreach (var id in set.ToArray())
        {
            if (iphoneLivePartners.TryGetValue(id, out var partnerId) && selectable.Contains(partnerId))
            {
                set.Add(partnerId);
            }
        }

        return [.. set];
    }

    /// <summary>
    /// The question before copying, in plain words (T55, I2): what is copied and how much, where to, whether that folder
    /// joins the library, what happens to items already in it, an incomplete scan, and that the iPhone is only read.
    /// </summary>
    internal IReadOnlyList<ConfirmationLine> BuildIPhoneImportConfirmation(int count, long bytes, bool destinationRegistered, bool skipExactDuplicates, int fileCount = 0)
    {
        // A Live Photo is one item and two files: the files are named when they differ from the items.
        var what = new List<string> { PearlText.Plural(Strings.Count_Items, count) };
        if (fileCount > count)
        {
            what.Add(PearlText.Plural(Strings.Count_Files, fileCount));
        }

        if (bytes > 0)
        {
            what.Add(DesktopMetadataFormatter.FormatFileSize(bytes));
        }

        var destination = ShortenPathMiddle(IPhoneDestinationFolderPath, 60);
        var lines = new List<ConfirmationLine>
        {
            new(PearlIconKind.Photos, string.Join(" · ", what)),
            new(PearlIconKind.Folder, destinationRegistered ? PearlText.Format(Strings.IPhone_ConfirmTo, destination) : PearlText.Format(Strings.IPhone_ConfirmToAdded, destination), IPhoneDestinationFolderPath),
            new(PearlIconKind.Check, skipExactDuplicates
                ? Strings.IPhone_ConfirmDuplicatesSkipped
                : Strings.IPhone_ConfirmDuplicatesCopied)
        };
        if (IsIPhoneScanPartial)
        {
            lines.Add(new ConfirmationLine(PearlIconKind.Warning, Strings.IPhone_ConfirmPartial));
        }

        lines.Add(new ConfirmationLine(PearlIconKind.Privacy, Strings.IPhone_ConfirmOnlyRead));
        return lines;
    }

    public Task ImportIPhoneAsync()
        => RunGuardedAsync(async () =>
        {
            try
            {
                var paths = RequirePaths();
                // Reading lets go of the iPhone first (an import never waits for it, and it goes on after): a step that
                // ends now can't replace the list under what is about to be imported (T73b).
                await PauseIPhoneCheckForImportAsync().ConfigureAwait(true);
                // Every tick so far is in the scan session: the import reads it from there.
                await FlushIPhoneSelectionAsync().ConfigureAwait(true);
                if (!CanImportIPhone)
                {
                    throw new InvalidOperationException("Select at least one eligible item from the current scan and choose a valid destination before importing.");
                }

                var options = ImportOptions.Default with
                {
                    SkipExactDuplicates = SkipExactDuplicatesForImport,
                    DestinationFolderPath = IPhoneDestinationFolderPath
                };
                var selected = IPhoneMediaCandidates.Where(candidate => candidate.IsSelected).ToArray();
                var selectedIds = selected.Select(candidate => candidate.CandidateId).ToArray();
                var estimatedBytes = selected
                    .Select(candidate => candidate.FileSizeBytes)
                    .Where(value => value is not null)
                    .Sum(value => value!.Value);
                var destinationRegistered = LibraryFolders.Any(folder => folder.IsActive
                    && string.Equals(Path.GetFullPath(folder.RootPath), Path.GetFullPath(IPhoneDestinationFolderPath), StringComparison.OrdinalIgnoreCase));
                var itemCount = CountSelectedIPhoneItems();
                var confirmation = BuildIPhoneImportConfirmation(itemCount, estimatedBytes, destinationRegistered, options.SkipExactDuplicates, selectedIds.Length);
                if (!confirmationService.Confirm(
                        PearlText.Plural(Strings.IPhone_ConfirmTitle, itemCount, ShortDeviceName(IPhoneDeviceName)),
                        "",
                        PearlText.Plural(Strings.IPhone_ImportCountButton, itemCount),
                        ConfirmationKind.Normal,
                        PearlIconKind.Phone,
                        confirmation))
                {
                    StatusMessage = "iPhone import cancelled before helper start. No files were copied.";
                    return;
                }

                await coordinator.ReactivateIPhoneListAsync(paths, IPhoneScanImportSessionId).ConfigureAwait(true);
                if (IsIPhoneScanPartial && !IPhonePartialImportAcknowledged)
                {
                    // The list isn't the whole iPhone yet; the question said so ("Pearl didn't see everything").
                    await coordinator.AcknowledgePartialIPhoneScanAsync(paths, IPhoneScanImportSessionId).ConfigureAwait(true);
                    IPhonePartialImportAcknowledged = true;
                }

                RememberIPhoneImportItems(selected);
                RememberIPhoneImportSizes(selected);
                await RunIPhoneImportAsync(paths, selectedIds, options).ConfigureAwait(true);
            }
            finally
            {
                DesktopCrashLogger.SetCurrentAction(null);
                // Asked and not copied, or a copy that ended: reading goes on.
                if (!IsIPhoneImportInProgress)
                {
                    ResumeIPhoneCheckAfterImport();
                }
            }
        }, Strings.IPhone_ImportFailed);

    private async Task RunIPhoneImportAsync(LibraryPaths paths, string[] selectedIds, ImportOptions options)
    {
        iphoneImportStop = new CancellationTokenSource();
        isIPhoneImportStopping = false;
        lastIPhoneImportDeviceName = IPhoneDeviceName;
        IPhoneNotice = "";
        IPhoneImportRibbon.Clear();
        lock (iphoneResultGate)
        {
            iphoneResultPaths.Clear();
        }

        IPhoneImportProgressValue = 0;
        IsIPhoneImportProgressIndeterminate = true;
        var itemTotal = CountIPhoneImportItems().Total;
        IPhoneImportProgressTitle = PearlText.Plural(Strings.IPhone_GettingReady, itemTotal);
        IsIPhoneImportInProgress = true;

        var throttled = new ThrottledProgress<IPhoneImportProgress>(ApplyIPhoneImportProgress, FolderImportProgressInterval);
        var control = new IPhoneImportRunControl
        {
            Progress = new CallbackProgress<IPhoneImportProgress>(progress =>
            {
                // Every report, before throttling: what happened to each file, for the items' progress.
                var isLiveMotion = NoteIPhoneImportedFile(progress);
                if (progress.LastStatus is IPhoneImportItemStatus.Imported or IPhoneImportItemStatus.ImportedDuplicate && !isLiveMotion)
                {
                    IPhoneImportRibbon.Remember(progress.LastDestinationPath);
                    RememberIPhoneResultFile(progress.LastDestinationPath);
                }

                throttled.Report(progress);
            }),
            StopToken = iphoneImportStop.Token
        };

        try
        {
            // The thumbnail helper lets go of the iPhone before the import copies from it.
            if (iphoneThumbnails is { } thumbnails)
            {
                thumbnails.IsPaused = true;
                await thumbnails.WhenIdleAsync().ConfigureAwait(true);
            }

            DesktopCrashLogger.SetCurrentAction("iPhone import through isolated WPD helper");
            var result = await coordinator.ImportIPhoneAsync(
                paths,
                IPhoneScanImportSessionId,
                selectedIds,
                options,
                IPhonePartialImportAcknowledged,
                CancellationToken.None,
                control).ConfigureAwait(true);
            if (result.Stopped && IsIPhoneGone(result.StopReason) && !iphoneImportStop.IsCancellationRequested)
            {
                // The iPhone went away (owner's answer 2): copying goes on by itself when it is back; Stop ends it.
                var continued = await WaitAndContinueIPhoneImportAsync(paths, selectedIds, options, result, control, iphoneImportStop.Token).ConfigureAwait(true);
                result = continued
                         ?? (iphoneImportStop.IsCancellationRequested ? result with { StopReason = IPhoneImportStopReasons.User } : result);
            }

            throttled.Complete();
            lastIPhoneImportSessionId = result.SessionId;
            StatusMessage = result.Stopped
                ? $"iPhone import stopped: imported {result.ImportedCount}, not started {result.NotStartedCount}."
                : result.TotalItems == 0
                    ? result.UserMessage ?? "No selected iPhone media was imported."
                    : $"iPhone import completed: imported {result.ImportedCount}, skipped duplicates {result.SkippedDuplicates}, failed {result.FailedCount}.";
            if (!result.Stopped)
            {
                IPhoneImportProgressValue = 1;
            }

            IPhoneImportProgressTitle = result.Stopped
                ? PearlText.Format(Strings.IPhone_StoppedAfter, result.TotalItems - result.NotStartedCount, result.TotalItems)
                : Strings.IPhone_FinishingUp;
            await ProcessPendingJobsCoreAsync(CancellationToken.None, result.ImportedAssetIds.Count).ConfigureAwait(true);
            await WaitForThumbnailsAsync(result.ImportedAssetIds).ConfigureAwait(true);
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
            ApplyIPhoneImportResult(result);
            await RefreshIPhoneLastImportAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            throttled.Complete();
            IPhoneNotice = ex is LibraryLockException
                ? Strings.IPhone_LibraryBusy
                : PearlText.Format(Strings.IPhone_ImportCouldNotRun, Reason(ex));
            throw;
        }
        finally
        {
            iphoneImportStop.Dispose();
            iphoneImportStop = null;
            isIPhoneImportStopping = false;
            IPhoneImportRemainingText = "";
            IsIPhoneImportInProgress = false;
            ResumeIPhoneCheckAfterImport();
            // T174: the photos' drive has less room now.
            RequestPhotosDriveRefresh();
        }
    }

    private void ApplyIPhoneImportProgress(IPhoneImportProgress progress)
    {
        IPhoneImportRibbon.Apply();
        IsIPhoneImportProgressIndeterminate = false;
        // Items, as the button and the confirmation count them: a Live Photo is done when both its files are.
        var (processed, total, skipped, failed) = CountIPhoneImportItems();
        IPhoneImportProgressValue = total == 0 ? 0 : processed / (double)total;
        UpdateIPhoneImportRemaining(processed, total);
        // Waiting for the iPhone (T73b): the title says so until copying goes on.
        if (isIPhoneImportStopping || IsIPhoneImportWaiting)
        {
            return;
        }

        var text = PearlText.Format(Strings.IPhone_CopyingOf, processed, total);
        if (skipped > 0)
        {
            text += " · " + PearlText.Plural(Strings.IPhone_DuplicatesSkipped, skipped);
        }

        if (failed > 0)
        {
            text += " · " + PearlText.Format(Strings.IPhone_CouldNotBeCopiedCount, failed);
        }

        IPhoneImportProgressTitle = text;
    }

    /// <summary>
    /// Before an import: which item each selected file belongs to (a Live Photo's still and motion are one item, keyed
    /// by the still), by id and by file name, and which files are a Live Photo's motion (never shown as a picture).
    /// </summary>
    private void RememberIPhoneImportItems(IReadOnlyCollection<IPhoneMediaCandidateRowViewModel> selected)
    {
        var byId = new Dictionary<string, string>(StringComparer.Ordinal);
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var motions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in selected)
        {
            var item = row.IsLiveMotion && row.LivePartner is { } still ? still.CandidateId : row.CandidateId;
            byId[row.CandidateId] = item;
            byName.TryAdd(row.OriginalFilename, item);
            if (row.IsLiveMotion)
            {
                motions.Add(row.OriginalFilename);
            }
        }

        lock (iphoneImportItemsGate)
        {
            iphoneImportItemById = byId;
            iphoneImportItemByName = byName;
            iphoneImportMotionNames = motions;
            iphoneImportFileStatus.Clear();
        }
    }

    /// <summary>Any thread: what the import did with a file. True when the file is a Live Photo's motion.</summary>
    private bool NoteIPhoneImportedFile(IPhoneImportProgress progress)
    {
        if (progress.LastFilename is not { } name || progress.LastStatus is not { } status)
        {
            return false;
        }

        lock (iphoneImportItemsGate)
        {
            iphoneImportFileStatus[name] = status;
            return iphoneImportMotionNames.Contains(name);
        }
    }

    /// <summary>The running import in items: processed (every file of the item done), all, skipped as duplicates, failed.</summary>
    private (int Processed, int Total, int Skipped, int Failed) CountIPhoneImportItems()
    {
        lock (iphoneImportItemsGate)
        {
            var processed = 0;
            var skipped = 0;
            var failed = 0;
            var items = iphoneImportItemByName.GroupBy(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal).ToList();
            foreach (var item in items)
            {
                var statuses = item.Select(name => iphoneImportFileStatus.TryGetValue(name, out var status) ? status : (IPhoneImportItemStatus?)null).ToList();
                if (statuses.Any(status => status is not null and not (IPhoneImportItemStatus.Imported or IPhoneImportItemStatus.ImportedDuplicate or IPhoneImportItemStatus.SkippedDuplicate)))
                {
                    failed++;
                }
                else if (statuses.All(status => status is IPhoneImportItemStatus.SkippedDuplicate))
                {
                    skipped++;
                }

                if (statuses.All(status => status is not null))
                {
                    processed++;
                }
            }

            return (processed, items.Count, skipped, failed);
        }
    }

    /// <summary>
    /// A finished import in items, as the confirmation counted them: an item failed when any of its files failed,
    /// was imported when any was imported, is already in the library when all its files were exact copies, and was not
    /// imported when none of its files was started (Stop). A Live Photo whose photo was copied before Stop counts as
    /// imported; its motion can be chosen with Import more. Without the selection (never on this page) the files count.
    /// </summary>
    internal (int Imported, int Skipped, int Failed, int NotStarted) SummarizeIPhoneImport(IPhoneImportExecutionResult result)
    {
        Dictionary<string, string> itemById;
        lock (iphoneImportItemsGate)
        {
            itemById = iphoneImportItemById;
        }

        var failedFiles = (result.ItemResults ?? [])
            .Count(item => item.Status is not (IPhoneImportItemStatus.Imported or IPhoneImportItemStatus.ImportedDuplicate or IPhoneImportItemStatus.SkippedDuplicate or IPhoneImportItemStatus.NotOnIPhone));
        if (itemById.Count == 0)
        {
            return (result.ImportedCount, result.SkippedDuplicates, Math.Max(result.FailedCount, failedFiles), result.NotStartedCount);
        }

        var statusById = (result.ItemResults ?? [])
            .GroupBy(item => item.CandidateId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last().Status, StringComparer.Ordinal);
        int imported = 0, skipped = 0, failed = 0, notStarted = 0;
        foreach (var item in itemById.GroupBy(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal))
        {
            // T133: a file deleted on the phone since the check is left out: neither copied nor failed.
            var statuses = item.Where(statusById.ContainsKey).Select(id => statusById[id]).Where(status => status != IPhoneImportItemStatus.NotOnIPhone).ToList();
            if (statuses.Count == 0)
            {
                notStarted += result.Stopped ? 1 : 0;
            }
            else if (statuses.Any(status => status is not (IPhoneImportItemStatus.Imported or IPhoneImportItemStatus.ImportedDuplicate or IPhoneImportItemStatus.SkippedDuplicate)))
            {
                failed++;
            }
            else if (statuses.Any(status => status is IPhoneImportItemStatus.Imported or IPhoneImportItemStatus.ImportedDuplicate))
            {
                imported++;
            }
            else
            {
                skipped++;
            }
        }

        return (imported, skipped, failed, notStarted);
    }

    /// <summary>Any thread: a file the running import added, kept (the first two rows' worth) for the result's pictures.</summary>
    private void RememberIPhoneResultFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        lock (iphoneResultGate)
        {
            AddIPhoneResultFile(iphoneResultPaths, path);
        }
    }

    /// <summary>A file once, whatever reports it again: the last file is in every report until the next one (T73e).</summary>
    internal static void AddIPhoneResultFile(List<string> paths, string path)
    {
        if (paths.Count < 16 && !paths.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            paths.Add(path);
        }
    }

    private void ApplyIPhoneImportResult(IPhoneImportExecutionResult result)
    {
        IPhoneImportImportedCount = result.ImportedCount;
        IPhoneImportSkippedDuplicates = result.SkippedDuplicates;
        IPhoneImportImportedDuplicatesCount = result.ImportedDuplicatesCount;
        IPhoneImportFailedCount = result.FailedCount;
        IPhoneImportPossiblyICloudCount = result.PossiblyICloudCount;
        IPhoneImportUnsupportedCount = result.UnsupportedCount;
        IPhoneImportInaccessibleCount = result.InaccessibleCount;
        IPhoneImportSummary = result.TotalItems == 0
            ? result.UserMessage ?? "No new/unknown iPhone media to import."
            : result.SkipExactDuplicates
                ? $"Imported {result.ImportedCount}, skipped duplicates {result.SkippedDuplicates}, failed {result.FailedCount}. Exact duplicate check used staged SHA-256."
                : $"Imported {result.ImportedCount}, imported duplicate copies {result.ImportedDuplicatesCount}, failed {result.FailedCount}. Exact duplicates were allowed for this run.";
        IPhoneImportWarningBanner = BuildIPhoneImportWarningBanner(result);

        // Recovery steps, once each, most useful first.
        IPhoneImportRecoveryActions.Clear();
        foreach (var action in (result.ItemResults ?? [])
                     .SelectMany(item => item.RecoveryActions ?? [])
                     .GroupBy(action => action.Code)
                     .Select(group => group.First())
                     .OrderBy(action => action.Priority))
        {
            IPhoneImportRecoveryActions.Add(DescribeIPhoneRecovery(action));
        }

        if (IPhoneImportRecoveryActions.Count == 0 && result.TotalItems == 0)
        {
            foreach (var action in IPhoneImportErrorAdvisor.GetRecoveryActions(IPhoneImportErrorCodes.DeviceNotConnected))
            {
                IPhoneImportRecoveryActions.Add(DescribeIPhoneRecovery(action));
            }
        }

        // Done, Details: one line for each reason (T133: before, one line per file, often the same words six times), with
        // how many and the first few names.
        IPhoneImportItemResults.Clear();
        foreach (var line in DescribeIPhoneFailuresByReason(result.ItemResults ?? []))
        {
            IPhoneImportItemResults.Add(line);
        }

        // The result counts items, as the confirmation did (a Live Photo is one); Details names each file.
        var (importedItems, skippedItems, failedCount, notStartedItems) = SummarizeIPhoneImport(result);
        IPhoneFailureText = failedCount switch
        {
            0 => "",
            _ => PearlText.Plural(Strings.IPhone_ItemsCouldNotBeCopied, failedCount)
        };
        IsIPhoneResultDetailsOpen = false;
        IPhoneFilesChangedText = DescribeIPhoneFilesChanged(result);
        // Never "everything": what was chosen of what the iPhone showed on this connection (T73c).
        IPhoneResultShownText = PearlText.Plural(Strings.IPhone_ResultShown, IPhoneFoundCount);
        IPhoneICloudText = result.PossiblyICloudCount switch
        {
            0 => "",
            var count => PearlText.Plural(Strings.IPhone_OnlyInICloud, count)
        };
        // T133: files deleted on the phone since the check are neither new nor "couldn't copy": one line says how many.
        IPhoneNotOnIPhoneText = result.NotOnIPhoneCount switch
        {
            0 => "",
            var count => PearlText.Plural(Strings.IPhone_NotOnIPhoneAnyMore, count)
        };
        // T133 (T59): the iPhone converted photos while they were copied: it gives copies, not the originals.
        IPhoneConvertedText = result.ConvertedCopiesCount > 0 ? Strings.IPhone_GivesConvertedCopies : "";

        // The title: how many. The line under it: where to, from what.
        var destination = ShortenPathMiddle(IPhoneDestinationFolderPath, 40);
        iphoneImportFinishedAt = result.FinishedAtUtc ?? DateTimeOffset.UtcNow;
        // Nothing at all was done (never a green check for "0 copied").
        IsIPhoneResultFailed = importedItems == 0 && skippedItems == 0 && !result.Stopped;
        IsIPhoneResultPartial = !IsIPhoneResultFailed && (result.Stopped || failedCount > 0);
        var lostDevice = result.StopReason is IPhoneImportStopReasons.DeviceDisconnected or IPhoneImportStopReasons.DeviceLocked
            or IPhoneImportStopReasons.DeviceNotResponding or IPhoneImportStopReasons.DeviceChanged;
        iphoneLeftCount = notStartedItems;
        IPhoneImportOutcome = result switch
        {
            _ when lostDevice => ImportOutcome.LostIPhone,
            { Stopped: true } => ImportOutcome.Stopped,
            _ when IsIPhoneResultFailed => ImportOutcome.NothingCopied,
            _ when failedCount > 0 => ImportOutcome.WithProblems,
            _ when importedItems == 0 && skippedItems > 0 => ImportOutcome.AlreadyInLibrary,
            _ => ImportOutcome.Copied
        };
        // A stop says what was copied and what is left; never "finished" (T55, I4). A result with failures says so (I10).
        var copiedAndLeft = PearlText.Format(Strings.IPhone_CopiedAndLeft, importedItems, notStartedItems);
        IPhoneResultTitle = result switch
        {
            { StopReason: IPhoneImportStopReasons.DeviceDisconnected } => PearlText.Format(Strings.IPhone_ResultStoppedDisconnected, copiedAndLeft),
            { StopReason: IPhoneImportStopReasons.DeviceLocked } => PearlText.Format(Strings.IPhone_ResultStoppedLocked, copiedAndLeft),
            { StopReason: IPhoneImportStopReasons.DeviceNotResponding } => PearlText.Format(Strings.IPhone_ResultStoppedNotResponding, copiedAndLeft),
            { StopReason: IPhoneImportStopReasons.DeviceChanged } => PearlText.Format(Strings.IPhone_ResultStoppedChanged, copiedAndLeft),
            { Stopped: true } => PearlText.Format(Strings.IPhone_ResultStopped, copiedAndLeft),
            _ when IsIPhoneResultFailed => Strings.IPhone_NothingWasCopied,
            _ when failedCount > 0 => PearlText.Format(Strings.IPhone_ResultCopiedWithFailures, importedItems, failedCount),
            _ when importedItems == 0 && skippedItems > 0 => Strings.IPhone_AlreadyInYourLibrary,
            _ => IPhoneMediaCopied(importedItems)
        };
        IPhoneResultSubtitle = lostDevice
            ? PearlText.Plural(Strings.IPhone_LeftOnIPhone, notStartedItems, result.StopReason switch
            {
                IPhoneImportStopReasons.DeviceLocked => Strings.IPhone_LeftUnlock,
                IPhoneImportStopReasons.DeviceNotResponding => Strings.IPhone_LeftReplug,
                IPhoneImportStopReasons.DeviceChanged => Strings.IPhone_LeftOtherIPhone,
                _ => Strings.IPhone_LeftReconnect
            })
            : result.Stopped
            ? PearlText.Format(Strings.IPhone_SavedToStopped, destination, ShortDeviceName(lastIPhoneImportDeviceName))
            : IsIPhoneResultFailed
                ? result.TotalItems == 0 && !string.IsNullOrWhiteSpace(result.UserMessage)
                    ? result.UserMessage
                    : Strings.IPhone_NothingAddedShowWhich
                // T65: what couldn't be copied is said once, by its figure with Show which (and the iCloud line when that
                // is why); the line under the title says only where to and from what.
                : PearlText.Format(Strings.IPhone_SavedTo, destination, ShortDeviceName(lastIPhoneImportDeviceName));

        // One word for each (I17): Copied, Already in library, Left, Couldn't copy.
        IPhoneResultStats.Clear();
        IPhoneResultStats.Add(new ImportResultStat($"{PearlFormat.Number(importedItems)}", Strings.IPhone_StatCopied));
        if (result.SkipExactDuplicates || skippedItems > 0)
        {
            IPhoneResultStats.Add(new ImportResultStat($"{PearlFormat.Number(skippedItems)}", Strings.IPhone_FilterInLibrary));
        }

        if (result.Stopped)
        {
            IPhoneResultStats.Add(new ImportResultStat($"{PearlFormat.Number(notStartedItems)}", Strings.IPhone_StatLeft));
        }

        if (failedCount > 0)
        {
            IPhoneResultStats.Add(new ImportResultStat($"{PearlFormat.Number(failedCount)}", Strings.IPhone_StatCouldNotCopy, IsWarning: true, HasDetails: true));
        }

        ShowIPhoneResultFiles(importedItems);
        HasIPhoneImportCompleted = true;
        OnPropertyChanged(nameof(HasIPhoneRecoveryActions));
        OnPropertyChanged(nameof(HasIPhoneImportWarningBanner));
    }

    private void ShowIPhoneResultFiles(int imported)
    {
        string[] paths;
        lock (iphoneResultGate)
        {
            paths = [.. iphoneResultPaths];
        }

        IPhoneResultSamples.Clear();
        var shown = ImportSampleCount(paths.Length, imported);
        foreach (var path in paths.Take(shown))
        {
            var item = new ImportPreviewItem(path);
            IPhoneResultSamples.Add(item);
            item.Load();
        }

        if (imported > shown && shown > 0)
        {
            IPhoneResultSamples.Add(new ImportMoreTile($"+{PearlFormat.Number(imported - shown)}"));
        }
    }

    private static string BuildIPhoneImportWarningBanner(IPhoneImportExecutionResult result)
    {
        if (result.DeviceDisconnectedCount > 0)
        {
            return Strings.IPhone_BannerDisconnected;
        }

        if (result.AccessDeniedCount > 0 || result.InaccessibleCount > 0)
        {
            return Strings.IPhone_BannerCouldNotRead;
        }

        if (result.UnsupportedCount > 0)
        {
            return Strings.IPhone_BannerUnsupported;
        }

        // Items only in iCloud have a line of their own, with the count and what to do (I9). Other failures are said by
        // their figure ("N couldn't copy · Show which"): no banner repeats it (T65).
        return "";
    }

    /// <summary>
    /// T133: the files that weren't imported, one line for each reason: "Reason — 6: IMG_2046.JPG, IMG_2047.JPG, IMG_2048.JPG
    /// and 3 more". Files deleted on the phone are not among them (they have a line of their own).
    /// </summary>
    internal static IReadOnlyList<string> DescribeIPhoneFailuresByReason(IEnumerable<IPhoneImportItemResult> items)
        => items
            .Where(item => item.Status is not (IPhoneImportItemStatus.Imported or IPhoneImportItemStatus.ImportedDuplicate
                or IPhoneImportItemStatus.SkippedDuplicate or IPhoneImportItemStatus.NotOnIPhone))
            .GroupBy(item => DescribeIPhoneFailure(item.ErrorCode).TrimEnd('.', ' '), StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .Select(group =>
            {
                var names = string.Join(", ", group.Select(item => item.OriginalFilename).Take(3));
                return group.Count() > 3
                    ? PearlText.Format(Strings.IPhone_FailureReasonLineMore, group.Key, group.Count(), names, group.Count() - 3)
                    : PearlText.Format(Strings.IPhone_FailureReasonLine, group.Key, group.Count(), names);
            })
            .ToList();

    /// <summary>Why an item was not imported, in plain words (the executor's error codes).</summary>
    internal static string DescribeIPhoneFailure(string? code) => code switch
    {
        IPhoneImportErrorCodes.FileChangedOnIPhone => Strings.IPhone_FailureChangedOnIPhone,
        IPhoneImportErrorCodes.NotOnIPhone => Strings.IPhone_FailureNotOnIPhone,
        IPhoneImportErrorCodes.PossiblyInICloud or IPhoneImportErrorCodes.FileUnavailable or IPhoneImportErrorCodes.StagedFileEmpty
            => Strings.IPhone_FailureICloud,
        IPhoneImportErrorCodes.DeviceLocked or IPhoneImportErrorCodes.AccessDenied or IPhoneImportErrorCodes.DeviceNotTrusted
            or IPhoneImportErrorCodes.DeviceAccessUnknown
            => Strings.IPhone_FailureAccess,
        IPhoneImportErrorCodes.DeviceDisconnected or IPhoneImportErrorCodes.TransferInterrupted or IPhoneImportErrorCodes.DeviceNotConnected
            => Strings.IPhone_FailureDisconnected,
        IPhoneImportErrorCodes.UnsupportedFileType or IPhoneImportErrorCodes.UnsupportedCodec or IPhoneImportErrorCodes.UnsupportedBackend
            => Strings.IPhone_FailureUnsupported,
        IPhoneImportErrorCodes.StagedFileSizeMismatch or IPhoneImportErrorCodes.HashMismatch
            => Strings.IPhone_FailureMismatch,
        IPhoneImportErrorCodes.HashCalculationFailed
            => Strings.IPhone_FailureHash,
        "FINALIZATION_PENDING_RECOVERY"
            => Strings.IPhone_FailurePendingRecovery,
        IPhoneImportErrorCodes.CopyFailed or IPhoneImportErrorCodes.StagingWriteFailed or IPhoneImportErrorCodes.AssetCreateFailed
            or IPhoneImportErrorCodes.SidecarWriteFailed
            => Strings.IPhone_FailureSave,
        _ => Strings.IPhone_FailureOther
    };

    /// <summary>A recovery step, in plain words (the executor's recovery action codes).</summary>
    internal static string DescribeIPhoneRecovery(IPhoneImportRecoveryAction action) => action.Code switch
    {
        IPhoneImportRecoveryActionCodes.UnlockIPhone => Strings.IPhone_RecoveryUnlock,
        IPhoneImportRecoveryActionCodes.TrustThisComputer => Strings.IPhone_RecoveryTrust,
        IPhoneImportRecoveryActionCodes.ReconnectCable => Strings.IPhone_RecoveryCable,
        IPhoneImportRecoveryActionCodes.KeepOriginalsDownloaded => Strings.IPhone_RecoveryKeepOriginals,
        IPhoneImportRecoveryActionCodes.TryAgain => Strings.IPhone_RecoveryTryAgain,
        IPhoneImportRecoveryActionCodes.CheckWindowsPhotosAccess => Strings.IPhone_RecoveryCheckWindows,
        IPhoneImportRecoveryActionCodes.UseFolderFallback => Strings.IPhone_RecoveryFolderFallback,
        IPhoneImportRecoveryActionCodes.UnsupportedFormat => Strings.IPhone_FailureUnsupported,
        IPhoneImportRecoveryActionCodes.ScanAgain => Strings.IPhone_RecoveryScanAgain,
        _ => action.Message
    };

    private void ShowIPhoneImportedPhotos()
    {
        if (lastIPhoneImportSessionId is not { } sessionId)
        {
            return;
        }

        var when = PearlText.Date((iphoneImportFinishedAt ?? DateTimeOffset.Now).ToLocalTime(), "d MMM");
        ShowImportSessionPhotos(sessionId, lastIPhoneImportDeviceName, $"{lastIPhoneImportDeviceName}, {when}");
    }

    /// <summary>Back to the scan: what this session imported (or tried) can't be chosen again; nothing is selected.</summary>
    private Task ImportMoreFromIPhoneAsync()
        => RunGuardedAsync(async () =>
        {
            IPhoneNotice = "";
            if (HasActionableIPhoneSession)
            {
                var paths = RequirePaths();
                await FlushIPhoneSelectionAsync().ConfigureAwait(true);
                await coordinator.ClearIPhoneSelectionAsync(paths, IPhoneScanImportSessionId).ConfigureAwait(true);
                var items = (await coordinator.GetIPhoneScanItemsAsync(paths, IPhoneScanImportSessionId).ConfigureAwait(true))
                    .ToDictionary(item => item.Id, StringComparer.Ordinal);
                foreach (var row in IPhoneMediaCandidates)
                {
                    row.IsSelected = false;
                    if (items.TryGetValue(row.CandidateId, out var item))
                    {
                        row.ItemStatus = item.Status;
                    }
                }

                IPhoneSelectionPreset = IPhoneSelectionPresets.Manual;
                RefreshIPhoneCounts();
            }

            HasIPhoneImportCompleted = false;
        }, Strings.IPhone_ImportMoreFailed);

    /// <summary>The counts and the grid after items changed (a scan, an import, Import more): the picker groups them again.</summary>
    private void RefreshIPhoneCounts() => RebuildIPhonePicker();

    /// <summary>Design capture only: an import's working state, part way, with the photos just copied.</summary>
    internal void ShowIPhoneImportingForCapture(int processed, int total, int duplicates, IReadOnlyList<string> recentFiles)
    {
        IsIPhoneImportProgressIndeterminate = false;
        IPhoneImportProgressValue = total == 0 ? 0 : processed / (double)total;
        IPhoneImportProgressTitle = $"Copying {processed:N0} of {total:N0}" + (duplicates > 0 ? $" · {duplicates:N0} duplicates skipped" : "");
        IPhoneImportRibbon.Clear();
        foreach (var file in recentFiles)
        {
            IPhoneImportRibbon.Remember(file);
            IPhoneImportRibbon.Apply();
        }
    }

    private void RaiseIPhoneImportState()
    {
        foreach (var name in new[]
                 {
                     nameof(IPhoneImportState), nameof(IsIPhoneNotConnected), nameof(IsIPhoneNotReady), nameof(IsIPhoneReadyToScan),
                     nameof(IsIPhoneScanning), nameof(IsIPhoneScanFailed), nameof(IsIPhoneReviewed), nameof(IsIPhoneImporting),
                     nameof(IsIPhoneDone), nameof(IsIPhoneStartVisible), nameof(IsIPhoneGridVisible), nameof(IsIPhoneBarVisible),
                     nameof(IsIPhoneDeviceStripVisible), nameof(IPhoneDeviceName), nameof(IsIPhoneDeviceReady),
                     nameof(IPhoneDeviceStatusText), nameof(IPhoneStartText), nameof(IPhoneScanFailedTitle),
                     nameof(IPhoneScanFailedText), nameof(IPhoneScanStatusLine), nameof(IPhonePartialText),
                     nameof(IsIPhonePartialAcknowledgeVisible), nameof(IPhoneImportBlockReason), nameof(HasIPhoneImportBlockReason),
                     nameof(IPhoneImportButtonText), nameof(IPhoneBarText), nameof(HasIPhoneDestination), nameof(HasNoIPhoneDestination),
                     nameof(IPhoneDestinationShort), nameof(IPhoneStopText), nameof(IPhoneStopHint),
                     nameof(IPhonePickerDetailText), nameof(IPhonePickerTotalText), nameof(IsIPhonePickerDetailWarning),
                     nameof(IsIPhonePageHeaderVisible), nameof(IPhoneShowcaseName),
                     nameof(IsIPhoneShowcaseConnected), nameof(IPhoneShowcaseStatusText), nameof(IPhoneShowcaseStatusTone),
                     nameof(IPhoneShowcaseLine), nameof(HasIPhoneShowcaseLine), nameof(IsIPhoneShowcaseLineScan),
                     nameof(IsIPhoneStatsVisible), nameof(IPhoneCountsLine),
                     nameof(IPhoneTroubleSummary), nameof(IPhoneDoneNextText), nameof(IsIPhoneResultSuccess),
                     nameof(IsIPhoneResultStopped), nameof(IsIPhoneResultProblem), nameof(IsIPhoneCheckStripVisible),
                     nameof(IsIPhonePartialWarningVisible), nameof(HasIPhoneNewItems), nameof(HasIPhoneHiddenFolders), nameof(HasIPhoneAboutCompare), nameof(IsIPhoneAboutCompareInLine)
                 })
        {
            OnPropertyChanged(name);
        }

        UpdateIPhoneThumbnailPause();
        RaiseIPhonePickerCommandState();
        iphoneStartCommand?.RaiseCanExecuteChanged();
        stopIPhoneCommand?.RaiseCanExecuteChanged();
        showIPhoneImportedPhotosCommand?.RaiseCanExecuteChanged();
        iphoneImportMoreCommand?.RaiseCanExecuteChanged();
        iphoneDoneNextCommand?.RaiseCanExecuteChanged();
        RaiseIPhoneHelpState();
    }
}
