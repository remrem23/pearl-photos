using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>How an import ended (T55, P10): the result's title, its mark, the status chip and the way on (iPhone and folder).</summary>
public enum ImportOutcome
{
    /// <summary>Everything chosen was copied: the green check.</summary>
    Copied,

    /// <summary>Everything chosen was in the library already.</summary>
    AlreadyInLibrary,

    /// <summary>Stopped with Stop: neutral, and Continue for what is left.</summary>
    Stopped,

    /// <summary>The iPhone went away (disconnected, locked, not answering, another one): Scan again.</summary>
    LostIPhone,

    /// <summary>Copied, but some items couldn't be: amber, Show which, Scan again.</summary>
    WithProblems,

    /// <summary>Nothing could be copied.</summary>
    NothingCopied
}

/// <summary>
/// iPhone Import, told honestly (T55, P10): Stopping… while it stops, a neutral "Import stopped · 23 copied, 143 left"
/// and Continue after Stop, a result with failures that says so (no green check) with Show which and Scan again, the
/// items only in iCloud counted on a line of their own, what is left while copying, and Troubleshooting in words (the
/// technical details are copied for support, never shown raw).
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private ImportOutcome iphoneImportOutcome;
    private int iphoneLeftCount;
    private string iphoneICloudText = "";
    private string iphoneImportRemainingText = "";
    private string iphoneTroubleCopiedText = "";
    private bool iphoneImportHasVideos;
    private long iphoneImportTotalBytes;
    private Dictionary<string, long> iphoneImportFileBytes = new(StringComparer.OrdinalIgnoreCase);
    private ImportRemaining? iphoneRemaining;
    private RelayCommand? iphoneDoneNextCommand;
    private RelayCommand? copyIPhoneTroubleDetailsCommand;

    public ImportOutcome IPhoneImportOutcome
    {
        get => iphoneImportOutcome;
        private set
        {
            if (SetProperty(ref iphoneImportOutcome, value))
            {
                OnPropertyChanged(nameof(IsIPhoneResultSuccess));
                OnPropertyChanged(nameof(IsIPhoneResultStopped));
                OnPropertyChanged(nameof(IsIPhoneResultProblem));
            }
        }
    }

    /// <summary>The green check: everything chosen is in the library now.</summary>
    public bool IsIPhoneResultSuccess => IPhoneImportOutcome is ImportOutcome.Copied or ImportOutcome.AlreadyInLibrary;

    /// <summary>A neutral stop mark: stopped by you, or the iPhone went away.</summary>
    public bool IsIPhoneResultStopped => IPhoneImportOutcome is ImportOutcome.Stopped or ImportOutcome.LostIPhone;

    /// <summary>The amber warning: some items, or all, couldn't be copied.</summary>
    public bool IsIPhoneResultProblem => IPhoneImportOutcome is ImportOutcome.WithProblems or ImportOutcome.NothingCopied;

    /// <summary>"3 items are only in iCloud…": what was found and what to do, on a line of its own (I9).</summary>
    public string IPhoneICloudText
    {
        get => iphoneICloudText;
        private set
        {
            if (SetProperty(ref iphoneICloudText, value))
            {
                OnPropertyChanged(nameof(HasIPhoneICloudText));
            }
        }
    }

    public bool HasIPhoneICloudText => IPhoneICloudText.Length > 0;

    private string iphoneNotOnIPhoneText = "";
    private string iphoneConvertedText = "";

    /// <summary>T133: "3 items are no longer on the iPhone (deleted on the phone)."</summary>
    public string IPhoneNotOnIPhoneText
    {
        get => iphoneNotOnIPhoneText;
        private set
        {
            if (SetProperty(ref iphoneNotOnIPhoneText, value))
            {
                OnPropertyChanged(nameof(HasIPhoneNotOnIPhoneText));
            }
        }
    }

    public bool HasIPhoneNotOnIPhoneText => IPhoneNotOnIPhoneText.Length > 0;

    /// <summary>T133 (T59): the iPhone gives converted copies; how to have it give the originals.</summary>
    public string IPhoneConvertedText
    {
        get => iphoneConvertedText;
        private set
        {
            if (SetProperty(ref iphoneConvertedText, value))
            {
                OnPropertyChanged(nameof(HasIPhoneConvertedText));
                OnPropertyChanged(nameof(IPhoneJpegCopiesSuspected));
                RaiseIPhoneHelpState();
            }
        }
    }

    public bool HasIPhoneConvertedText => IPhoneConvertedText.Length > 0;

    private string iphoneResultShownText = "";

    /// <summary>The result's plain limit: "From the 18,700 items the iPhone showed on this connection." (T73c).</summary>
    public string IPhoneResultShownText
    {
        get => iphoneResultShownText;
        private set => SetProperty(ref iphoneResultShownText, value);
    }

    private string iphoneFilesChangedText = "";

    /// <summary>"3 files weren't found where they were read…": on a line of its own (T73b, E).</summary>
    public string IPhoneFilesChangedText
    {
        get => iphoneFilesChangedText;
        private set
        {
            if (SetProperty(ref iphoneFilesChangedText, value))
            {
                OnPropertyChanged(nameof(HasIPhoneFilesChangedText));
            }
        }
    }

    public bool HasIPhoneFilesChangedText => IPhoneFilesChangedText.Length > 0;

    /// <summary>Copying: "143 left · 1,2 GB", then "· about 4 min" once the pace is steady (I6).</summary>
    public string IPhoneImportRemainingText
    {
        get => iphoneImportRemainingText;
        private set
        {
            if (SetProperty(ref iphoneImportRemainingText, value))
            {
                OnPropertyChanged(nameof(HasIPhoneImportRemainingText));
            }
        }
    }

    public bool HasIPhoneImportRemainingText => IPhoneImportRemainingText.Length > 0;

    /// <summary>The result's way on: Continue after Stop, Scan again when the iPhone went away or items failed, else Import more.</summary>
    public string IPhoneDoneNextText => IPhoneImportOutcome switch
    {
        ImportOutcome.Stopped when iphoneLeftCount > 0 => PearlText.Format(Strings.IPhone_ContinueLeft, iphoneLeftCount),
        ImportOutcome.LostIPhone or ImportOutcome.WithProblems or ImportOutcome.NothingCopied => Strings.IPhone_ScanAgain,
        _ => Strings.IPhone_ImportMore
    };

    public ICommand IPhoneDoneNextCommand
        => iphoneDoneNextCommand ??= new RelayCommand(_ => _ = RunIPhoneDoneNextAsync(), () => IsIPhoneDone && !IsBusy);

    private Task RunIPhoneDoneNextAsync() => IPhoneImportOutcome switch
    {
        ImportOutcome.Stopped when iphoneLeftCount > 0 => ContinueIPhoneImportAsync(),
        ImportOutcome.LostIPhone or ImportOutcome.WithProblems or ImportOutcome.NothingCopied => ScanIPhoneAsync(),
        _ => ImportMoreFromIPhoneAsync()
    };

    /// <summary>
    /// Continue after Stop: back to the scan with the items that were chosen and not copied chosen again, then the usual
    /// question before copying. What was copied shows as already in the library.
    /// </summary>
    internal async Task ContinueIPhoneImportAsync()
    {
        string[] wanted;
        lock (iphoneImportItemsGate)
        {
            wanted = [.. iphoneImportItemById.Keys];
        }

        await ImportMoreFromIPhoneAsync().ConfigureAwait(true);
        if (IsIPhoneDone || !HasActionableIPhoneSession)
        {
            return;
        }

        await RunGuardedAsync(async () =>
        {
            var set = wanted.ToHashSet(StringComparer.Ordinal);
            var ids = AddLivePartners(IPhoneMediaCandidates
                .Where(row => set.Contains(row.CandidateId) && row.IsSelectionEnabled)
                .Select(row => row.CandidateId));
            if (ids.Length == 0)
            {
                return;
            }

            await coordinator.SetIPhoneItemsSelectionAsync(RequirePaths(), IPhoneScanImportSessionId, ids, selected: true).ConfigureAwait(true);
            var chosen = ids.ToHashSet(StringComparer.Ordinal);
            foreach (var row in IPhoneMediaCandidates)
            {
                row.IsSelected = chosen.Contains(row.CandidateId);
            }

            RefreshIPhoneCounts();
            RaiseIPhonePresentationState();
        }, Strings.IPhone_ContinueFailed).ConfigureAwait(true);

        if (CanImportIPhone)
        {
            await ImportIPhoneAsync().ConfigureAwait(true);
        }
    }

    /// <summary>"12 photos copied" when what was chosen holds no video (a Live Photo is a photo), else "12 items copied" (D20).</summary>
    private string IPhoneMediaCopied(int count)
        => PearlText.Plural(iphoneImportHasVideos ? Strings.IPhone_ItemsCopied : Strings.IPhone_PhotosCopied, count);

    /// <summary>Before copying: each chosen file's size by name, for "1,2 GB left" (I6).</summary>
    private void RememberIPhoneImportSizes(IReadOnlyCollection<IPhoneMediaCandidateRowViewModel> selected)
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in selected)
        {
            sizes.TryAdd(row.OriginalFilename, row.FileSizeBytes ?? 0);
        }

        iphoneImportHasVideos = selected.Any(row => row.IsVideo && !row.IsLiveMotion && !row.IsLive);
        lock (iphoneImportItemsGate)
        {
            iphoneImportFileBytes = sizes;
        }

        iphoneImportTotalBytes = sizes.Values.Sum();
        iphoneRemaining = new ImportRemaining();
        IPhoneImportRemainingText = "";
    }

    /// <summary>Copying: what is left in items and bytes (the files done so far are known from the progress).</summary>
    private void UpdateIPhoneImportRemaining(int processed, int total)
    {
        long doneBytes;
        lock (iphoneImportItemsGate)
        {
            doneBytes = iphoneImportFileStatus.Keys.Sum(name => iphoneImportFileBytes.TryGetValue(name, out var bytes) ? bytes : 0);
        }

        IPhoneImportRemainingText = iphoneRemaining?.Describe(total - processed, Math.Max(0, iphoneImportTotalBytes - doneBytes), doneBytes, processed) ?? "";
    }

    // Troubleshooting (I1) --------------------------------------------------------------------------------------------

    /// <summary>What Windows sees, in a sentence and what to do: never the helper's own words, never "ready" after a failed scan.</summary>
    public string IPhoneTroubleSummary => IPhoneImportState switch
    {
        IPhoneImportState.NotConnected => Strings.IPhone_TroubleNotConnected,
        IPhoneImportState.NotReady => Strings.IPhone_TroubleNotReady,
        IPhoneImportState.ScanFailed => Strings.IPhone_TroubleScanFailed,
        _ => Strings.IPhone_TroubleReady
    };

    /// <summary>For Pearl's support: what Windows and Pearl's iPhone helper said, copied with Copy details (also in Pearl's log).</summary>
    public string IPhoneTroubleDetails => string.Join(
        Environment.NewLine,
        new[]
        {
            $"State: {IPhoneImportState}",
            $"Device: {IPhoneDetectionStatus} {IPhoneDetectionSummary}",
            IPhoneDetectionRecommendation,
            IPhoneBackendStatus,
            IPhoneWpdDiagnosticsSummary,
            $"Scan: {IPhoneScanResultStatus ?? "-"}, {IPhoneScanTerminationReason ?? "-"}. {IPhoneScanSummary} {IPhoneScanMessage}",
            IPhoneScanProgressText
        }.Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line.Trim()));

    /// <summary>"Copied": said after Copy details.</summary>
    public string IPhoneTroubleCopiedText
    {
        get => iphoneTroubleCopiedText;
        private set => SetProperty(ref iphoneTroubleCopiedText, value);
    }

    public ICommand CopyIPhoneTroubleDetailsCommand
        => copyIPhoneTroubleDetailsCommand ??= new RelayCommand(_ =>
        {
            try
            {
                CopyTextToClipboard(IPhoneTroubleDetails);
                IPhoneTroubleCopiedText = Strings.IPhone_TroubleCopied;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                IPhoneTroubleCopiedText = Strings.IPhone_TroubleCopyFailed;
            }
        });
}
