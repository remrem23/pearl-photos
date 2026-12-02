using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>What the page waits for before it goes on reading the iPhone by itself (T73b).</summary>
public enum IPhoneWait
{
    None,

    /// <summary>The cable was pulled: reading goes on when it is plugged in again.</summary>
    Disconnected,

    /// <summary>The iPhone locked (or stopped trusting this PC): reading goes on when it is unlocked.</summary>
    Locked,

    /// <summary>It showed only part of its photos (T73c): that lasts for the connection, so reading goes on after plugging in again.</summary>
    Replug
}

/// <summary>Where the check of the iPhone stands on screen (T73d): the bar's four looks; None is a finished check, no bar.</summary>
public enum IPhoneCheckPhase
{
    None,

    /// <summary>The iPhone isn't ready yet, or its folders are being listed: nothing is read, how long is unknown.</summary>
    Preparing,

    /// <summary>Files are being read: the bar shows the real share of them.</summary>
    Reading,

    /// <summary>It waits for the iPhone (locked, plug in again): the bar holds still in the warning colour.</summary>
    Waiting,

    /// <summary>Ended before the end (Stop, or the iPhone kept failing): no bar, and the page says the list may miss new files.</summary>
    Stopped
}

/// <summary>
/// How many files a check has read of how many (T73d). A check is many short runs, each reporting only its own files, and
/// each starts with the newest month again: so what the bar shows comes from what is left, and it never goes back within a
/// pass. A further pass (Scan again's older months) adds its files to the total.
/// </summary>
internal sealed class IPhoneCheckTally
{
    private bool nextPass;

    public int Total { get; private set; }

    public int Done { get; private set; }

    public int MonthsTotal { get; private set; }

    public int MonthsDone { get; private set; }

    public bool HasFigures => Total > 0;

    public double Share => Total > 0 ? Math.Clamp(Done / (double)Total, 0, 1) : 0;

    public void Reset()
    {
        Total = Done = MonthsTotal = MonthsDone = 0;
        nextPass = false;
    }

    public void BeginNextPass() => nextPass = true;

    public void Observe(int filesToRead, int filesRead, int monthsToRead, int monthsRead)
    {
        var filesLeft = Math.Max(0, filesToRead - filesRead);
        var monthsLeft = Math.Max(0, monthsToRead - monthsRead);
        if (Total == 0)
        {
            Total = filesToRead;
            Done = Math.Min(filesRead, Total);
            MonthsTotal = monthsToRead;
            MonthsDone = Math.Min(monthsRead, MonthsTotal);
            nextPass = false;
            return;
        }

        if (nextPass || filesLeft > Total)
        {
            Total = Done + filesLeft;
            MonthsTotal = MonthsDone + monthsLeft;
            nextPass = false;
            return;
        }

        Done = Math.Max(Done, Total - filesLeft);
        MonthsDone = Math.Max(MonthsDone, MonthsTotal - monthsLeft);
    }
}

