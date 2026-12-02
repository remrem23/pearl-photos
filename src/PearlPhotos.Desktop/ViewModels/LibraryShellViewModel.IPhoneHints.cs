using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// Beta 5 (Media): what the iPhone page knows for its plaque, help and first card (Interface shows them).
/// T136 what Windows sees; T140 a stable list (probably iCloud) and an empty first answer read on quietly. (T142's card
/// for a new iPhone is the help's, LibraryShellViewModel.IPhoneHelp.cs: one place since T143.)
/// </summary>
public sealed partial class LibraryShellViewModel
{
    // T136: what Windows sees --------------------------------------------------------------------------------------

    private WindowsDeviceSurvey? windowsDeviceSurvey;
    private DateTimeOffset windowsDeviceSurveyAt;

    /// <summary>How often the page asks Windows again while no iPhone is there (a WMI look: not every presence look).</summary>
    internal TimeSpan WindowsDeviceSurveyInterval { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>The last look at what Windows sees (null before the first, or when Windows couldn't be asked).</summary>
    public WindowsDeviceSurvey? WindowsDeviceSurvey => windowsDeviceSurvey;

    /// <summary>
    /// «Windows не видит iPhone» (T136): an Apple device is on USB, but Windows doesn't show it as a portable device, so
    /// Pearl has no iPhone. Unlock it and tap Trust; if it isn't in File Explorer either, Apple Devices from the Store.
    /// </summary>
    public bool IsIPhoneNotSeenByWindows
        => !HasIPhoneDevices && windowsDeviceSurvey is { Visibility: WindowsIPhoneVisibility.OnUsbOnly };

    /// <summary>
    /// An Apple device is on USB and Windows couldn't start a driver for it (Device Manager's yellow mark; 28 = no driver)
    /// (T136): the help's «установите «Устройства Apple» (Apple Devices) из Microsoft Store». Never while Pearl sees an
    /// iPhone. Apple's own USB driver missing alone says nothing: Windows' built-in one shows an iPhone too (the owner's
    /// computer has no USBAAPL64 and reads the 15 Pro), so that is only logged.
    /// </summary>
    public bool IsAppleDriverMissing
        => !HasIPhoneDevices && windowsDeviceSurvey is { AppleDeviceHasDriverProblem: true };

    /// <summary>One look at what Windows sees, into the work log (page opened, a check starts). Never fails the page.</summary>
    private async Task SurveyWindowsDevicesAsync(string when, bool logOnlyChanges = false)
    {
        var before = windowsDeviceSurvey;
        WindowsDeviceSurvey? survey;
        try
        {
            survey = await coordinator.SurveyWindowsDevicesAsync(when, log: !logOnlyChanges).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return;
        }

        windowsDeviceSurveyAt = DateTimeOffset.UtcNow;
        if (survey is null)
        {
            return;
        }

        if (logOnlyChanges && (before is null || before.Visibility != survey.Visibility || before.AppleDriverInstalled != survey.AppleDriverInstalled))
        {
            PearlLog.Info("iphone", survey.ToLogLine(when));
        }

        windowsDeviceSurvey = survey;
        RaiseIPhoneHintState();
    }

    /// <summary>While the page waits for an iPhone, Windows is asked again now and then: the plug-in that Windows doesn't show.</summary>
    private Task SurveyWindowsDevicesWhileWaitingAsync()
        => DateTimeOffset.UtcNow - windowsDeviceSurveyAt < WindowsDeviceSurveyInterval
            ? Task.CompletedTask
            : SurveyWindowsDevicesAsync("waiting for an iPhone", logOnlyChanges: true);

    // T140: a stable list, and an empty first answer --------------------------------------------------------------

    private readonly IPhoneListStability iphoneListStability = new();
    private readonly Dictionary<string, DateTimeOffset> iphoneCompleteCheckAt = new(StringComparer.Ordinal);

    /// <summary>A plug-in this soon after a complete check of the same iPhone is someone looking for more photos (T140).</summary>
    internal static readonly TimeSpan IPhoneReplugDoubt = TimeSpan.FromMinutes(10);

    private string? IPhoneHintDeviceKey => iphoneMemoryDeviceId ?? IPhoneDevices.FirstOrDefault()?.DeviceId;

    /// <summary>Two complete checks in a row gave the same number (T140): the iPhone shows this list, not a frozen part.</summary>
    public bool IsIPhoneListStable => iphoneListStability.IsStable(IPhoneHintDeviceKey);

    /// <summary>
    /// «Вероятно iCloud» (T140): the list is stable and the person was looking for more (Scan again over a finished
    /// list, Check from scratch, plugging in again soon, or a short listing). Not another round of plugging in: the cause
    /// is most likely iCloud Photos' «Optimize iPhone Storage» (<see cref="IPhoneICloudHintText"/>).
    /// </summary>
    public bool IsIPhoneProbablyICloud => iphoneListStability.IsProbablyICloudLimited(IPhoneHintDeviceKey);

    public string IPhoneICloudHintText => Strings.IPhone_ICloudOptimizeHint;

    /// <summary>A check read the whole iPhone: counted for T140, and said in the log.</summary>
    private void NoteIPhoneCheckComplete(IPhoneMediaScanResult result)
    {
        if (IPhoneHintDeviceKey is not { } key || !result.IsFreshScan)
        {
            return;
        }

        var wasICloud = iphoneListStability.IsProbablyICloudLimited(key);
        var stable = iphoneListStability.NoteCompleteCheck(key, result.TotalFound, result.ObjectsVisited ?? 0);
        iphoneCompleteCheckAt[key] = DateTimeOffset.UtcNow;
        if (stable)
        {
            PearlLog.Info("iphone", $"The iPhone gave the same list again: {result.TotalFound} files, {result.ObjectsVisited ?? 0} objects (a stable list, not a frozen one).");
        }

        if (!wasICloud && iphoneListStability.IsProbablyICloudLimited(key))
        {
            PearlLog.Info("iphone", "A stable list while looking for more photos: probably iCloud Photos' Optimize iPhone Storage.");
        }

        RaiseIPhoneHintState();
    }

    /// <summary>Scan again over a finished list, or Check from scratch: the person looks for more.</summary>
    private void NoteIPhoneDoubt()
    {
        if (IPhoneHintDeviceKey is { } key)
        {
            iphoneListStability.NoteDoubt(key);
        }
    }

    private void NoteIPhoneShortListingForHints()
    {
        if (IPhoneHintDeviceKey is { } key)
        {
            iphoneListStability.NoteShortListing(key);
            RaiseIPhoneHintState();
        }
    }

    /// <summary>Plugged in again soon after a complete check of the same iPhone (the tester's 20 rounds).</summary>
    private void NoteIPhoneConnectedForHints(string deviceKey)
    {
        if (iphoneCompleteCheckAt.TryGetValue(deviceKey, out var at) && DateTimeOffset.UtcNow - at < IPhoneReplugDoubt)
        {
            iphoneListStability.NoteDoubt(deviceKey);
        }
    }

    /// <summary>How many empty first answers in a row are read on quietly before the usual handling (T140).</summary>
    internal const int IPhoneEmptyAnswersAllowed = 2;

    /// <summary>The pause before reading again after an empty first answer.</summary>
    internal TimeSpan IPhoneEmptyAnswerPause { get; set; } = TimeSpan.FromSeconds(2);

    private int iphoneEmptyAnswers;
    private bool iphonePauseBeforeNextStep;

    /// <summary>
    /// T140: right after plugging in the iPhone may answer with nothing listed yet (status Partial, 0 objects; no photo
    /// folder shown, which a known iPhone otherwise means locked). That isn't "not all photos": the list on screen stays
    /// as it is, and Pearl reads again after a short pause, quietly. A short listing (T73c) has its own way.
    /// </summary>
    internal static bool IsNothingListedYet(IPhoneMediaScanResult result)
        => result.IsFreshScan
           && result.ScanStatus == IPhoneMediaScanStatuses.Partial
           && result.ObjectsVisited == 0
           && result.TerminationReason is not (IPhoneScanTerminationReasons.DeviceDisconnected or IPhoneScanTerminationReasons.Cancelled
               or IPhoneScanTerminationReasons.ListedPartly);

    /// <summary>True when this answer is read on quietly (and isn't put on screen).</summary>
    private bool ReadOnQuietlyAfterEmptyAnswer(IPhoneMediaScanResult result)
    {
        if (!IsNothingListedYet(result))
        {
            if (result.ObjectsVisited is > 0)
            {
                iphoneEmptyAnswers = 0;
            }

            return false;
        }

        // After these, a locked iPhone (no folder shown) is asked to be unlocked, as before.
        if (iphoneEmptyAnswers >= IPhoneEmptyAnswersAllowed)
        {
            return false;
        }

        iphoneEmptyAnswers++;
        iphonePauseBeforeNextStep = true;
        PearlLog.Info("iphone", $"The iPhone listed nothing yet ({result.TerminationReason}); Pearl reads again quietly ({iphoneEmptyAnswers} of {IPhoneEmptyAnswersAllowed}).");
        return true;
    }

    private async Task PauseAfterEmptyAnswerAsync(CancellationToken cancellationToken)
    {
        if (!iphonePauseBeforeNextStep)
        {
            return;
        }

        iphonePauseBeforeNextStep = false;
        if (IPhoneEmptyAnswerPause > TimeSpan.Zero)
        {
            await Task.Delay(IPhoneEmptyAnswerPause, cancellationToken).ConfigureAwait(true);
        }
    }

    private void RaiseIPhoneHintState()
    {
        foreach (var name in new[]
                 {
                     nameof(WindowsDeviceSurvey), nameof(IsIPhoneNotSeenByWindows), nameof(IsAppleDriverMissing),
                     nameof(IsIPhoneListStable), nameof(IsIPhoneProbablyICloud)
                 })
        {
            OnPropertyChanged(name);
        }

        // The page's signals (Interface, T139/T141/T142) follow Media's.
        OnPropertyChanged(nameof(IPhoneICloudSuspected));
        OnPropertyChanged(nameof(IPhoneWindowsBlindSuspected));
        RaiseIPhoneHelpState();
    }
}