/// <summary>
/// The fast rescan on screen (T73b, D22). A known iPhone shows its saved list at once, honestly marked as being checked;
/// Pearl then reads in steps, in the background, what is new or changed, newest month first, and puts each step's list
/// on screen with the ticks kept. A pulled cable, a lock or Pearl closing lose nothing: when the iPhone is back, reading
/// goes on by itself. Once that is read, "New since last time" shows what came since the last visit, and reading is done.
/// Months whose count didn't change are read again only by Scan again (the owner's call, T73c).
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private static readonly IReadOnlySet<string> NoIPhoneKeys = new HashSet<string>(StringComparer.Ordinal);

    private CancellationTokenSource? iphoneCheckStop;
    private Task iphoneCheckTask = Task.CompletedTask;
    private bool isIPhoneChecking;
    private bool iphoneCheckPausedForImport;
    private bool iphoneCheckEndedEarly;
    private int iphoneCheckFailures;
    private bool iphoneCheckWasUnfinished;
    private bool iphoneShortWaitWas;
    private readonly IPhoneCheckTally iphoneCheckTally = new();
    private IPhoneWait iphoneWait;
    private DateTimeOffset iphoneWaitRetryAt;
    private string iphoneCheckLine = "";
    private IPhoneScanProgress? iphoneCheckProgress;
    private bool iphoneQuietRetry;
    private int iphoneShortListings;
    private bool iphoneAcceptShortListing;
    private bool iphoneRecheckWanted;
    private bool iphoneRecheckDone;
    private DateTimeOffset? iphoneRecheckSince;
    private string? iphoneMemoryDeviceId;
    private IReadOnlySet<string> iphoneNewKeys = NoIPhoneKeys;
    private bool iphoneThumbnailTurn;
    private RelayCommand? importIPhoneNewCommand;
    private RelayCommand? stopIPhoneCheckCommand;

    /// <summary>The first step of a scan: short, so the newest month is on screen soon (T73a: ≈30 s on the 15 Pro).</summary>
    internal int IPhoneFirstStepSeconds { get; set; } = 20;

    /// <summary>Each later step: thumbnails and an import get their turn between steps.</summary>
    internal int IPhoneStepSeconds { get; set; } = 45;

    /// <summary>T133: a step that reaches its time limit makes the next one twice as long, up to this.</summary>
    internal int IPhoneLongestStepSeconds { get; set; } = 300;

    /// <summary>T133: when this connection's reading began: months read in full since are not read again by later steps.</summary>
    private DateTimeOffset? iphoneReadSince;

    /// <summary>The longest the thumbnails on screen are read between two steps.</summary>
    internal TimeSpan IPhoneThumbnailTurn { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a new list gets to come on screen before its thumbnails' turn is measured.</summary>
    internal TimeSpan IPhoneThumbnailTurnSettle { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>How often a locked iPhone is tried again while its list is on screen.</summary>
    internal TimeSpan IPhoneLockedRetry { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The iPhone page looks for an iPhone when it opens (the app; tests press Check for iPhone).</summary>
    private bool AutoDetectIPhoneOnOpen => EnableBackgroundWork;

    /// <summary>Pearl reads the iPhone in the background while its list is on screen.</summary>
    public bool IsIPhoneChecking
    {
        get => isIPhoneChecking;
        private set
        {
            if (SetProperty(ref isIPhoneChecking, value))
            {
                RaiseIPhoneCheckState();
            }
        }
    }

    public IPhoneWait IPhoneWaitingFor => iphoneWait;

    /// <summary>The reading in the background, for tests: done when Pearl stops reading (finished, waiting, paused).</summary>
    internal Task IPhoneCheckTask => iphoneCheckTask;

    /// <summary>What Pearl waits for, in words: the title of the held bar, and the note after a second short listing.</summary>
    public string IPhoneCheckLine
    {
        get => iphoneCheckLine;
        private set
        {
            if (SetProperty(ref iphoneCheckLine, value ?? ""))
            {
                RaiseIPhoneCheckState();
            }
        }
    }

    /// <summary>A note over the grid after a check that ended with what the iPhone gave (short again): nothing is waited for.</summary>
    public bool IsIPhoneCheckStripVisible
        => IsIPhoneGridVisible && IPhoneCheckLine.Length > 0 && iphoneWait == IPhoneWait.Replug && iphoneAcceptShortListing;

    /// <summary>
    /// The check isn't finished (T73d): the iPhone is being read, or Pearl waits for it to go on. Until it ends, the list can
    /// be looked through but not ticked or imported from. It always ends: by the end of the reading, by Stop, by the iPhone
    /// going away, or after a few reads in a row that fail. The first short listing has no Stop: plugging in again ends it (T80).
    /// </summary>
    public bool IsIPhoneCheckUnfinished
        => IsIPhoneScanInProgress || IsIPhoneChecking || iphoneQuietRetry
           || iphoneWait == IPhoneWait.Locked || (iphoneWait == IPhoneWait.Replug && !iphoneAcceptShortListing);

    /// <summary>
    /// The first short listing (T80): Pearl asks to plug in again and nothing is done until then. No Stop and no bar, nothing
    /// asked of the iPhone (no thumbnails): plugging in again is the way on, and short again opens what it showed.
    /// </summary>
    public bool IsIPhoneShortListingWait => iphoneWait == IPhoneWait.Replug && !iphoneAcceptShortListing;

    /// <summary>The bar's second row, its progress and Stop: there unless Pearl only asks to plug in again.</summary>
    public bool IsIPhoneCheckBarProgressVisible => !IsIPhoneShortListingWait;

    /// <summary>The bar's look: on the scan's card and over the list; never over a copy or its result.</summary>
    public IPhoneCheckPhase IPhoneCheckPhase
    {
        get
        {
            if (IsIPhoneImportInProgress || HasIPhoneImportCompleted || !(IsIPhoneGridVisible || IsIPhoneScanning))
            {
                return IPhoneCheckPhase.None;
            }

            if (!IsIPhoneCheckUnfinished)
            {
                return iphoneCheckEndedEarly ? IPhoneCheckPhase.Stopped : IPhoneCheckPhase.None;
            }

            return iphoneWait != IPhoneWait.None || iphoneQuietRetry ? IPhoneCheckPhase.Waiting
                : iphoneCheckTally.HasFigures ? IPhoneCheckPhase.Reading
                : IPhoneCheckPhase.Preparing;
        }
    }

    public bool IsIPhoneCheckBarVisible => IPhoneCheckPhase is IPhoneCheckPhase.Preparing or IPhoneCheckPhase.Reading or IPhoneCheckPhase.Waiting;

    public string IPhoneCheckBarTitle => IPhoneCheckPhase switch
    {
        IPhoneCheckPhase.Preparing => Strings.IPhone_CheckPreparing,
        IPhoneCheckPhase.Reading => Strings.IPhone_CheckReading,
        IPhoneCheckPhase.Waiting => IPhoneCheckLine,
        _ => ""
    };

    /// <summary>"412 of 535 files · month 1 of 2"; held, the same files; before any file, that nothing is read yet.</summary>
    public string IPhoneCheckBarFigures
    {
        get
        {
            var files = iphoneCheckTally.HasFigures ? PearlText.Plural(Strings.IPhone_CheckFiles, iphoneCheckTally.Total, Number(iphoneCheckTally.Done)) : "";
            switch (IPhoneCheckPhase)
            {
                case IPhoneCheckPhase.Preparing:
                    // The scan of an iPhone without photo folders it can list counts what it finds as it goes (T64).
                    return IsIPhoneScanInProgress && iphoneScanFound > 0 ? PearlText.Format(Strings.IPhone_CheckFound, Number(iphoneScanFound)) : Strings.IPhone_CheckNothingReadYet;
                case IPhoneCheckPhase.Reading when iphoneCheckTally.MonthsTotal > 1:
                    var month = Math.Min(iphoneCheckTally.MonthsDone + 1, iphoneCheckTally.MonthsTotal);
                    return PearlText.Format(IPhoneKeepsMonths ? Strings.IPhone_CheckFilesMonth : Strings.IPhone_CheckFilesFolder, files, Number(month), Number(iphoneCheckTally.MonthsTotal));
                case IPhoneCheckPhase.Reading or IPhoneCheckPhase.Waiting:
                    return IsIPhoneShortListingWait ? "" : files;
                default:
                    return "";
            }
        }
    }

    /// <summary>The bar's real share of files; empty while nothing is known about them.</summary>
    public double IPhoneCheckProgressValue => iphoneCheckTally.Share;

    /// <summary>How much is left isn't known yet: a segment runs along the bar, without a share (a still bar when Windows' animations are off).</summary>
    public bool IsIPhoneCheckBarRunning => IPhoneCheckPhase == IPhoneCheckPhase.Preparing;

    public bool IsIPhoneCheckWaiting => IPhoneCheckPhase == IPhoneCheckPhase.Waiting;

    /// <summary>Reading goes on (or waits for the iPhone), or ended early: the list shown is known not to be the whole iPhone.</summary>
    internal bool IsIPhoneReadingOn => IsIPhoneChecking || iphoneWait != IPhoneWait.None || iphoneCheckEndedEarly;

    /// <summary>Stop: on the bar, unless Pearl only asks to plug in again (T80). What was read stays; Pearl goes on the next time the iPhone is connected.</summary>
    public ICommand StopIPhoneCheckCommand
        => stopIPhoneCheckCommand ??= new RelayCommand(_ => StopIPhoneCheck(), () => IsIPhoneCheckUnfinished && !IsIPhoneShortListingWait);

    // New since last time (D) ----------------------------------------------------------------------------------------

    /// <summary>"New since last time": first seen on this iPhone since its last visit, not in the library. Nothing is ticked.</summary>
    public ObservableCollection<IPhoneMediaCandidateRowViewModel> IPhoneNewItems { get; } = [];

    /// <summary>The block's pictures: the newest few (the count says how many in all).</summary>
    public ObservableCollection<IPhoneMediaCandidateRowViewModel> IPhoneNewSamples { get; } = [];

    public bool HasIPhoneNewItems => IPhoneNewItems.Count > 0 && IsIPhoneReviewed && !IsIPhoneCheckUnfinished;

    /// <summary>"2 new since 29 Oct · 184 MB".</summary>
    public string IPhoneNewTitle
    {
        get
        {
            var count = IPhoneNewItems.Count;
            var bytes = IPhoneNewItems.Sum(row => (row.FileSizeBytes ?? 0) + (row.LivePartner?.FileSizeBytes ?? 0));
            var title = PearlText.Plural(
                IPhoneNewItems.All(row => row.IsVideo && !row.IsLive) ? Strings.IPhone_NewVideos
                : IPhoneNewItems.Any(row => row.IsVideo && !row.IsLive) ? Strings.IPhone_NewItems
                : Strings.IPhone_NewPhotos,
                count);
            return bytes > 0
                ? $"{title} · {DesktopMetadataFormatter.FormatFileSize(bytes)}"
                : title;
        }
    }

    public string IPhoneNewMoreText => IPhoneNewItems.Count > IPhoneNewSamples.Count ? $"+{PearlFormat.Number(IPhoneNewItems.Count - IPhoneNewSamples.Count)}" : "";

    public bool HasIPhoneNewMore => IPhoneNewMoreText.Length > 0;

    /// <summary>"Import new": exactly these are ticked, then the usual question before copying.</summary>
    public ICommand ImportIPhoneNewCommand
        => importIPhoneNewCommand ??= new RelayCommand(_ => _ = ImportIPhoneNewAsync(), () => HasIPhoneNewItems && !IsBusy && !IsIPhoneImportInProgress && !IsIPhoneCheckUnfinished);

    // Known iPhone: the saved list at once (C) ------------------------------------------------------------------------

    /// <summary>
    /// After detection: a known iPhone's saved list on screen at once (no iPhone read, &lt; 1 s), marked "Checking…",
    /// and the check starts. Nothing when Pearl knows nothing of it, or a list is on screen or work runs already.
    /// </summary>
    private async Task ShowSavedIPhoneListAsync()
    {
        if (IPhoneDevices.FirstOrDefault()?.Device is not { } device
            || HasActionableIPhoneSession || IsIPhoneScanInProgress || IsIPhoneImportInProgress || IsIPhoneChecking || HasIPhoneImportCompleted)
        {
            return;
        }

        NoteIPhoneMemoryDevice(device.DeviceId);
        var saved = await coordinator.PlanSavedIPhoneListAsync(RequirePaths(), device).ConfigureAwait(true);
        if (saved is null || saved.TotalFound == 0)
        {
            // Nothing saved of this iPhone: it is new to Pearl, and "Before your first import" can show (T142).
            NoteIPhoneUnknown(device.DeviceId);
            return;
        }

        iphoneScanFinishedAt = saved.FinishedAtUtc;
        iphoneWait = IPhoneWait.None;
        iphoneCheckEndedEarly = false;
        iphoneCheckFailures = 0;
        iphoneCheckTally.Reset();
        // The list comes on screen already being checked: there is no moment it can be ticked or imported from.
        IsIPhoneChecking = true;
        try
        {
            await ApplyIPhoneScanResultAsync(saved, CancellationToken.None).ConfigureAwait(true);
            // Only now: until the list is there, an attempt without one reads as a failed scan.
            hasIPhoneScanAttempted = true;
            await RefreshIPhoneHiddenAsync(device.DeviceId).ConfigureAwait(true);
        }
        catch
        {
            IsIPhoneChecking = false;
            throw;
        }

        StatusMessage = $"Showing the saved list of {ShortDeviceName(device.DisplayName)} ({saved.TotalFound:N0}). Pearl checks it against the iPhone now.";
        RaiseIPhonePresentationState();
        StartIPhoneCheck();
    }

    /// <summary>Another iPhone than the one read so far: what this run knew of the last one doesn't carry over.</summary>
    private void NoteIPhoneMemoryDevice(string deviceId)
    {
        if (string.Equals(iphoneMemoryDeviceId, deviceId, StringComparison.Ordinal))
        {
            return;
        }

        iphoneMemoryDeviceId = deviceId;
        iphoneRecheckSince = null;
        iphoneReadSince = null;
        iphoneRecheckWanted = false;
        iphoneRecheckDone = false;
        iphoneNewKeys = NoIPhoneKeys;
        iphoneShortListings = 0;
        iphoneAcceptShortListing = false;
        iphoneTicksKept = NoIPhoneKeys;
        RebuildIPhoneNewItems();
    }

    /// <summary>The ticks of the list the iPhone took with it, by file; they come back with the same iPhone.</summary>
    private IReadOnlySet<string> iphoneTicksKept = NoIPhoneKeys;

    /// <summary>Reading wasn't finished when the iPhone went: it goes on when the same iPhone is back.</summary>
    private bool iphoneReadOnWhenBack;

    /// <summary>
    /// The iPhone is gone, outside a copy: its list leaves the screen and the page asks to connect one (the owner's call,
    /// T73c). What was read is saved; the same iPhone's list is back at once with its ticks, and reading goes on.
    /// </summary>
    private void LetGoOfIPhoneList()
    {
        iphoneTicksKept = IPhoneMediaCandidates.Where(row => row.IsSelected).Select(IPhoneRowKey).Concat(iphoneTicksKept).ToHashSet(StringComparer.Ordinal);
        iphoneReadOnWhenBack = iphoneWait != IPhoneWait.None || IsIPhoneChecking;
        // A new connection reads the newest month again.
        iphoneReadSince = null;
        InvalidateCurrentIPhoneScanState();
        ForgetIPhoneOnScreen();
        IPhoneDevices.Clear();
        IPhoneDeviceCount = 0;
        IPhoneAccessibleCount = 0;
        OnPropertyChanged(nameof(CanScanIPhone));
        StatusMessage = IPhoneDeviceStatusMessages.NoDeviceMessage;
        RaiseIPhoneHidden();
        RaiseIPhonePresentationState();
        RaiseIPhoneCheckState();
    }

    private void ForgetIPhoneOnScreen()
    {
        iphoneWait = IPhoneWait.None;
        isIPhoneConnectionLost = false;
        iphoneScanFirstPassDone = false;
        iphoneHidden = null;
        hasIPhoneScanAttempted = false;
        iphoneCheckEndedEarly = false;
        iphoneCheckFailures = 0;
        iphoneCheckTally.Reset();
        IPhoneCheckLine = "";
        iphoneNewKeys = NoIPhoneKeys;
        RebuildIPhoneNewItems();
        UpdateIPhoneAboutCompare();
    }

    /// <summary>
    /// An iPhone is plugged in. Another one than before takes the place of whatever was on screen, ticks too. A known one
    /// shows its saved list at once and is checked, as when the page opens; one Pearl doesn't know waits for Scan.
    /// </summary>
    private async Task TakeInIPhoneAsync(CancellationToken cancellationToken)
    {
        // One at a time: a second one would wipe the list the first has just put up.
        if (!TryBeginTakingInIPhone())
        {
            return;
        }

        bool readOn;
        try
        {
            readOn = await TakeInIPhoneCoreAsync(cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            EndTakingInIPhone();
        }

        if (readOn && !HasActionableIPhoneSession)
        {
            // Plugged in before anything was saved: the reading that was going on starts over by itself.
            await ScanIPhoneAsync().ConfigureAwait(true);
        }
    }

    private int iphoneTakingIn;

    /// <summary>Detection and the saved list are on their way: the page shows nothing about the iPhone until they are there.</summary>
    private bool IsIPhoneBeingTakenIn => Volatile.Read(ref iphoneTakingIn) != 0;

    private bool TryBeginTakingInIPhone() => Interlocked.CompareExchange(ref iphoneTakingIn, 1, 0) == 0;

    private void EndTakingInIPhone()
    {
        Volatile.Write(ref iphoneTakingIn, 0);
        RaiseIPhonePresentationState();
    }

    /// <summary>True when reading was going on and should start over if nothing was saved.</summary>
    private async Task<bool> TakeInIPhoneCoreAsync(CancellationToken cancellationToken)
    {
        ApplyIPhoneDetectionResult(await coordinator.DetectIPhonesAsync(RequirePaths(), cancellationToken).ConfigureAwait(true));
        if (IPhoneDevices.FirstOrDefault()?.DeviceId is not { } deviceId)
        {
            return false;
        }

        var same = string.Equals(deviceId, iphoneMemoryDeviceId, StringComparison.Ordinal);
        var ticks = same ? iphoneTicksKept : NoIPhoneKeys;
        var readOn = same && iphoneReadOnWhenBack;
        // Kept until they stand: reading starts with the saved list, and its first list may come before the ticks are set.
        iphoneTicksKept = ticks;
        iphoneReadOnWhenBack = false;
        InvalidateCurrentIPhoneScanState();
        ForgetIPhoneOnScreen();
        NoteIPhoneMemoryDevice(deviceId);
        NoteIPhoneConnectedForHints(deviceId);
        iphoneEmptyAnswers = 0;
        await RefreshIPhoneLastImportAsync().ConfigureAwait(true);
        await ShowSavedIPhoneListAsync().ConfigureAwait(true);
        await TickIPhoneRowsAsync(ticks).ConfigureAwait(true);
        RaiseIPhoneHidden();
        return readOn;
    }


    // Reading in steps (B, C) ------------------------------------------------------------------------------------------

    /// <summary>Reading goes on in the background (nothing when it runs already).</summary>
    private void StartIPhoneCheck()
    {
        if (!iphoneCheckTask.IsCompleted)
        {
            return;
        }

        if (!HasLibrary)
        {
            IsIPhoneChecking = false;
            return;
        }

        iphoneCheckEndedEarly = false;
        iphoneCheckTask = RunIPhoneCheckAsync();
    }

    /// <summary>
    /// Reads the iPhone step by step while its list is on screen: what isn't read yet and the newest month first, then
    /// (after Scan again) the older months again. Between steps the grid's thumbnails get their turn. Each
    /// step's list replaces the one on screen with the ticks kept. A pulled cable or a lock ends it, waiting: reading goes
    /// on by itself when the iPhone is back. An import pauses it; it goes on after.
    /// </summary>
    private async Task RunIPhoneCheckAsync()
    {
        using var stop = new CancellationTokenSource();
        iphoneCheckStop = stop;
        IsIPhoneChecking = !iphoneQuietRetry;
        // T136: what Windows sees as the check starts, into the work log (it doesn't hold the check up).
        _ = SurveyWindowsDevicesAsync("check");
        // The list on screen first: reading starts after what shows it (the saved list, a step's result).
        await Task.Yield();
        try
        {
            var first = true;
            var stepSeconds = IPhoneStepSeconds;
            iphoneReadSince ??= DateTimeOffset.UtcNow;
            while (!stop.IsCancellationRequested && HasLibrary)
            {
                if (!first)
                {
                    await GiveIPhoneThumbnailsATurnAsync(stop.Token).ConfigureAwait(true);
                }

                await PauseAfterEmptyAnswerAsync(stop.Token).ConfigureAwait(true);

                first = false;
                var rechecking = iphoneRecheckWanted && !iphoneRecheckDone && iphoneScanFirstPassDone;
                if (rechecking)
                {
                    if (iphoneRecheckSince is null)
                    {
                        iphoneCheckTally.BeginNextPass();
                    }

                    iphoneRecheckSince ??= DateTimeOffset.UtcNow;
                }

                var step = new IPhoneScanStep(stepSeconds, rechecking, rechecking ? iphoneRecheckSince : null, iphoneAcceptShortListing, iphoneReadSince);
                iphoneCheckProgress = null;
                var result = await coordinator.ScanIPhoneMediaAsync(
                        RequirePaths(),
                        stop.Token,
                        new Progress<int>(_ => { }),
                        new Progress<IPhoneScanProgress>(ReportIPhoneCheckProgress),
                        step)
                    .ConfigureAwait(true);
                if (iphoneQuietRetry && result.TerminationReason is not (IPhoneScanTerminationReasons.AccessDenied or IPhoneScanTerminationReasons.StorageShownEmpty))
                {
                    // It answers again.
                    iphoneQuietRetry = false;
                    IsIPhoneChecking = true;
                }

                if (!await ApplyIPhoneStepAsync(result, rechecking).ConfigureAwait(true))
                {
                    break;
                }

                // T133: a step cut short by its time reads longer next time, so a large iPhone is read to its end.
                stepSeconds = result.TerminationReason == IPhoneScanTerminationReasons.TimedOut
                    ? Math.Min(stepSeconds * 2, Math.Max(IPhoneStepSeconds, IPhoneLongestStepSeconds))
                    : IPhoneStepSeconds;
            }

            // Stopped between two steps, before the next one looked at the iPhone.
            iphoneCheckEndedEarly |= stop.IsCancellationRequested && !iphoneCheckPausedForImport;
        }
        catch (OperationCanceledException)
        {
            iphoneCheckEndedEarly = !iphoneCheckPausedForImport;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The list on screen stays as it is; it is tried again shortly, a few times.
            StatusMessage = $"Pearl couldn't check the iPhone just now. {ex.Message}";
            OnIPhoneReadFailed();
        }
        finally
        {
            if (ReferenceEquals(iphoneCheckStop, stop))
            {
                iphoneCheckStop = null;
            }

            iphoneQuietRetry = false;
            IsIPhoneChecking = false;
            iphoneCheckProgress = null;
            UpdateIPhoneThumbnailPause();
            RaiseIPhonePresentationState();
            RaiseIPhoneCheckState();
        }
    }

    /// <summary>How many reads in a row may fail before the check ends, so that a broken read never locks the page for good.</summary>
    internal const int IPhoneCheckFailuresAllowed = 3;

    /// <summary>A read gave nothing usable (not a lock): tried again shortly; after a few in a row the check ends unfinished, and all opens.</summary>
    private void OnIPhoneReadFailed()
    {
        if (++iphoneCheckFailures >= IPhoneCheckFailuresAllowed)
        {
            EndIPhoneCheckEarly();
            return;
        }

        WaitForIPhone(IPhoneWait.Locked, Strings.IPhone_ReadFailedRetry);
    }

    /// <summary>The check ends before its end: the list is what was read, the page says so, and the next connection reads on.</summary>
    private void EndIPhoneCheckEarly()
    {
        iphoneWait = IPhoneWait.None;
        iphoneCheckEndedEarly = true;
        iphoneCheckFailures = 0;
        iphoneCheckTally.Reset();
        IPhoneCheckLine = "";
        RaiseIPhoneCheckState();
    }

    /// <summary>A step's read reached the end of what was asked once in this connection: the newest months are read.</summary>
    private bool iphoneScanFirstPassDone;

    /// <summary>
    /// A step's result on screen: its list (the ticks kept), the line, and whether to read on. False ends the reading:
    /// all done, the iPhone went away or locked (reading goes on when it is back), or the scan couldn't run.
    /// </summary>
    private async Task<bool> ApplyIPhoneStepAsync(IPhoneMediaScanResult result, bool rechecking)
    {
        // Swapped between two looks of the presence watch: what this run knew of the last iPhone doesn't carry over.
        if (result.Device?.DeviceId is { } deviceId)
        {
            NoteIPhoneMemoryDevice(deviceId);
        }

        // T140: nothing listed yet right after plugging in isn't "not all photos": the list stays, Pearl reads again.
        if (ReadOnQuietlyAfterEmptyAnswer(result))
        {
            return true;
        }

        // An answer that listed nothing never replaces the list on screen with one marked "not all photos" (T140).
        var hasList = result.ScanStatus is IPhoneMediaScanStatuses.Completed or IPhoneMediaScanStatuses.Partial && result.TotalFound > 0
                      && !IsNothingListedYet(result);
        if (hasList)
        {
            await ShowIPhoneStepListAsync(result).ConfigureAwait(true);
        }

        switch (result.TerminationReason)
        {
            case IPhoneScanTerminationReasons.ListedPartly:
                iphoneScanFirstPassDone = false;
                return OnIPhoneShortListing(result);
            case IPhoneScanTerminationReasons.TimedOut when hasList:
                // The step's time is up: read on (thumbnails first).
                iphoneCheckFailures = 0;
                return true;
            case IPhoneScanTerminationReasons.Exhausted when result.ScanStatus == IPhoneMediaScanStatuses.Completed:
                iphoneWait = IPhoneWait.None;
                iphoneCheckFailures = 0;
                iphoneShortListings = 0;
                iphoneAcceptShortListing = false;
                if (!iphoneScanFirstPassDone)
                {
                    iphoneScanFirstPassDone = true;
                    await RefreshIPhoneNewItemsAsync(result.Device?.DeviceId).ConfigureAwait(true);
                }

                if (iphoneRecheckWanted && !iphoneRecheckDone && !rechecking)
                {
                    // The newest months and what changed are read; the older months are read again, under the same bar.
                    return true;
                }

                iphoneRecheckDone |= rechecking;
                await RefreshIPhoneNewItemsAsync(result.Device?.DeviceId).ConfigureAwait(true);
                NoteIPhoneCheckComplete(result);
                iphoneCheckTally.Reset();
                IPhoneCheckLine = "";
                iphoneScanFinishedAt = result.FinishedAtUtc ?? DateTimeOffset.UtcNow;
                StatusMessage = $"Checked with the iPhone: {result.TotalFound:N0} {Items(result.TotalFound)}. No files were copied.";
                return false;
            case IPhoneScanTerminationReasons.DeviceDisconnected:
                // A new connection reads the newest month again, and what is new is counted after it.
                iphoneWait = IPhoneWait.Disconnected;
                LetGoOfIPhoneList();
                return false;
            case IPhoneScanTerminationReasons.AccessDenied or IPhoneScanTerminationReasons.StorageShownEmpty:
                WaitForIPhone(IPhoneWait.Locked, UnlockLine);
                return false;
            case IPhoneScanTerminationReasons.Cancelled:
                iphoneCheckEndedEarly = !iphoneCheckPausedForImport;
                return false;
            default:
                // Nothing usable came back (the iPhone didn't answer): the list stays; it is tried again shortly.
                OnIPhoneReadFailed();
                return false;
        }
    }

    /// <summary>A step's list on screen, the ticks kept by file (folder, name, size, date: the iPhone's numbers change).</summary>
    private async Task ShowIPhoneStepListAsync(IPhoneMediaScanResult result)
    {
        var selectedKeys = IPhoneMediaCandidates.Where(row => row.IsSelected).Select(IPhoneRowKey).ToHashSet(StringComparer.Ordinal);
        selectedKeys.UnionWith(iphoneTicksKept);
        // The pictures already read stay with their files: a step's list doesn't read them again from the iPhone.
        var pictures = new Dictionary<string, System.Windows.Media.ImageSource>(StringComparer.Ordinal);
        foreach (var row in IPhoneMediaCandidates.Where(row => row.Thumbnail is not null))
        {
            pictures.TryAdd(IPhoneRowKey(row), row.Thumbnail!);
        }

        await FlushIPhoneSelectionAsync().ConfigureAwait(true);
        iphoneSelectionToSave.Clear();
        iphoneScanFinishedAt = result.FinishedAtUtc ?? DateTimeOffset.UtcNow;
        await ApplyIPhoneScanResultAsync(result, CancellationToken.None).ConfigureAwait(true);
        if (pictures.Count > 0)
        {
            foreach (var row in IPhoneMediaCandidates)
            {
                if (pictures.TryGetValue(IPhoneRowKey(row), out var picture))
                {
                    IPhoneThumbnails.Adopt(row, picture);
                }
            }
        }
        if (HasActionableIPhoneSessionOrPartial(result))
        {
            await TickIPhoneRowsAsync(selectedKeys).ConfigureAwait(true);
        }

        RebuildIPhoneNewItems();
        await RefreshIPhoneHiddenAsync(result.Device?.DeviceId).ConfigureAwait(true);
        await DropEarlierIPhoneListsAsync().ConfigureAwait(true);
    }

    private async Task TickIPhoneRowsAsync(IReadOnlySet<string> keys)
    {
        if (keys.Count == 0 || !HasActionableIPhoneSession)
        {
            return;
        }

        // A tile the iPhone doesn't show now can't be ticked: its tick comes back with the month.
        iphoneTicksKept = IPhoneMediaCandidates
            .Where(row => row.Candidate.AccessStatus == IPhoneMediaAccessStatus.Inaccessible && keys.Contains(IPhoneRowKey(row)))
            .Select(IPhoneRowKey)
            .ToHashSet(StringComparer.Ordinal);
        var ids = IPhoneMediaCandidates
            .Where(row => row.IsSelectionEnabled && keys.Contains(IPhoneRowKey(row)))
            .Select(row => row.CandidateId)
            .ToArray();
        if (ids.Length > 0)
        {
            await coordinator.SetIPhoneItemsSelectionAsync(RequirePaths(), IPhoneScanImportSessionId, ids, selected: true).ConfigureAwait(true);
            var chosen = ids.ToHashSet(StringComparer.Ordinal);
            foreach (var row in IPhoneMediaCandidates)
            {
                row.IsSelected = chosen.Contains(row.CandidateId);
            }

            IPhoneSelectedCount = CountSelectedIPhoneItems();
            RefreshIPhoneCounts();
        }
    }

    /// <summary>Earlier lists were never imported from: they go, so the catalog doesn't grow with every step or scan.</summary>
    private async Task DropEarlierIPhoneListsAsync()
    {
        try
        {
            await coordinator.DropUnusedIPhoneListsAsync(RequirePaths(), IPhoneScanImportSessionId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            // Tidying only: the next step tries again.
        }
    }

    private bool HasActionableIPhoneSessionOrPartial(IPhoneMediaScanResult result) => HasActionableIPhoneSession && !string.IsNullOrWhiteSpace(result.ImportSessionId);

    private string iphoneAboutCompareText = "";

    /// <summary>
    /// A way to catch Windows hiding files (the owner's idea, T73b): what Pearl counts, as Settings › General › About counts
    /// it (a Live Photo is one photo, an edited copy isn't counted). On the 15 Pro: 10,064 and 1,079 against 10,024 and 1,107,
    /// so it says close, not equal.
    /// </summary>
    public string IPhoneAboutCompareText => iphoneAboutCompareText;

    public bool HasIPhoneAboutCompare
        => iphoneAboutCompareText.Length > 0 && !IsIPhoneReadingOn && IsIPhoneReviewed && IPhoneScanResultStatus == IPhoneMediaScanStatuses.Completed;

    /// <summary>
    /// The comparison in the iPhone's line (T161): not while the red bar is on the page. The bar says how many were shown
    /// and what to do, the help has the comparison; the line stays two lines, so on a 720 px screen the bar, the help's
    /// line and the iPhone's line fit above the list without a scroll that cuts a line in half.
    /// </summary>
    public bool IsIPhoneAboutCompareInLine => HasIPhoneAboutCompare && !IsIPhoneProblemBannerVisible;

    private IPhoneCountBreakdown<IPhoneMediaCandidateRowViewModel>? iphoneCountBreakdown;
    private bool isIPhoneHowCountedOpen;
    private ICommand? toggleIPhoneHowCountedCommand;
    private ICommand? showIPhoneLiveWithoutPhotoCommand;

    /// <summary>
    /// T167: a difference Pearl itself can see is large past this many Live Photo videos without their photo (their photos
    /// are only in iCloud): more than 20, or more than 0.5 % of the photos. Then the comparison is said as a warning.
    /// </summary>
    internal static bool IsLargeIPhoneGap(int liveVideosWithoutPhoto, int photos)
        => liveVideosWithoutPhoto > Math.Max(20, photos * 0.005);

    private void UpdateIPhoneAboutCompare()
    {
        // T167: counted as Settings › General › About counts (a Live Photo is one photo, an edited version isn't counted),
        // and how, step by step (IPhoneCountBreakdown, the same as the scan's event in the log).
        var breakdown = IPhoneCountBreakdown.From(IPhoneMediaCandidates, row => row.Candidate, row => row.IsNotShownOnIPhone);
        iphoneCountBreakdown = breakdown.Photos + breakdown.Videos == 0 ? null : breakdown;
        iphoneAboutCompareText = iphoneCountBreakdown is null
            ? ""
            : PearlText.Format(Strings.IPhone_AboutCompare, breakdown.Photos, breakdown.Videos)
              + (iphoneHidden is { Paths.Count: > 0 } ? " " + Strings.IPhone_AboutCompareHidden : "")
              + (iphoneHidden is { Unreadable: > 0 and var unreadable } ? " " + PearlText.Plural(Strings.IPhone_AboutCompareUnreadable, unreadable) : "");
        foreach (var name in new[]
                 {
                     nameof(IPhoneAboutCompareText), nameof(HasIPhoneAboutCompare), nameof(IsIPhoneAboutCompareInLine),
                     nameof(IsIPhoneAboutCompareWarning), nameof(IPhoneHowCountedLines), nameof(IPhoneLiveWithoutPhotoText),
                     nameof(HasIPhoneLiveWithoutPhoto)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>T167: Pearl sees a large difference itself (many Live Photo videos without photo, or a stable list short of iCloud's photos).</summary>
    public bool IsIPhoneAboutCompareWarning
        => iphoneCountBreakdown is { } counts
           && (IsLargeIPhoneGap(counts.LiveVideosWithoutPhoto.Count, counts.Photos) || IsIPhoneProbablyICloud);

    /// <summary>"How it's counted" (T167) is open under the comparison.</summary>
    public bool IsIPhoneHowCountedOpen
    {
        get => isIPhoneHowCountedOpen;
        set
        {
            if (SetProperty(ref isIPhoneHowCountedOpen, value))
            {
                OnPropertyChanged(nameof(IPhoneHowCountedArrow));
            }
        }
    }

    public string IPhoneHowCountedArrow => isIPhoneHowCountedOpen ? "▾" : "▸";

    public ICommand ToggleIPhoneHowCountedCommand
        => toggleIPhoneHowCountedCommand ??= new RelayCommand(_ => IsIPhoneHowCountedOpen = !IsIPhoneHowCountedOpen);

    /// <summary>
    /// T167: files from the iPhone, minus Live Photo videos that go with their photos, minus edited versions, minus files not
    /// shown on the iPhone now, = photos and videos. A step that takes nothing away isn't said.
    /// </summary>
    public IReadOnlyList<string> IPhoneHowCountedLines
    {
        get
        {
            if (iphoneCountBreakdown is not { } counts)
            {
                return [];
            }

            var lines = new List<string> { PearlText.Format(Strings.IPhone_CountFiles, counts.Files) };
            if (counts.LiveVideos > 0)
            {
                lines.Add(PearlText.Format(Strings.IPhone_CountLiveVideos, counts.LiveVideos));
            }

            if (counts.EditedVersions > 0)
            {
                lines.Add(PearlText.Format(Strings.IPhone_CountEdited, counts.EditedVersions));
            }

            if (counts.NotShown > 0)
            {
                lines.Add(PearlText.Format(Strings.IPhone_CountNotShown, counts.NotShown));
            }

            lines.Add(PearlText.Format(Strings.IPhone_CountResult, counts.Photos, counts.Videos));
            return lines;
        }
    }

    /// <summary>"Live Photo videos without their photo: 3 — the photo is most likely only in iCloud" (T167).</summary>
    public string IPhoneLiveWithoutPhotoText
        => iphoneCountBreakdown is { LiveVideosWithoutPhoto.Count: > 0 and var count }
            ? PearlText.Format(Strings.IPhone_CountLiveWithoutPhoto, count)
            : "";

    public bool HasIPhoneLiveWithoutPhoto => IPhoneLiveWithoutPhotoText.Length > 0;

    /// <summary>The list shows only those videos; any filter shows the rest again.</summary>
    public ICommand ShowIPhoneLiveWithoutPhotoCommand
        => showIPhoneLiveWithoutPhotoCommand ??= new RelayCommand(_ =>
        {
            if (iphoneCountBreakdown is { } counts)
            {
                IPhonePicker.ShowOnly(counts.LiveVideosWithoutPhoto.Select(row => row.CandidateId).ToHashSet(StringComparer.Ordinal));
            }
        });

    // Folders the iPhone doesn't show now (T73c) --------------------------------------------------------------------------

    private IPhoneHiddenFolders? iphoneHidden;
    private RelayCommand? removeIPhoneHiddenCommand;

    public bool HasIPhoneHiddenFolders => iphoneHidden is { Paths.Count: > 0 } && IsIPhoneGridVisible;

    /// <summary>
    /// Said calmly, and asked only once: on the visit it is first seen, plugging in again may help; later it is only said.
    /// </summary>
    public string IPhoneHiddenText
    {
        get
        {
            if (iphoneHidden is not { Paths.Count: > 0 } hidden)
            {
                return "";
            }

            var months = IPhoneKeepsMonths;
            var shows = PearlText.Plural(months ? Strings.IPhone_HiddenShowsMonths : Strings.IPhone_HiddenShowsFolders, hidden.Paths.Count + hidden.Shown, hidden.Shown);
            var others = PearlText.Plural(months ? Strings.IPhone_HiddenOthersMonths : Strings.IPhone_HiddenOthersFolders, hidden.Paths.Count);
            var text = $"{shows} {others}";
            return hidden.NewThisVisit ? $"{text} {PearlText.Plural(Strings.IPhone_HiddenReplugMayHelp, hidden.Paths.Count)}" : text;
        }
    }

    public string IPhoneForgetHiddenText => iphoneHidden is { Paths.Count: 1 }
        ? IPhoneKeepsMonths ? Strings.IPhone_ForgetThisMonth : Strings.IPhone_ForgetThisFolder
        : IPhoneKeepsMonths ? Strings.IPhone_ForgetTheseMonths : Strings.IPhone_ForgetTheseFolders;

    public string IPhoneForgetHiddenCaption
        => iphoneHidden is { Paths.Count: 1 } ? Strings.IPhone_ForgetHiddenCaptionOne : Strings.IPhone_ForgetHiddenCaptionMany;

    public ICommand RemoveIPhoneHiddenCommand
        => removeIPhoneHiddenCommand ??= new RelayCommand(_ => _ = RemoveIPhoneHiddenAsync(), () => HasIPhoneHiddenFolders && !IsBusy && !IsIPhoneImportInProgress);

    /// <summary>What the iPhone doesn't show, on the tiles and in the line.</summary>
    private async Task RefreshIPhoneHiddenAsync(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        try
        {
            iphoneHidden = await coordinator.GetIPhoneHiddenFoldersAsync(RequirePaths(), deviceId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            iphoneHidden = null;
        }

        var paths = iphoneHidden?.Paths ?? NoIPhoneKeys;
        foreach (var row in IPhoneMediaCandidates)
        {
            row.IsNotShownOnIPhone = row.Candidate.ParentPath is { } folder && paths.Contains(folder);
        }

        UpdateIPhoneAboutCompare();
        RaiseIPhoneHidden();
    }

    private void RaiseIPhoneHidden()
    {
        OnPropertyChanged(nameof(HasIPhoneHiddenFolders));
        OnPropertyChanged(nameof(IPhoneHiddenText));
        OnPropertyChanged(nameof(IPhoneForgetHiddenText));
        OnPropertyChanged(nameof(IPhoneForgetHiddenCaption));
        OnPropertyChanged(nameof(IPhoneShowcaseStatusText));
        OnPropertyChanged(nameof(IPhoneShowcaseStatusTone));
        removeIPhoneHiddenCommand?.RaiseCanExecuteChanged();
        RaiseIPhoneHelpState();
    }

    /// <summary>
    /// "Forget these months": Pearl's record of them goes, and nothing else. A month really still on the iPhone
    /// comes back by itself the next time it is read, and its files aren't new (they are old files read for the first time).
    /// </summary>
    internal async Task RemoveIPhoneHiddenAsync()
    {
        if (iphoneHidden is not { Paths.Count: > 0 } hidden || IPhoneDevices.FirstOrDefault()?.Device is not { } device)
        {
            return;
        }

        var count = hidden.Paths.Count;
        var unit = IPhoneFolderUnit(count);
        if (!confirmationService.Confirm(
                PearlText.Plural(IPhoneKeepsMonths ? Strings.IPhone_ForgetMonthsTitle : Strings.IPhone_ForgetFoldersTitle, count),
                Strings.IPhone_ForgetHiddenMessage,
                Strings.IPhone_Forget,
                ConfirmationKind.Normal,
                PearlIconKind.Phone))
        {
            return;
        }

        await RunGuardedAsync(async () =>
        {
            await PauseIPhoneCheckForImportAsync().ConfigureAwait(true);
            var paths = RequirePaths();
            await coordinator.ForgetHiddenIPhoneFoldersAsync(paths, hidden.DeviceRowId).ConfigureAwait(true);
            if (await coordinator.PlanSavedIPhoneListAsync(paths, device).ConfigureAwait(true) is { } saved)
            {
                await ShowIPhoneStepListAsync(saved).ConfigureAwait(true);
            }

            await RefreshIPhoneHiddenAsync(device.DeviceId).ConfigureAwait(true);
            StatusMessage = $"Pearl forgot {count:N0} {unit} in this list. Nothing on the iPhone or this computer was deleted.";
            ResumeIPhoneCheckAfterImport();
        }, Strings.IPhone_ForgetHiddenFailed).ConfigureAwait(true);
    }

    /// <summary>The tile itself while it is in the list; else the tile of the same file in the list that replaced it.</summary>
    internal IPhoneMediaCandidateRowViewModel? FindIPhoneTileOfSameFile(IPhoneMediaCandidateRowViewModel tile)
    {
        if (IPhonePicker.RowIndexOf(tile) >= 0)
        {
            return tile;
        }

        var key = IPhoneRowKey(tile);
        return IPhoneItems.FirstOrDefault(row => string.Equals(IPhoneRowKey(row), key, StringComparison.Ordinal));
    }

    /// <summary>A row's file key: the same file across lists and connections (T73b).</summary>
    internal static string IPhoneRowKey(IPhoneMediaCandidateRowViewModel row)
        => IPhoneMemoryKeys.File(row.Candidate.ParentPath, row.OriginalFilename, row.Candidate.FileSize, row.Candidate.CreatedAtUtc);

    /// <summary>What the bar says when the iPhone locks.</summary>
    internal static string UnlockLine => Strings.IPhone_UnlockToGoOn;

    /// <summary>Where the step stands, as the helper reports it: the bar's files and months.</summary>
    internal void ReportIPhoneCheckProgress(IPhoneScanProgress progress)
    {
        if (iphoneQuietRetry && progress.FilesToRead > 0)
        {
            // It lists its folders again, so it is unlocked: the bar goes on at once.
            iphoneQuietRetry = false;
            iphoneWait = IPhoneWait.None;
            IsIPhoneChecking = true;
        }

        if (!IsIPhoneChecking || iphoneWait != IPhoneWait.None)
        {
            return;
        }

        iphoneCheckProgress = progress;
        ObserveIPhoneFiles(progress);
    }

    private void ObserveIPhoneFiles(IPhoneScanProgress progress)
    {
        if (progress.FilesToRead > 0)
        {
            iphoneCheckTally.Observe(progress.FilesToRead, progress.FilesRead, progress.FoldersToRead, progress.FoldersReadNow);
        }

        RaiseIPhoneCheckState();
    }

    /// <summary>"months" on an iPhone that keeps its photos by month (iOS 18 and later), else "folders" (English, for the status line).</summary>
    private string IPhoneFolderUnit(int count)
        => IPhoneKeepsMonths ? count == 1 ? "month" : "months" : count == 1 ? "folder" : "folders";

    /// <summary>The iPhone keeps its photos by month (iOS 18 and later); else in folders: the words of the lines follow.</summary>
    private bool IPhoneKeepsMonths
    {
        get
        {
            var folder = IPhoneMediaCandidates.FirstOrDefault()?.Candidate.ParentPath;
            return folder is not null && IPhonePhotoFolders.IsMonthFolder(folder[(folder.LastIndexOf('/') + 1)..]);
        }
    }

    private void WaitForIPhone(IPhoneWait wait, string line)
    {
        iphoneWait = wait;
        iphoneWaitRetryAt = DateTimeOffset.UtcNow + IPhoneLockedRetry;
        if (wait == IPhoneWait.Disconnected && !isIPhoneConnectionLost)
        {
            isIPhoneConnectionLost = true;
            OnPropertyChanged(nameof(IsIPhoneConnectionLost));
        }

        IPhoneCheckLine = line;
        StatusMessage = line;
        UpdateIPhoneThumbnailPause();
    }

    /// <summary>
    /// The listing is short (T73c). First: ask to plug in again, and go on then. If it is short again after that, no waiting
    /// for ever and no dead end: it is read as far as it shows, said to be only that, and what it doesn't show isn't taken for
    /// deleted. True when reading goes on now.
    /// </summary>
    private bool OnIPhoneShortListing(IPhoneMediaScanResult result)
    {
        NoteIPhoneShortListingForHints();
        if (iphoneAcceptShortListing)
        {
            WaitForIPhone(IPhoneWait.Replug, IPhoneScanLine(result.UserMessage));
            return false;
        }

        if (++iphoneShortListings >= 2)
        {
            iphoneAcceptShortListing = true;
            IPhoneCheckLine = Strings.IPhone_ReadingWhatShown;
            return true;
        }

        WaitForIPhone(IPhoneWait.Replug, IPhoneScanLine(result.UserMessage));
        return false;
    }

    /// <summary>The scanner's words as the page says them: the helper writes them in English, the page in its language.</summary>
    internal static string IPhoneScanLine(string? message) => message switch
    {
        IPhoneRememberingScanner.ListedPartlyMessage => Strings.IPhone_ListedPartly,
        IPhoneRememberingScanner.ShownPartMessage => Strings.IPhone_ShownPart,
        _ => message ?? ""
    };

    /// <summary>
    /// The presence watch saw the iPhone back (plugged in again, or still there while it waited for an unlock): reading
    /// goes on by itself (owner's answer 1), from what isn't read yet. True when it did.
    /// </summary>
    private bool ContinueIPhoneReadingIfWaiting(bool connected)
    {
        // A short listing comes back with a new connection, not with another look at this one.
        if (!connected || iphoneWait is IPhoneWait.None or IPhoneWait.Replug || !iphoneCheckTask.IsCompleted)
        {
            return false;
        }

        if (iphoneWait == IPhoneWait.Locked && DateTimeOffset.UtcNow < iphoneWaitRetryAt)
        {
            return false;
        }

        if (iphoneWait == IPhoneWait.Locked)
        {
            // Tried again quietly: the line stays as it is until something changes, and doesn't blink.
            iphoneQuietRetry = true;
            iphoneWait = IPhoneWait.None;
            UpdateIPhoneThumbnailPause();
            StartIPhoneCheck();
            return true;
        }

        // A new connection: the newest month is read again, and the ids it had are gone (T73a).
        iphoneWait = IPhoneWait.None;
        IPhoneCheckLine = "";
        StartIPhoneCheck();
        return true;
    }

    /// <summary>
    /// Stop, on every look of the bar: reading ends or the wait for the iPhone does (what was read stays), and all opens. It
    /// goes on the next time the iPhone is plugged in.
    /// </summary>
    private void StopIPhoneCheck()
    {
        iphoneCheckPausedForImport = false;
        // Stop ends Scan again for good: the next connection reads only what changed.
        iphoneRecheckWanted = false;
        if (IsIPhoneScanInProgress)
        {
            CancelIPhoneScan();
            return;
        }

        if (iphoneCheckStop is { } running)
        {
            running.Cancel();
            return;
        }

        if (iphoneWait != IPhoneWait.None)
        {
            EndIPhoneCheckEarly();
        }
    }

    /// <summary>Before an import: the reading lets go of the iPhone (an import never waits for it), and goes on after.</summary>
    private async Task PauseIPhoneCheckForImportAsync()
    {
        if (iphoneCheckTask.IsCompleted)
        {
            return;
        }

        iphoneCheckPausedForImport = true;
        iphoneCheckStop?.Cancel();
        await iphoneCheckTask.ConfigureAwait(true);
    }

    /// <summary>After an import: reading goes on where it stopped, when it was paused for the import.</summary>
    private void ResumeIPhoneCheckAfterImport()
    {
        if (!iphoneCheckPausedForImport)
        {
            return;
        }

        iphoneCheckPausedForImport = false;
        if (iphoneWait == IPhoneWait.None && HasActionableIPhoneSession)
        {
            StartIPhoneCheck();
        }
    }

    /// <summary>
    /// Between steps the scan lets go of the iPhone: thumbnails wanted on screen are read first (for a few seconds at
    /// most), so the list's pictures don't wait for a whole check (T73b, "this must not block the screen").
    /// </summary>
    private async Task GiveIPhoneThumbnailsATurnAsync(CancellationToken cancellationToken)
    {
        if (iphoneThumbnails is not { } thumbnails || !IsImportIPhonePage || IPhoneImportState != IPhoneImportState.Reviewed)
        {
            return;
        }

        iphoneThumbnailTurn = true;
        try
        {
            UpdateIPhoneThumbnailPause();
            // A moment for the grid to lay out the new list: its tiles on screen are what is wanted.
            await Task.Delay(IPhoneThumbnailTurnSettle, cancellationToken).ConfigureAwait(true);
            await thumbnails.WhenWantedReadAsync(IPhoneThumbnailTurn, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            iphoneThumbnailTurn = false;
            UpdateIPhoneThumbnailPause();
        }

        await thumbnails.WhenIdleAsync().ConfigureAwait(true);
    }

    /// <summary>The foreground scan's step, as the helper reports it: the same bar as the check's.</summary>
    internal void ReportIPhoneScanDetail(IPhoneScanProgress progress)
    {
        iphoneCheckProgress = progress;
        iphoneScanActivityAt = DateTimeOffset.UtcNow;
        ShowIPhoneScanningTitle();
        ObserveIPhoneFiles(progress);
    }

    /// <summary>
    /// After the scan from the button: whether Pearl reads on in the background (its first step ended with the newest
    /// months on screen; or a known iPhone's older months are to be checked), or waits for the iPhone to come back.
    /// </summary>
    private async Task<bool> AfterIPhoneScanStepAsync(IPhoneMediaScanResult result)
    {
        // T140: a known iPhone's first answer with nothing listed yet: its saved list is there, and Pearl reads again.
        if (result.TotalFound > 0 && ReadOnQuietlyAfterEmptyAnswer(result))
        {
            return true;
        }

        if (result.TerminationReason == IPhoneScanTerminationReasons.ListedPartly)
        {
            // With nothing saved yet the page says it (ScanFailed); either way it goes on when plugged in again.
            await RefreshIPhoneHiddenAsync(result.Device?.DeviceId).ConfigureAwait(true);
            return OnIPhoneShortListing(result);
        }

        if (result.ScanStatus is not (IPhoneMediaScanStatuses.Completed or IPhoneMediaScanStatuses.Partial) || result.TotalFound == 0)
        {
            return false;
        }

        RebuildIPhoneNewItems();
        await DropEarlierIPhoneListsAsync().ConfigureAwait(true);
        await RefreshIPhoneHiddenAsync(result.Device?.DeviceId).ConfigureAwait(true);
        switch (result.TerminationReason)
        {
            case IPhoneScanTerminationReasons.TimedOut:
                return true;
            case IPhoneScanTerminationReasons.Cancelled:
                iphoneCheckEndedEarly = true;
                return false;
            case IPhoneScanTerminationReasons.Exhausted when result.ScanStatus == IPhoneMediaScanStatuses.Completed:
                iphoneScanFirstPassDone = true;
                iphoneShortListings = 0;
                iphoneAcceptShortListing = false;
                await RefreshIPhoneNewItemsAsync(result.Device?.DeviceId).ConfigureAwait(true);
                if (iphoneRecheckWanted && !iphoneRecheckDone)
                {
                    return true;
                }

                NoteIPhoneCheckComplete(result);
                iphoneCheckTally.Reset();
                return false;
            case IPhoneScanTerminationReasons.DeviceDisconnected:
                iphoneWait = IPhoneWait.Disconnected;
                LetGoOfIPhoneList();
                return false;
            case IPhoneScanTerminationReasons.AccessDenied or IPhoneScanTerminationReasons.StorageShownEmpty:
                WaitForIPhone(IPhoneWait.Locked, UnlockLine);
                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// The iPhone page opened: in the app, Pearl looks for an iPhone at once, so a known one shows its list without a
    /// click. Settings: the iPhones Pearl remembers.
    /// </summary>
    private void OnIPhoneMemoryPageChanged()
    {
        if (IsImportIPhonePage && AutoDetectIPhoneOnOpen && HasLibrary && !IsBusy && IPhoneImportState == IPhoneImportState.NotConnected)
        {
            _ = RefreshIPhoneDevicesAsync();
        }

        if (IsSettingsPage && HasLibrary)
        {
            _ = RefreshKnownIPhonesAsync();
        }
    }

    // New since last time (D) ------------------------------------------------------------------------------------------

    private async Task RefreshIPhoneNewItemsAsync(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        try
        {
            iphoneNewKeys = await coordinator.GetIPhoneNewSinceLastVisitAsync(RequirePaths(), deviceId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            iphoneNewKeys = NoIPhoneKeys;
        }

        RebuildIPhoneNewItems();
    }

    /// <summary>The block's rows: tiles of the list whose file is new since the last visit and not in the library.</summary>
    private void RebuildIPhoneNewItems()
    {
        IPhoneNewItems.Clear();
        IPhoneNewSamples.Clear();
        if (iphoneNewKeys.Count > 0)
        {
            foreach (var row in IPhoneItems
                         .Where(row => row.IsSelectionEnabled && !row.IsInLibrary && iphoneNewKeys.Contains(IPhoneRowKey(row)))
                         .OrderByDescending(row => row.Candidate.CreatedAtUtc ?? DateTimeOffset.MinValue))
            {
                IPhoneNewItems.Add(row);
            }

            foreach (var row in IPhoneNewItems.Take(8))
            {
                IPhoneNewSamples.Add(row);
            }
        }

        OnPropertyChanged(nameof(HasIPhoneNewItems));
        OnPropertyChanged(nameof(IPhoneNewTitle));
        OnPropertyChanged(nameof(IPhoneNewMoreText));
        OnPropertyChanged(nameof(HasIPhoneNewMore));
        importIPhoneNewCommand?.RaiseCanExecuteChanged();
    }

    /// <summary>"Import new": the new items (and their Live Photo halves) are ticked, nothing else, then Import asks as usual.</summary>
    internal async Task ImportIPhoneNewAsync()
    {
        // The list isn't finished yet: nothing is imported from it (T73d).
        if (IsIPhoneCheckUnfinished)
        {
            return;
        }

        var wanted = IPhoneNewItems.Select(row => row.CandidateId).ToArray();
        if (wanted.Length == 0)
        {
            return;
        }

        await RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            await FlushIPhoneSelectionAsync().ConfigureAwait(true);
            await coordinator.ClearIPhoneSelectionAsync(paths, IPhoneScanImportSessionId).ConfigureAwait(true);
            var ids = AddLivePartners(wanted);
            await coordinator.SetIPhoneItemsSelectionAsync(paths, IPhoneScanImportSessionId, ids, selected: true).ConfigureAwait(true);
            var chosen = ids.ToHashSet(StringComparer.Ordinal);
            foreach (var row in IPhoneMediaCandidates)
            {
                row.IsSelected = chosen.Contains(row.CandidateId);
            }

            IPhoneSelectionPreset = IPhoneSelectionPresets.Manual;
            IPhoneSelectedCount = CountSelectedIPhoneItems();
            RefreshIPhoneCounts();
            RaiseIPhonePresentationState();
        }, Strings.IPhone_ChooseNewFailed).ConfigureAwait(true);

        if (CanImportIPhone)
        {
            await ImportIPhoneAsync().ConfigureAwait(true);
        }
    }

    // Copying goes on by itself (E) -------------------------------------------------------------------------------------

    private bool isIPhoneImportWaiting;

    /// <summary>Copying waits for the iPhone (unplugged or locked): it goes on by itself; Stop stays.</summary>
    public bool IsIPhoneImportWaiting
    {
        get => isIPhoneImportWaiting;
        private set
        {
            if (SetProperty(ref isIPhoneImportWaiting, value))
            {
                OnPropertyChanged(nameof(IPhoneBarText));
            }
        }
    }

    /// <summary>
    /// The iPhone went away during an import (owner's answer 2): wait until it is back (plugged in, or unlocked), then copy
    /// what is left from where it stopped — the file being copied is copied again whole, and every file is checked to be
    /// the scanned one first (T75). Stop ends the wait. Returns the import of what was left, or null when stopped.
    /// </summary>
    private async Task<IPhoneImportExecutionResult?> WaitAndContinueIPhoneImportAsync(
        LibraryPaths paths,
        string[] selectedIds,
        ImportOptions options,
        IPhoneImportExecutionResult stoppedAt,
        IPhoneImportRunControl control,
        CancellationToken stopToken)
    {
        var copied = SummarizeIPhoneImport(stoppedAt).Imported;
        IsIPhoneImportWaiting = true;
        try
        {
            IPhoneImportProgressTitle = stoppedAt.StopReason == IPhoneImportStopReasons.DeviceLocked
                ? PearlText.Format(Strings.IPhone_WaitLocked, copied)
                : PearlText.Format(Strings.IPhone_WaitDisconnected, copied);
            StatusMessage = IPhoneImportProgressTitle;
            while (true)
            {
                await Task.Delay(IPhonePresenceInterval > TimeSpan.Zero ? IPhonePresenceInterval : TimeSpan.FromSeconds(2), stopToken).ConfigureAwait(true);
                bool connected;
                try
                {
                    connected = await coordinator.IsIPhoneConnectedAsync(stopToken).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    connected = false;
                }

                if (!connected)
                {
                    continue;
                }

                // The gate leaves a device just plugged in alone for a moment; the import starts after it.
                IPhoneImportProgressTitle = PearlText.Format(Strings.IPhone_ConnectedAgainSoon, copied);

                // What is still to copy: the chosen items not copied yet (the one cut off stayed planned).
                var items = (await coordinator.GetIPhoneScanItemsAsync(paths, IPhoneScanImportSessionId, stopToken).ConfigureAwait(true))
                    .ToDictionary(item => item.Id, StringComparer.Ordinal);
                var left = selectedIds.Where(id => items.TryGetValue(id, out var item) && item.Status == ImportItemStatus.Pending && item.IsSelected).ToArray();
                if (left.Length == 0)
                {
                    return null;
                }

                IPhoneImportProgressTitle = PearlText.Format(Strings.IPhone_ConnectedAgain, copied);
                IsIPhoneImportWaiting = false;
                var next = await coordinator.ImportIPhoneAsync(paths, IPhoneScanImportSessionId, left, options, IPhonePartialImportAcknowledged, CancellationToken.None, control)
                    .ConfigureAwait(true);
                if (next.Stopped && IsIPhoneGone(next.StopReason) && !stopToken.IsCancellationRequested && next.ImportedCount + next.SkippedDuplicates > 0)
                {
                    // It went away again after copying more: wait again, counting what this part copied too.
                    stoppedAt = MergeIPhoneImports(stoppedAt, next);
                    copied = SummarizeIPhoneImport(stoppedAt).Imported;
                    IsIPhoneImportWaiting = true;
                    IPhoneImportProgressTitle = next.StopReason == IPhoneImportStopReasons.DeviceLocked
                        ? PearlText.Format(Strings.IPhone_WaitLocked, copied)
                        : PearlText.Format(Strings.IPhone_WaitDisconnected, copied);
                    continue;
                }

                if (next.Stopped && IsIPhoneGone(next.StopReason) && !stopToken.IsCancellationRequested)
                {
                    // Nothing could be copied yet (it is still locked, or answering slowly): keep waiting.
                    IsIPhoneImportWaiting = true;
                    continue;
                }

                return MergeIPhoneImports(stoppedAt, next);
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            IsIPhoneImportWaiting = false;
        }
    }

    internal static bool IsIPhoneGone(string? stopReason)
        => stopReason is IPhoneImportStopReasons.DeviceDisconnected or IPhoneImportStopReasons.DeviceLocked or IPhoneImportStopReasons.DeviceNotResponding;

    /// <summary>Two parts of one import (before and after the iPhone came back) as one result.</summary>
    internal static IPhoneImportExecutionResult MergeIPhoneImports(IPhoneImportExecutionResult first, IPhoneImportExecutionResult second)
    {
        // An item the first part left planned and the second copied is the second's.
        var items = new Dictionary<string, IPhoneImportItemResult>(StringComparer.Ordinal);
        foreach (var item in (first.ItemResults ?? []).Concat(second.ItemResults ?? []))
        {
            items[item.CandidateId] = item;
        }

        return second with
        {
            TotalItems = first.TotalItems,
            ImportedCount = first.ImportedCount + second.ImportedCount,
            SkippedDuplicates = first.SkippedDuplicates + second.SkippedDuplicates,
            ImportedDuplicatesCount = first.ImportedDuplicatesCount + second.ImportedDuplicatesCount,
            FailedCount = first.FailedCount + second.FailedCount,
            InaccessibleCount = first.InaccessibleCount + second.InaccessibleCount,
            UnsupportedCount = first.UnsupportedCount + second.UnsupportedCount,
            PossiblyICloudCount = first.PossiblyICloudCount + second.PossiblyICloudCount,
            AccessDeniedCount = second.AccessDeniedCount,
            DeviceDisconnectedCount = second.DeviceDisconnectedCount,
            StartedAtUtc = first.StartedAtUtc,
            ImportedAssetIds = [.. first.ImportedAssetIds, .. second.ImportedAssetIds],
            Errors = [.. first.Errors, .. second.Errors],
            ItemResults = [.. items.Values]
        };
    }

    /// <summary>"3 files changed on the iPhone — scan again to import them" (T75 leftovers, E), or nothing.</summary>
    internal static string DescribeIPhoneFilesChanged(IPhoneImportExecutionResult result)
    {
        var changed = (result.ItemResults ?? []).Count(item => item.ErrorCode == IPhoneImportErrorCodes.FileChangedOnIPhone);
        return changed switch
        {
            0 => "",
            _ => PearlText.Plural(Strings.IPhone_FilesChanged, changed)
        };
    }

    /// <summary>
    /// Design capture only: the bar's look on the list on screen, with these files of these months read and "New since last
    /// time" for the given files. Nothing is read from any iPhone.
    /// </summary>
    internal void ShowIPhoneCheckForCapture(IPhoneCheckPhase phase, int filesRead, int filesTotal, int monthsRead, int monthsTotal, IReadOnlyCollection<string> newNames, bool shortListing = false)
    {
        iphoneWait = shortListing ? IPhoneWait.Replug : phase == IPhoneCheckPhase.Waiting ? IPhoneWait.Locked : IPhoneWait.None;
        iphoneCheckEndedEarly = phase == IPhoneCheckPhase.Stopped;
        iphoneCheckTally.Reset();
        if (filesTotal > 0)
        {
            iphoneCheckTally.Observe(filesTotal, filesRead, monthsTotal, monthsRead);
        }

        IsIPhoneChecking = phase is IPhoneCheckPhase.Preparing or IPhoneCheckPhase.Reading;
        IPhoneCheckLine = shortListing ? Strings.IPhone_ListedPartly : phase == IPhoneCheckPhase.Waiting ? UnlockLine : "";
        iphoneNewKeys = IPhoneMediaCandidates.Where(row => newNames.Contains(row.OriginalFilename)).Select(IPhoneRowKey).ToHashSet(StringComparer.Ordinal);
        RebuildIPhoneNewItems();
        RaiseIPhonePresentationState();
        RaiseIPhoneCheckState();
    }

    /// <summary>Design capture only: the iPhone shows fewer folders than Pearl has seen; these are marked on their tiles.</summary>
    internal void ShowIPhoneHiddenForCapture(IReadOnlyCollection<string> folders, int shown)
    {
        iphoneHidden = folders.Count == 0 ? null : new IPhoneHiddenFolders("capture", folders.ToHashSet(StringComparer.Ordinal), shown, NewThisVisit: true);
        foreach (var row in IPhoneMediaCandidates)
        {
            row.IsNotShownOnIPhone = row.Candidate.ParentPath is { } folder && folders.Contains(folder);
        }

        UpdateIPhoneAboutCompare();
        RaiseIPhoneHidden();
        RaiseIPhonePresentationState();
    }

    /// <summary>Design capture only: an import that waits for the iPhone to come back (it goes on by itself).</summary>
    internal void ShowIPhoneImportWaitingForCapture(bool waiting, int copied)
    {
        IsIPhoneImportWaiting = waiting;
        if (waiting)
        {
            IPhoneImportProgressTitle = PearlText.Format(Strings.IPhone_WaitDisconnected, copied);
        }

        RaiseIPhonePresentationState();
    }

    // Settings: Forget this iPhone -------------------------------------------------------------------------------------

    public ObservableCollection<KnownIPhoneRow> KnownIPhones { get; } = [];

    public bool HasKnownIPhones => KnownIPhones.Count > 0;

    /// <summary>Settings: the iPhones Pearl remembers, with how many files and when last connected.</summary>
    internal async Task RefreshKnownIPhonesAsync()
    {
        if (!HasLibrary)
        {
            return;
        }

        try
        {
            var paths = RequirePaths();
            var devices = await coordinator.ListKnownIPhonesAsync(paths).ConfigureAwait(true);
            var rows = new List<KnownIPhoneRow>();
            foreach (var device in devices)
            {
                var files = await coordinator.CountKnownIPhoneFilesAsync(paths, device.Id).ConfigureAwait(true);
                // Windows names every iPhone "Apple iPhone" over USB: then the first connection and its id tell them apart.
                rows.Add(new KnownIPhoneRow(this, device, files, sameName: devices.Count(other => string.Equals(other.DisplayName, device.DisplayName, StringComparison.Ordinal)) > 1));
            }

            KnownIPhones.Clear();
            foreach (var row in rows)
            {
                KnownIPhones.Add(row);
            }
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            KnownIPhones.Clear();
        }

        OnPropertyChanged(nameof(HasKnownIPhones));
    }

    /// <summary>
    /// "Forget this iPhone": Pearl forgets what it read from it (the list it shows at once, what is new since when). The
    /// iPhone and the photos already imported are not touched; the next connection reads it again from the start.
    /// </summary>
    internal Task ForgetIPhoneAsync(KnownIPhoneRow row)
        => RunGuardedAsync(async () =>
        {
            if (!confirmationService.Confirm(
                    PearlText.Format(Strings.IPhone_ForgetIPhoneTitle, ShortDeviceName(row.Name)),
                    Strings.IPhone_ForgetIPhoneMessage,
                    Strings.IPhone_ForgetIPhoneButton,
                    ConfirmationKind.Normal,
                    PearlIconKind.Phone))
            {
                return;
            }

            if (string.Equals(row.DeviceKey, iphoneMemoryDeviceId, StringComparison.Ordinal))
            {
                StopIPhoneCheck();
                await iphoneCheckTask.ConfigureAwait(true);
                iphoneMemoryDeviceId = null;
            }

            await coordinator.ForgetIPhoneAsync(RequirePaths(), row.Id).ConfigureAwait(true);
            StatusMessage = $"Pearl forgot {ShortDeviceName(row.Name)}. Nothing on the iPhone or in the library was changed.";
            await RefreshKnownIPhonesAsync().ConfigureAwait(true);
        }, Strings.IPhone_ForgetIPhoneFailed);

    private void RaiseIPhoneCheckState()
    {
        foreach (var name in new[]
                 {
                     nameof(IsIPhoneCheckStripVisible), nameof(IPhoneCheckProgressValue), nameof(HasIPhoneAboutCompare), nameof(IsIPhoneAboutCompareInLine),
                     nameof(IsIPhoneCheckUnfinished), nameof(IPhoneCheckPhase), nameof(IsIPhoneCheckBarVisible), nameof(IPhoneCheckBarTitle),
                     nameof(IPhoneCheckBarFigures), nameof(IsIPhoneCheckBarRunning),
                     nameof(IsIPhoneCheckWaiting), nameof(IPhoneWaitingFor), nameof(HasIPhoneNewItems), nameof(IsIPhonePickLocked), nameof(IsIPhonePickOpen),
                     nameof(IPhonePickerTotalText), nameof(IPhonePickerDetailText), nameof(IsIPhonePickerDetailWarning), nameof(IPhoneImportButtonText), nameof(IPhoneScanStatusLine), nameof(IPhoneShowcaseLine),
                     nameof(IPhoneShowcaseStatusText), nameof(IPhoneShowcaseStatusTone), nameof(IsIPhonePartialWarningVisible),
                     nameof(IPhoneImportBlockReason), nameof(HasIPhoneImportBlockReason), nameof(IPhoneBarText), nameof(CanImportIPhone),
                     nameof(HasIPhoneHiddenFolders), nameof(IsIPhoneShortListingWait), nameof(IsIPhoneCheckBarProgressVisible)
                 })
        {
            OnPropertyChanged(name);
        }

        UpdateIPhoneThumbnailPause();
        stopIPhoneCheckCommand?.RaiseCanExecuteChanged();
        // The lock opens or closes: every button behind it follows at once (not on each report of how far the check is).
        if (IsIPhoneCheckUnfinished != iphoneCheckWasUnfinished || IsIPhoneShortListingWait != iphoneShortWaitWas)
        {
            iphoneCheckWasUnfinished = IsIPhoneCheckUnfinished;
            iphoneShortWaitWas = IsIPhoneShortListingWait;
            RaiseIPhonePickerCommandState();
            importIPhoneNewCommand?.RaiseCanExecuteChanged();
            RaiseCommandState();
        }

        CommandManager.InvalidateRequerySuggested();
        RaiseIPhoneHelpState();
    }
}

/// <summary>An iPhone Pearl remembers (Settings, T73b): its name, model, files saved, when last connected, and Forget.</summary>
public sealed class KnownIPhoneRow(LibraryShellViewModel owner, IPhoneKnownDevice device, int files, bool sameName = false)
{
    private RelayCommand? forgetCommand;

    public string Id => device.Id;

    public string DeviceKey => device.DeviceKey;

    public string Name => device.DisplayName;

    /// <summary>"iPhone15,2 · 20,200 files · last connected today 14:05".</summary>
    public string Details
        => string.Join(
            " · ",
            new[]
            {
                string.Equals(device.Model, device.DisplayName, StringComparison.Ordinal) ? "" : device.Model ?? "",
                PearlText.Plural(Strings.IPhone_KnownFilesRemembered, files),
                sameName ? PearlText.Format(Strings.IPhone_KnownFirstConnected, LibraryShellViewModel.FormatWhen(device.FirstSeenUtc)) : "",
                PearlText.Format(Strings.IPhone_KnownLastConnected, LibraryShellViewModel.FormatWhen(device.LastSeenUtc)),
                sameName ? $"ID {device.DeviceKey[^4..]}" : ""
            }.Where(part => part.Length > 0));

    public ICommand ForgetCommand => forgetCommand ??= new RelayCommand(_ => _ = owner.ForgetIPhoneAsync(this));
}
