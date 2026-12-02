using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>Where the Folder Import page is: one card that changes with the state, one primary button.</summary>
public enum FolderImportState
{
    /// <summary>No folder chosen: the choose-a-folder card, no action bar.</summary>
    Empty,

    /// <summary>The chosen folder is being counted.</summary>
    Scanning,

    /// <summary>Counted: what the folder holds, and the choice between adding it in place and copying it.</summary>
    Ready,

    /// <summary>Adding (indexing in place) or copying.</summary>
    Working,

    /// <summary>The result, with the way to the photos.</summary>
    Done,

    /// <summary>The folder cannot be used (inside the library, missing, unreadable, no photos).</summary>
    Error
}

/// <summary>One figure of an import's result: "1 200" + "Copied"; failures are a warning with Details.</summary>
public sealed record ImportResultStat(string Value, string Label, bool IsWarning = false, bool HasDetails = false);

/// <summary>The last tile of a result's pictures: how many more were added than shown ("+1 184").</summary>
public sealed record ImportMoreTile(string Text);

/// <summary>How a folder joins the library.</summary>
public enum FolderImportMethod
{
    /// <summary>Indexed where it is: nothing is copied (recommended).</summary>
    AddInPlace,

    /// <summary>Copied into the Pearl library folder (Staging, verification, SHA-256, duplicate policy).</summary>
    Copy
}

/// <summary>
/// The Folder Import page (T32a): a state machine (Empty → Scanning → Ready → Working → Done, or Error) that the page's one
/// card and its action bar show. Adding indexes the folder in place (nothing is copied); copying asks for confirmation,
/// shows its progress after each file (throttled to a few updates a second) and can be stopped between files.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>Progress on the import pages is applied at most this often.</summary>
    internal static readonly TimeSpan FolderImportProgressInterval = TimeSpan.FromMilliseconds(250);

    private FolderImportState folderImportState = FolderImportState.Empty;
    private FolderImportMethod folderImportMethod = FolderImportMethod.AddInPlace;
    private FolderImportMethod folderImportRunningMethod = FolderImportMethod.AddInPlace;
    private string folderImportProgressTitle = "";
    private double folderImportProgressValue;
    private bool isFolderImportProgressIndeterminate = true;
    private string folderImportResultText = "";
    private bool isFolderImportResultPartial;
    private string folderImportFailureText = "";
    private string folderImportErrorText = "";
    private bool isFolderImportDetailsOpen;
    private bool isTypingImportPath;
    private long importFolderPreviewBytes;
    private string? lastFolderImportSessionId;
    private string folderImportRunningName = "";
    private CancellationTokenSource? folderCopyStop;
    private bool isFolderCopyStopping;
    private RelayCommand? folderImportPrimaryCommand;
    private RelayCommand? folderImportSecondaryCommand;
    private RelayCommand? toggleTypeImportPathCommand;
    private RelayCommand? toggleFolderImportDetailsCommand;
    private RelayCommand? manageLibraryFoldersCommand;
    private string folderImportResultTitle = "";
    private string folderImportResultSubtitle = "";
    private string folderImportResultMoreText = "";
    private readonly object folderImportResultGate = new();
    private readonly List<string> folderImportResultPaths = [];
    private bool folderImportLibraryFoldersObserved;
    private CancellationTokenSource? folderAddStop;
    private bool isFolderAddStopping;
    private ImportOutcome folderImportOutcome;
    private int folderImportLeftCount;
    private int folderImportAlreadyInLibraryCount;
    private string folderImportRemainingText = "";
    private ImportRemaining? folderCopyRemaining;
    private readonly HashSet<string> folderCopyDoneFiles = new(StringComparer.OrdinalIgnoreCase);
    private long folderCopyDoneBytes;
    private RelayCommand? folderImportDoneNextCommand;

    public FolderImportState FolderImportState
    {
        get => folderImportState;
        private set
        {
            if (SetProperty(ref folderImportState, value))
            {
                RaiseFolderImportState();
            }
        }
    }

    public bool IsFolderImportEmpty => FolderImportState == FolderImportState.Empty;

    public bool IsFolderImportScanning => FolderImportState == FolderImportState.Scanning;

    public bool IsFolderImportReady => FolderImportState == FolderImportState.Ready;

    public bool IsFolderImportWorking => FolderImportState == FolderImportState.Working;

    public bool IsFolderImportDone => FolderImportState == FolderImportState.Done;

    public bool IsFolderImportError => FolderImportState == FolderImportState.Error;

    /// <summary>The chosen folder's line (path and Change) shows from the scan to the result.</summary>
    public bool IsFolderImportSourceVisible => FolderImportState is FolderImportState.Scanning or FolderImportState.Ready
        or FolderImportState.Working or FolderImportState.Done;

    /// <summary>Change (another folder) while there is nothing running.</summary>
    public bool CanChangeImportFolder => FolderImportState == FolderImportState.Ready;

    /// <summary>
    /// The action bar shows while a choice is made (Ready) or work goes on (Working). Empty, Done and Error have their
    /// buttons in the card, next to what they act on, and the card ends where its content ends.
    /// </summary>
    public bool IsFolderImportBarVisible => FolderImportState is FolderImportState.Ready or FolderImportState.Working;

    public FolderImportMethod FolderImportMethod
    {
        get => folderImportMethod;
        set
        {
            if (SetProperty(ref folderImportMethod, value))
            {
                RaiseFolderImportState();
            }
        }
    }

    /// <summary>The "Add to Library" card is chosen (two-way, for the card's radio button).</summary>
    public bool IsAddInPlaceMethod
    {
        get => FolderImportMethod == FolderImportMethod.AddInPlace;
        set
        {
            if (value)
            {
                FolderImportMethod = FolderImportMethod.AddInPlace;
            }
        }
    }

    /// <summary>The "Copy into Pearl Library" card is chosen.</summary>
    public bool IsCopyMethod
    {
        get => FolderImportMethod == FolderImportMethod.Copy;
        set
        {
            if (value)
            {
                FolderImportMethod = FolderImportMethod.Copy;
            }
        }
    }

    /// <summary>The chosen folder's name (its last path part).</summary>
    public string FolderImportSourceName => FolderName(ImportSourcePath);

    /// <summary>The chosen folder's path, shortened in the middle (the full path is the tooltip).</summary>
    public string FolderImportSourcePathShort => ShortenPathMiddle(ImportSourcePath, 72);

    /// <summary>Ready: what the chosen way does, next to the choice ("Copies 1 329 items · needs 3.2 GB").</summary>
    public string FolderImportMethodSummary
    {
        get
        {
            var count = ImportFolderPreviewImportableCount;
            if (IsCopyMethod)
            {
                return importFolderPreviewBytes > 0
                    ? PearlText.Plural(Strings.FolderImport_CopiesNeeds, count, DesktopMetadataFormatter.FormatFileSize(importFolderPreviewBytes))
                    : PearlText.Plural(Strings.FolderImport_Copies, count);
            }

            return PearlText.Plural(Strings.FolderImport_AddsNoSpace, count);
        }
    }

    /// <summary>Done: the result in a few words ("1 200 photos copied").</summary>
    /// <summary>The folder's name in the import's words: a long one cut in the middle (whole in the tooltip, T56, W6).</summary>
    private string FolderImportRunningShortName => TextFit.ShortenMiddle(folderImportRunningName, 40);

    /// <summary>The folder's whole name, for the tooltip of the result and the progress.</summary>
    public string FolderImportRunningName => folderImportRunningName;

    public string FolderImportResultTitle
    {
        get => folderImportResultTitle;
        private set => SetProperty(ref folderImportResultTitle, value);
    }

    /// <summary>Done: where the photos went ("Added to your library from Summer 2024").</summary>
    public string FolderImportResultSubtitle
    {
        get => folderImportResultSubtitle;
        private set => SetProperty(ref folderImportResultSubtitle, value);
    }

    /// <summary>Done: the figures (Copied, Already in library, Failed when any).</summary>
    public ObservableCollection<ImportResultStat> FolderImportStats { get; } = [];

    /// <summary>
    /// Done: pictures of what was added (up to two rows of eight, <see cref="ImportPreviewItem"/>), the last tile an
    /// <see cref="ImportMoreTile"/> when more were added. The files seen while the import ran: nothing is read anew.
    /// </summary>
    public ObservableCollection<object> FolderImportResultSamples { get; } = [];

    /// <summary>Done: "+1 184" when more were added than the pictures show, or empty.</summary>
    public string FolderImportResultMoreText
    {
        get => folderImportResultMoreText;
        private set => SetProperty(ref folderImportResultMoreText, value);
    }

    /// <summary>Empty: the folders already in the library (indexed in place), for context; hidden when there are none.</summary>
    public IReadOnlyList<LibraryFolderRowViewModel> ImportPageLibraryFolders
    {
        get
        {
            if (!folderImportLibraryFoldersObserved)
            {
                folderImportLibraryFoldersObserved = true;
                LibraryFolders.CollectionChanged += (_, _) =>
                {
                    OnPropertyChanged(nameof(ImportPageLibraryFolders));
                    OnPropertyChanged(nameof(HasImportPageLibraryFolders));
                };
            }

            return LibraryFolders.Where(folder => folder.IsActive && folder.Folder.Kind == LibraryFolderKind.UserMedia).ToList();
        }
    }

    public bool HasImportPageLibraryFolders => ImportPageLibraryFolders.Count > 0;

    /// <summary>Opens Preferences → Library, where library folders are managed.</summary>
    public ICommand ManageLibraryFoldersCommand
        => manageLibraryFoldersCommand ??= new RelayCommand(_ =>
        {
            NavigateToPage(SettingsPage);
            SettingsSection = SettingsLibrarySection;
        });

    /// <summary>One line: what the folder holds and what is left out.</summary>
    public string FolderImportCountsText
    {
        get
        {
            var parts = new List<string>();
            void Add(int count, string forms)
            {
                if (count > 0)
                {
                    parts.Add(PearlText.Plural(forms, count));
                }
            }

            Add(ImportFolderPreviewPhotoCount, Strings.Count_Photos);
            Add(ImportFolderPreviewVideoCount, Strings.Count_Videos);
            Add(ImportFolderPreviewRawCount, Strings.FolderImport_CountRaw);
            var other = ImportFolderPreviewImportableCount - ImportFolderPreviewPhotoCount - ImportFolderPreviewVideoCount - ImportFolderPreviewRawCount;
            Add(other, Strings.FolderImport_CountOtherItems);
            if (folderImportAlreadyInLibraryCount > 0)
            {
                parts.Add(PearlText.Format(Strings.FolderImport_CountAlreadyInLibrary, folderImportAlreadyInLibraryCount));
            }

            var text = string.Join(" · ", parts);
            return ImportFolderPreviewUnsupportedCount switch
            {
                0 => text,
                var skipped => $"{text} · {PearlText.Plural(Strings.FolderImport_OtherFilesSkipped, skipped)}"
            };
        }
    }

    /// <summary>Ready: how many of the folder's files are already in the library (by path, or name and size), before anything is added (I16).</summary>
    public int FolderImportAlreadyInLibraryCount
    {
        get => folderImportAlreadyInLibraryCount;
        private set
        {
            if (SetProperty(ref folderImportAlreadyInLibraryCount, value))
            {
                OnPropertyChanged(nameof(FolderImportCountsText));
            }
        }
    }

    /// <summary>Copying: "143 left · 1,2 GB", then "· about 4 min" once the pace is steady (I6).</summary>
    public string FolderImportRemainingText
    {
        get => folderImportRemainingText;
        private set
        {
            if (SetProperty(ref folderImportRemainingText, value))
            {
                OnPropertyChanged(nameof(HasFolderImportRemainingText));
            }
        }
    }

    public bool HasFolderImportRemainingText => FolderImportRemainingText.Length > 0;

    /// <summary>How the copy or the add ended: the green check, a neutral stop, or the amber warning (T55).</summary>
    public ImportOutcome FolderImportOutcome
    {
        get => folderImportOutcome;
        private set
        {
            if (SetProperty(ref folderImportOutcome, value))
            {
                OnPropertyChanged(nameof(IsFolderImportResultSuccess));
                OnPropertyChanged(nameof(IsFolderImportResultStopped));
                OnPropertyChanged(nameof(IsFolderImportResultProblem));
                OnPropertyChanged(nameof(FolderImportDoneNextText));
            }
        }
    }

    public bool IsFolderImportResultSuccess => FolderImportOutcome is ImportOutcome.Copied or ImportOutcome.AlreadyInLibrary;

    public bool IsFolderImportResultStopped => FolderImportOutcome == ImportOutcome.Stopped;

    public bool IsFolderImportResultProblem => FolderImportOutcome is ImportOutcome.WithProblems or ImportOutcome.NothingCopied;

    /// <summary>The result's way on: Continue after Stop, Try again when files couldn't be copied, else Add another folder.</summary>
    public string FolderImportDoneNextText => FolderImportOutcome switch
    {
        ImportOutcome.Stopped => folderImportLeftCount > 0 ? PearlText.Format(Strings.FolderImport_ContinueLeft, folderImportLeftCount) : Strings.FolderImport_Continue,
        ImportOutcome.WithProblems or ImportOutcome.NothingCopied => Strings.FolderImport_TryAgain,
        _ => Strings.FolderImport_AddAnotherFolder
    };

    public ICommand FolderImportDoneNextCommand
        => folderImportDoneNextCommand ??= new RelayCommand(_ => RunFolderImportDoneNext(), () => IsFolderImportDone && !IsBusy && !IsLibraryIndexing);

    /// <summary>
    /// Continue and Try again run the same folder again: a copy skips what it copied already (exact copies), so only the
    /// rest is copied; an add checks the folder again and adds what it hadn't reached.
    /// </summary>
    private void RunFolderImportDoneNext()
    {
        switch (FolderImportOutcome)
        {
            case ImportOutcome.Stopped or ImportOutcome.WithProblems or ImportOutcome.NothingCopied when folderImportRunningMethod == FolderImportMethod.Copy:
                ObserveBackgroundFault(RunGuardedAsync(() => RunFolderCopyAsync(RequirePaths(), skipExactDuplicates: true), Strings.FolderImport_Failed));
                break;
            case ImportOutcome.Stopped or ImportOutcome.WithProblems or ImportOutcome.NothingCopied:
                ObserveBackgroundFault(AddFolderInPlaceAsync());
                break;
            default:
                ImportSourcePath = "";
                break;
        }
    }

    /// <summary>Ready: counts what is already in the library, in the background (the count joins the folder's line).</summary>
    private async Task CountFolderAlreadyInLibraryAsync(FolderImportPreview preview)
    {
        FolderImportAlreadyInLibraryCount = 0;
        if (preview.Files is not { Count: > 0 } files || currentPaths is not { } paths)
        {
            return;
        }

        try
        {
            var count = await coordinator.CountAlreadyInLibraryAsync(paths, files).ConfigureAwait(true);
            if (string.Equals(importFolderPreviewPath, preview.FolderPath, StringComparison.OrdinalIgnoreCase) && FolderImportState == FolderImportState.Ready)
            {
                FolderImportAlreadyInLibraryCount = count;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            // Only a courtesy: the copy itself still finds each one that is there.
        }
    }

    /// <summary>The Copy card's text, with the space a copy needs.</summary>
    public string FolderImportCopyCardText => importFolderPreviewBytes > 0
        ? PearlText.Format(Strings.FolderImport_CopyCardNeeds, DesktopMetadataFormatter.FormatFileSize(importFolderPreviewBytes))
        : Strings.FolderImport_CopyCard;

    /// <summary>A few of the folder's files, as small pictures.</summary>
    public ObservableCollection<ImportPreviewItem> FolderImportSamples { get; } = [];

    /// <summary>The last files the running import processed.</summary>
    public ImportRibbon FolderImportRibbon { get; } = new();

    public string FolderImportProgressTitle
    {
        get => folderImportProgressTitle;
        private set => SetProperty(ref folderImportProgressTitle, value);
    }

    /// <summary>How much of the running work is done, 0 to 1.</summary>
    public double FolderImportProgressValue
    {
        get => folderImportProgressValue;
        private set => SetProperty(ref folderImportProgressValue, value);
    }

    public bool IsFolderImportProgressIndeterminate
    {
        get => isFolderImportProgressIndeterminate;
        private set => SetProperty(ref isFolderImportProgressIndeterminate, value);
    }

    /// <summary>Done: what happened, in one line.</summary>
    public string FolderImportResultText
    {
        get => folderImportResultText;
        private set => SetProperty(ref folderImportResultText, value);
    }

    /// <summary>
    /// Done, but not everything was copied (stopped before the end, or some files failed): the green check gets the amber
    /// mark, as on iPhone Import's result (T35).
    /// </summary>
    public bool IsFolderImportResultPartial
    {
        get => isFolderImportResultPartial;
        private set => SetProperty(ref isFolderImportResultPartial, value);
    }

    /// <summary>Done: how many files could not be copied ("3 files couldn't be copied."), or empty.</summary>
    public string FolderImportFailureText
    {
        get => folderImportFailureText;
        private set
        {
            if (SetProperty(ref folderImportFailureText, value))
            {
                OnPropertyChanged(nameof(HasFolderImportFailures));
            }
        }
    }

    public bool HasFolderImportFailures => !string.IsNullOrEmpty(FolderImportFailureText);

    /// <summary>Done: each file that failed, with a reason in plain words.</summary>
    public ObservableCollection<string> FolderImportFailureDetails { get; } = [];

    public bool IsFolderImportDetailsOpen
    {
        get => isFolderImportDetailsOpen;
        private set => SetProperty(ref isFolderImportDetailsOpen, value);
    }

    public string FolderImportErrorText
    {
        get => folderImportErrorText;
        private set => SetProperty(ref folderImportErrorText, value);
    }

    /// <summary>Empty: the "Type a path" box is open.</summary>
    public bool IsTypingImportPath
    {
        get => isTypingImportPath;
        private set => SetProperty(ref isTypingImportPath, value);
    }

    /// <summary>The left of the action bar: a summary, what is going on, or why the main button cannot be used.</summary>
    public string FolderImportBarText => FolderImportState switch
    {
        FolderImportState.Ready when IsLibraryIndexing => Strings.FolderImport_BarAnotherAdding,
        FolderImportState.Ready => Strings.FolderImport_BarSubfolders,
        FolderImportState.Working when folderImportRunningMethod == FolderImportMethod.Copy => Strings.FolderImport_CopyStopHint,
        FolderImportState.Working => Strings.FolderImport_BarAdding,
        _ => ""
    };

    /// <summary>The one primary button's label. A disabled button keeps its real label; the bar text says why.</summary>
    public string FolderImportPrimaryText => FolderImportState switch
    {
        FolderImportState.Ready when IsCopyMethod => PearlText.Plural(Strings.FolderImport_PrimaryCopy, ImportFolderPreviewImportableCount),
        FolderImportState.Ready => PearlText.Plural(Strings.FolderImport_PrimaryAdd, ImportFolderPreviewImportableCount),
        FolderImportState.Done => Strings.FolderImport_ShowThesePhotos,
        _ => ""
    };

    /// <summary>The bar's primary button (Ready); Done has its own in the card.</summary>
    public bool HasFolderImportPrimary => FolderImportState == FolderImportState.Ready;

    public ICommand FolderImportPrimaryCommand
        => folderImportPrimaryCommand ??= new RelayCommand(_ => RunFolderImportPrimary(), CanRunFolderImportPrimary);

    public string FolderImportSecondaryText => FolderImportState switch
    {
        FolderImportState.Ready => Strings.FolderImport_ChooseAnotherFolder,
        FolderImportState.Working when folderImportRunningMethod == FolderImportMethod.Copy => isFolderCopyStopping ? Strings.FolderImport_Stopping : Strings.FolderImport_Stop,
        FolderImportState.Working => isFolderAddStopping ? Strings.FolderImport_Stopping : Strings.FolderImport_Stop,
        FolderImportState.Done => Strings.FolderImport_AddAnotherFolder,
        _ => ""
    };

    public string? FolderImportSecondaryHint => FolderImportState != FolderImportState.Working
        ? null
        : folderImportRunningMethod == FolderImportMethod.Copy
            ? Strings.FolderImport_CopyStopHint
            : Strings.FolderImport_AddStopHint;

    /// <summary>The bar's secondary button (Ready, Working); Done has its own in the card.</summary>
    public bool HasFolderImportSecondary => FolderImportState is FolderImportState.Ready or FolderImportState.Working;

    public ICommand FolderImportSecondaryCommand
        => folderImportSecondaryCommand ??= new RelayCommand(_ => RunFolderImportSecondary(), CanRunFolderImportSecondary);

    public ICommand ToggleTypeImportPathCommand
        => toggleTypeImportPathCommand ??= new RelayCommand(_ => IsTypingImportPath = !IsTypingImportPath);

    public ICommand ToggleFolderImportDetailsCommand
        => toggleFolderImportDetailsCommand ??= new RelayCommand(_ => IsFolderImportDetailsOpen = !IsFolderImportDetailsOpen);

    /// <summary>Copy: the question's lines (T66): from where, what is already in the library, the space, the folder untouched.</summary>
    internal IReadOnlyList<ConfirmationLine> BuildFolderCopyConfirmation()
    {
        var lines = new List<ConfirmationLine>
        {
            new(PearlIconKind.Folder, PearlText.Format(Strings.FolderImport_ConfirmFrom, ShortenPathMiddle(ImportSourcePath, 60)), ImportSourcePath),
            new(PearlIconKind.Check, SkipExactDuplicatesForImport
                ? Strings.FolderImport_ConfirmDuplicatesSkipped
                : Strings.FolderImport_ConfirmDuplicatesCopied)
        };
        if (DescribeCopySpace() is { } space)
        {
            lines.Add(new ConfirmationLine(PearlIconKind.Drive, space));
        }

        lines.Add(new ConfirmationLine(PearlIconKind.Privacy, Strings.FolderImport_ConfirmFolderUnchanged));
        return lines;
    }

    private string? DescribeCopySpace()
    {
        if (importFolderPreviewBytes <= 0 || currentPaths is null)
        {
            return null;
        }

        var needs = PearlText.Format(Strings.FolderImport_NeedsAbout, DesktopMetadataFormatter.FormatFileSize(importFolderPreviewBytes));
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(currentPaths.Root))!);
            return PearlText.Format(Strings.FolderImport_NeedsAndFree, needs, DesktopMetadataFormatter.FormatFileSize(drive.AvailableFreeSpace), drive.Name.TrimEnd('\\'));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return needs;
        }
    }

    /// <summary>"item" or "items" (still used by another page's status line).</summary>
    private static string Items(int count) => count == 1 ? "item" : "items";

    /// <summary>A long path shortened in the middle, its start and its folder's own name kept (see <see cref="TextFit"/>).</summary>
    internal static string ShortenPathMiddle(string? path, int maxLength) => TextFit.ShortenPath(path, maxLength);

    /// <summary>Any thread: a file the running import added, kept (the first two rows' worth) for the result's pictures.</summary>
    private void RememberResultFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        lock (folderImportResultGate)
        {
            if (folderImportResultPaths.Count < 16 && !folderImportResultPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                folderImportResultPaths.Add(path);
            }
        }
    }

    private void ClearResultFiles()
    {
        lock (folderImportResultGate)
        {
            folderImportResultPaths.Clear();
        }

        FolderImportResultSamples.Clear();
        FolderImportStats.Clear();
        FolderImportResultMoreText = "";
        ClearFolderAddSummary();
    }

    /// <summary>Done: the pictures of what was added, with "+N" for the rest.</summary>
    private void ShowResultFiles(int added)
    {
        // T174: an import from a folder ended (its copies take room on the photos' drive).
        RequestPhotosDriveRefresh();

        string[] paths;
        lock (folderImportResultGate)
        {
            paths = [.. folderImportResultPaths];
        }

        FolderImportResultSamples.Clear();
        var shown = ImportSampleCount(paths.Length, added);
        foreach (var path in paths.Take(shown))
        {
            var item = new ImportPreviewItem(path);
            FolderImportResultSamples.Add(item);
            item.Load();
        }

        FolderImportResultMoreText = added > shown && shown > 0 ? $"+{PearlFormat.Number(added - shown)}" : "";
        if (FolderImportResultMoreText.Length > 0)
        {
            FolderImportResultSamples.Add(new ImportMoreTile(FolderImportResultMoreText));
        }
    }

    /// <summary>
    /// How many pictures a result shows (rows of eight, two at most): with a "+N" tile after them they end a whole row,
    /// so the tile never stands alone on a row (T55, I18).
    /// </summary>
    internal static int ImportSampleCount(int available, int added)
    {
        var shown = Math.Min(available, 16);
        if (added <= shown)
        {
            return shown;
        }

        shown = Math.Min(shown, 15);
        var wholeRows = (shown + 1) / 8 * 8 - 1;
        return wholeRows > 0 ? wholeRows : shown;
    }

    /// <summary>The "photos" phrase when the folder held only photos, the "items" one when it also had videos or other media.</summary>
    private string Media(int count, string photoForms, string itemForms)
        => PearlText.Plural(
            ImportFolderPreviewVideoCount == 0 && ImportFolderPreviewRawCount == 0 && ImportFolderPreviewImportableCount == ImportFolderPreviewPhotoCount
                ? photoForms
                : itemForms,
            count);

    private static string FolderName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        var trimmed = Path.TrimEndingDirectorySeparator(path.Trim());
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    private bool CanRunFolderImportPrimary() => FolderImportState switch
    {
        FolderImportState.Ready => HasLibrary && !IsBusy && ImportFolderPreviewImportableCount > 0
            && (IsCopyMethod ? CanImportFolder : !IsLibraryIndexing),
        FolderImportState.Done => true,
        _ => false
    };

    private void RunFolderImportPrimary()
    {
        switch (FolderImportState)
        {
            case FolderImportState.Ready when IsCopyMethod:
                ObserveBackgroundFault(ImportFolderAsync());
                break;
            case FolderImportState.Ready:
                ObserveBackgroundFault(AddFolderInPlaceAsync());
                break;
            case FolderImportState.Done:
                ShowFolderImportPhotos();
                break;
        }
    }

    private bool CanRunFolderImportSecondary() => FolderImportState switch
    {
        FolderImportState.Ready => HasLibrary && !IsBusy,
        FolderImportState.Working when folderImportRunningMethod == FolderImportMethod.Copy => !isFolderCopyStopping,
        FolderImportState.Working => folderAddStop is not null && !isFolderAddStopping,
        FolderImportState.Done => true,
        _ => false
    };

    private void RunFolderImportSecondary()
    {
        switch (FolderImportState)
        {
            case FolderImportState.Ready:
                ObserveBackgroundFault(ChooseImportFolderAsync());
                break;
            case FolderImportState.Working when folderImportRunningMethod == FolderImportMethod.Copy:
                StopFolderCopy();
                break;
            case FolderImportState.Working:
                StopFolderAdd();
                break;
            case FolderImportState.Done:
                ImportSourcePath = "";
                break;
        }
    }

    /// <summary>Copy: stop before the next file. The file being copied finishes and is kept.</summary>
    public void StopFolderCopy()
    {
        if (folderCopyStop is null || isFolderCopyStopping)
        {
            return;
        }

        isFolderCopyStopping = true;
        FolderImportProgressTitle = Strings.FolderImport_StoppingAfterFile;
        folderCopyStop.Cancel();
        StatusMessage = Strings.FolderImport_StoppingCopyStatus;
        RaiseFolderImportState();
    }

    /// <summary>Add in place: stop as copying does (T55, I8). What was added stays; the folder stays in the library.</summary>
    public void StopFolderAdd()
    {
        if (folderAddStop is null || isFolderAddStopping)
        {
            return;
        }

        isFolderAddStopping = true;
        FolderImportProgressTitle = PearlText.Format(Strings.FolderImport_StoppingAdd, FolderImportRunningShortName);
        folderAddStop.Cancel();
        RaiseFolderImportState();
    }

    /// <summary>Done: the grid with the photos of this import (the import's session after a copy; Recently Added after Add).</summary>
    public void ShowFolderImportPhotos()
    {
        if (folderImportRunningMethod == FolderImportMethod.Copy && lastFolderImportSessionId is { } sessionId)
        {
            ShowImportSessionPhotos(sessionId, FolderImportRunningShortName, PearlText.Format(Strings.History_FilterNamedImport, FolderImportRunningShortName));
            return;
        }

        // A folder shown in place: All photos, where its photos now are among the others (T120).
        NavigateToPage(AllPhotosNavigation);
    }

    /// <summary>The page's state follows the chosen path: a new path starts over (a scan follows when it is chosen).</summary>
    private void OnImportSourcePathChangedForPage()
    {
        importFolderPreviewBytes = 0;
        FolderImportSamples.Clear();
        if (FolderImportState != FolderImportState.Working)
        {
            FolderImportState = FolderImportState.Empty;
        }

        RaiseFolderImportState();
    }

    private void ShowFolderImportError(string text)
    {
        FolderImportErrorText = text;
        FolderImportState = FolderImportState.Error;
    }

    /// <summary>Scanning: counts the folder off the UI thread, with a running count.</summary>
    private async Task<FolderImportPreview?> ScanFolderForPageAsync(LibraryPaths paths, CancellationToken cancellationToken)
    {
        string source;
        try
        {
            source = Path.GetFullPath(ImportSourcePath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ShowFolderImportError(Strings.FolderImport_ErrorBadPath);
            return null;
        }

        if (LibraryPathSafety.IsPathInsideLibrary(paths, source))
        {
            ShowFolderImportError(Strings.FolderImport_ErrorInsideLibrary);
            return null;
        }

        if (!Directory.Exists(source))
        {
            ShowFolderImportError(Strings.FolderImport_ErrorNotFound);
            return null;
        }

        IsFolderImportProgressIndeterminate = true;
        FolderImportProgressTitle = Strings.FolderImport_Looking;
        FolderImportState = FolderImportState.Scanning;
        var counted = new ThrottledProgress<int>(
            count => FolderImportProgressTitle = PearlText.Plural(Strings.FolderImport_LookingCount, count),
            FolderImportProgressInterval);
        try
        {
            var preview = await coordinator.PreviewFolderImportAsync(paths, source, cancellationToken, counted).ConfigureAwait(true);
            counted.Complete();
            return preview;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            counted.Complete();
            ShowFolderImportError(ex switch
            {
                UnauthorizedAccessException => Strings.FolderImport_ErrorNoAccess,
                DirectoryNotFoundException => Strings.FolderImport_ErrorNotFound,
                _ => PearlText.Format(Strings.FolderImport_ErrorUnreadable, ex.Message)
            });
            return null;
        }
    }

    /// <summary>Ready (or Error when the folder holds nothing Pearl can add): the samples and the counts.</summary>
    private void ShowFolderPreviewOnPage(FolderImportPreview preview)
    {
        importFolderPreviewBytes = preview.ImportableBytes;
        FolderImportSamples.Clear();
        foreach (var item in preview.SampleItems.Take(16))
        {
            var sample = new ImportPreviewItem(item.SourcePath);
            FolderImportSamples.Add(sample);
            sample.Load();
        }

        if (preview.ImportableCount == 0)
        {
            ShowFolderImportError(preview.TotalFiles == 0
                ? Strings.FolderImport_ErrorEmpty
                : Strings.FolderImport_ErrorNoMedia);
            return;
        }

        FolderImportState = FolderImportState.Ready;
        RaiseFolderImportState();
        ObserveBackgroundFault(CountFolderAlreadyInLibraryAsync(preview));
    }

    /// <summary>Copy, after the confirmation: runs the copy with progress and Stop, then shows the result.</summary>
    private async Task RunFolderCopyAsync(LibraryPaths paths, bool? skipExactDuplicates = null)
    {
        var source = ImportSourcePath;
        folderImportRunningMethod = FolderImportMethod.Copy;
        folderImportRunningName = FolderName(source);
        OnPropertyChanged(nameof(FolderImportRunningName));
        folderCopyStop = new CancellationTokenSource();
        isFolderCopyStopping = false;
        FolderImportRibbon.Clear();
        ClearResultFiles();
        FolderImportProgressValue = 0;
        // Until the first file starts (the copy lists the folder first) the amount done is not known yet.
        IsFolderImportProgressIndeterminate = true;
        FolderImportProgressTitle = PearlText.Plural(Strings.FolderImport_GettingReady, ImportFolderPreviewImportableCount);
        lock (folderCopyDoneFiles)
        {
            folderCopyDoneFiles.Clear();
            folderCopyDoneBytes = 0;
        }

        folderCopyRemaining = new ImportRemaining();
        FolderImportRemainingText = "";
        FolderImportState = FolderImportState.Working;

        var throttled = new ThrottledProgress<FolderImportProgress>(ApplyFolderCopyProgress, FolderImportProgressInterval);
        var control = new FolderImportRunControl
        {
            Progress = new CallbackProgress<FolderImportProgress>(progress =>
            {
                FolderImportRibbon.Remember(progress.LastSourcePath);
                if (progress.LastStatus == ImportItemStatus.Imported)
                {
                    RememberResultFile(progress.LastSourcePath);
                }

                NoteFolderCopyDone(progress.LastSourcePath);
                throttled.Report(progress);
            }),
            StopToken = folderCopyStop.Token
        };

        try
        {
            var options = ImportOptions.Default with { SkipExactDuplicates = skipExactDuplicates ?? SkipExactDuplicatesForImport };
            var result = await coordinator.ImportFolderAsync(paths, source, options, CancellationToken.None, control).ConfigureAwait(true);
            throttled.Complete();
            lastFolderImportSessionId = result.SessionId;
            ImportSummary = result.SkipExactDuplicates
                ? $"Imported {result.ImportedCount}, skipped duplicates {result.SkippedDuplicates}, failed {result.FailedCount}. Exact duplicate check uses staged SHA-256."
                : $"Imported {result.ImportedCount}, imported duplicate copies {result.ImportedDuplicatesCount}, skipped duplicates {result.SkippedDuplicates}, failed {result.FailedCount}. Exact duplicates were allowed for this run.";
            StatusMessage = result.Stopped
                ? $"Folder copy stopped: {result.ImportedCount} copied, {result.NotStartedCount} not copied."
                : $"Folder import completed: {result.SessionId}";

            // A stopped copy keeps its bar where it stopped; a finished one is full.
            var processed = result.TotalItems - result.NotStartedCount;
            if (result.Stopped)
            {
                FolderImportProgressTitle = PearlText.Format(Strings.FolderImport_StoppedAfter, processed, result.TotalItems);
            }
            else
            {
                FolderImportProgressValue = 1;
                FolderImportProgressTitle = Strings.FolderImport_FinishingUp;
            }

            await ProcessPendingJobsCoreAsync(CancellationToken.None, result.ImportedAssetIds.Count).ConfigureAwait(true);
            await WaitForThumbnailsAsync(result.ImportedAssetIds).ConfigureAwait(true);
            await RefreshAllCoreAsync(CancellationToken.None).ConfigureAwait(true);
            ShowFolderCopyResult(result);
        }
        catch (Exception ex)
        {
            throttled.Complete();
            ShowFolderImportError(ex is LibraryLockException
                ? Strings.FolderImport_ErrorLibraryBusy
                : PearlText.Format(Strings.FolderImport_ErrorCopyCouldNotRun, Reason(ex)));
            StatusMessage = $"Folder import failed: {Reason(ex)}";
        }
        finally
        {
            folderCopyStop.Dispose();
            folderCopyStop = null;
            isFolderCopyStopping = false;
            FolderImportRemainingText = "";
            RaiseFolderImportState();
        }
    }

    /// <summary>Any thread: a file the copy is done with, for the size left (each file once).</summary>
    private void NoteFolderCopyDone(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        lock (folderCopyDoneFiles)
        {
            if (!folderCopyDoneFiles.Add(path))
            {
                return;
            }
        }

        try
        {
            Interlocked.Add(ref folderCopyDoneBytes, new FileInfo(path).Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The file went: its size is not known, the estimate is a little high.
        }
    }

    private void ApplyFolderCopyProgress(FolderImportProgress progress)
    {
        FolderImportRibbon.Apply();
        IsFolderImportProgressIndeterminate = false;
        FolderImportProgressValue = progress.Total == 0 ? 0 : progress.Processed / (double)progress.Total;
        var doneBytes = Interlocked.Read(ref folderCopyDoneBytes);
        FolderImportRemainingText = folderCopyRemaining?.Describe(progress.Total - progress.Processed, Math.Max(0, importFolderPreviewBytes - doneBytes), doneBytes, progress.Processed) ?? "";
        if (isFolderCopyStopping)
        {
            return;
        }

        var text = PearlText.Format(Strings.FolderImport_Copying, progress.Processed, progress.Total);
        if (progress.SkippedDuplicates > 0)
        {
            text += " · " + PearlText.Plural(Strings.FolderImport_DuplicatesSkipped, progress.SkippedDuplicates);
        }

        FolderImportProgressTitle = text;
    }

    private void ShowFolderCopyResult(FolderImportExecutionResult result)
    {
        var parts = new List<string> { PearlText.Format(Strings.FolderImport_PartCopied, result.ImportedCount) };
        if (result.SkippedDuplicates > 0 || result.SkipExactDuplicates)
        {
            parts.Add(PearlText.Format(Strings.FolderImport_PartAlreadySkipped, result.SkippedDuplicates));
        }

        if (result.Stopped)
        {
            parts.Insert(0, Strings.FolderImport_PartStopped);
            parts.Add(PearlText.Format(Strings.FolderImport_PartLeft, result.NotStartedCount));
        }
        else
        {
            parts.Add(PearlText.Format(Strings.FolderImport_PartFailed, result.FailedCount));
        }

        FolderImportResultText = string.Join(" · ", parts);
        IsFolderImportResultPartial = result.Stopped || result.FailedCount > 0;
        folderImportLeftCount = result.NotStartedCount;
        FolderImportOutcome = result switch
        {
            { Stopped: true } => ImportOutcome.Stopped,
            { ImportedCount: 0, SkippedDuplicates: 0, FailedCount: > 0 } => ImportOutcome.NothingCopied,
            { FailedCount: > 0 } => ImportOutcome.WithProblems,
            { ImportedCount: 0, SkippedDuplicates: > 0 } => ImportOutcome.AlreadyInLibrary,
            _ => ImportOutcome.Copied
        };
        OnPropertyChanged(nameof(FolderImportDoneNextText));
        // A stop says what was copied and what is left, never "finished" (I4); failures are in the title (I10).
        FolderImportResultTitle = FolderImportOutcome switch
        {
            ImportOutcome.Stopped => PearlText.Format(Strings.FolderImport_TitleCopyStopped, result.ImportedCount, result.NotStartedCount),
            ImportOutcome.NothingCopied => Strings.FolderImport_TitleNothingCopied,
            ImportOutcome.WithProblems => PearlText.Format(Strings.FolderImport_TitleWithProblems, result.ImportedCount, result.FailedCount),
            ImportOutcome.AlreadyInLibrary => Strings.FolderImport_TitleAlreadyInLibrary,
            _ => Media(result.ImportedCount, Strings.FolderImport_TitlePhotosCopied, Strings.FolderImport_TitleItemsCopied)
        };
        FolderImportResultSubtitle = FolderImportOutcome switch
        {
            ImportOutcome.Stopped => PearlText.Format(Strings.FolderImport_SubtitleStopped, FolderImportRunningShortName),
            ImportOutcome.WithProblems or ImportOutcome.NothingCopied => PearlText.Format(Strings.FolderImport_SubtitleProblems, FolderImportRunningShortName),
            _ => PearlText.Format(Strings.FolderImport_SubtitleCopied, FolderImportRunningShortName)
        };
        ShowFolderImportFailures(result.Errors);
        // One word for each (I17): Copied, Already in library, Left, Couldn't copy.
        FolderImportStats.Clear();
        FolderImportStats.Add(new ImportResultStat($"{PearlFormat.Number(result.ImportedCount)}", Strings.FolderImport_StatCopied));
        if (result.SkipExactDuplicates || result.SkippedDuplicates > 0)
        {
            FolderImportStats.Add(new ImportResultStat($"{PearlFormat.Number(result.SkippedDuplicates)}", Strings.FolderImport_StatAlreadyInLibrary));
        }

        if (result.Stopped)
        {
            FolderImportStats.Add(new ImportResultStat($"{PearlFormat.Number(result.NotStartedCount)}", Strings.FolderImport_StatLeft));
        }

        if (result.FailedCount > 0)
        {
            FolderImportStats.Add(new ImportResultStat($"{PearlFormat.Number(result.FailedCount)}", Strings.FolderImport_StatCouldNotCopy, IsWarning: true, HasDetails: true));
        }

        ShowResultFiles(result.ImportedCount);
        FolderImportState = FolderImportState.Done;
        NoteFolderAddedForBackupReminder(result.ImportedCount);
    }

    private void ShowFolderImportFailures(IReadOnlyList<ImportExecutionError> errors)
    {
        FolderImportFailureDetails.Clear();
        IsFolderImportDetailsOpen = false;
        foreach (var error in errors)
        {
            FolderImportFailureDetails.Add($"{Path.GetFileName(error.SourcePath ?? error.ItemId)}: {DescribeImportFailure(error.ErrorCode, error.Message)}");
        }

        FolderImportFailureText = errors.Count == 0 ? "" : PearlText.Plural(Strings.FolderImport_FilesNotCopied, errors.Count);
    }

    /// <summary>Why a file was not copied, in plain words (the pipeline's error codes).</summary>
    internal static string DescribeImportFailure(string? code, string? message)
    {
        if (message?.Contains("not enough space", StringComparison.OrdinalIgnoreCase) == true
            || message?.Contains("disk is full", StringComparison.OrdinalIgnoreCase) == true)
        {
            return Strings.FolderImport_ReasonDiskFull;
        }

        return code switch
        {
            "SOURCE_NOT_FOUND" => Strings.FolderImport_ReasonSourceGone,
            "STAGING_COPY_FAILED" => Strings.FolderImport_ReasonUnreadable,
            "STAGING_VERIFY_FAILED" => Strings.FolderImport_ReasonVerifyFailed,
            "HASH_FAILED" or "DUPLICATE_LOOKUP_FAILED" => Strings.FolderImport_ReasonDuplicateCheck,
            "FINAL_MOVE_FAILED" or "DATABASE_WRITE_FAILED" => Strings.FolderImport_ReasonSaveFailed,
            _ => Strings.FolderImport_ReasonOther
        };
    }

    /// <summary>Add: the page shows the folder being added (counts from the folder scan, a few times a second).</summary>
    private Action<LibraryRootReconcileProgress> BeginFolderAddOnPage(string folderPath)
    {
        folderImportRunningMethod = FolderImportMethod.AddInPlace;
        folderImportRunningName = FolderName(folderPath);
        OnPropertyChanged(nameof(FolderImportRunningName));
        var total = string.Equals(importFolderPreviewPath, Path.GetFullPath(folderPath), StringComparison.OrdinalIgnoreCase)
            ? ImportFolderPreviewTotalFiles
            : 0;
        FolderImportRibbon.Clear();
        ClearResultFiles();
        FolderImportProgressValue = 0;
        IsFolderImportProgressIndeterminate = total == 0;
        FolderImportProgressTitle = PearlText.Format(Strings.FolderImport_Adding, FolderImportRunningShortName);
        FolderImportState = FolderImportState.Working;

        var throttled = new ThrottledProgress<LibraryRootReconcileProgress>(
            progress =>
            {
                if (FolderImportState != FolderImportState.Working)
                {
                    return;
                }

                FolderImportRibbon.Apply();
                var text = total > 0
                    ? PearlText.Format(Strings.FolderImport_AddingChecked, FolderImportRunningShortName, Math.Min(progress.FilesSeen, total), total)
                    : PearlText.Format(Strings.FolderImport_AddingFilesChecked, FolderImportRunningShortName, progress.FilesSeen);
                if (progress.Added > 0)
                {
                    text += " · " + PearlText.Format(Strings.FolderImport_AddingAdded, progress.Added);
                }

                FolderImportProgressTitle = text;
                if (total > 0)
                {
                    FolderImportProgressValue = Math.Min(1, progress.FilesSeen / (double)total);
                }
            },
            FolderImportProgressInterval);
        return progress =>
        {
            FolderImportRibbon.RememberAll(progress.RecentFiles);
            foreach (var file in progress.RecentFiles ?? [])
            {
                RememberResultFile(file);
            }

            throttled.Report(progress);
        };
    }

    /// <param name="added">What came in as the grid counts it (T121): снимки, of them photos and videos.</param>
    private void ShowFolderAddResult(LibraryRootReconcileResult result, FolderAddCounts added)
    {
        var name = FolderImportRunningShortName;
        var already = result.Added == 0 && result.PresentAssets > 0;
        FolderImportResultText = already
            ? PearlText.Plural(Strings.FolderImport_AddResultAlready, result.PresentAssets, name)
            : PearlText.Plural(Strings.FolderImport_AddResultAdded, added.Items, name);
        IsFolderImportResultPartial = false;
        FolderImportOutcome = already ? ImportOutcome.AlreadyInLibrary : ImportOutcome.Copied;
        // "Добавлено 45 120 снимков" beside the check mark: the main number is снимки, as in All photos (T121).
        FolderImportResultTitle = already
            ? PearlText.Format(Strings.FolderImport_TitleFolderAlready, name)
            : PearlText.Plural(Strings.FolderImport_TitleItemsAdded, added.Items);
        FolderImportResultSubtitle = PearlText.Format(Strings.FolderImport_SubtitleAdded, name);
        ShowFolderImportFailures([]);
        FolderImportStats.Clear();
        ShowFolderAddSummary(result, added);

        // The pictures: the files seen while it ran, or else the folder's samples (all of its files are in the library now).
        lock (folderImportResultGate)
        {
            if (folderImportResultPaths.Count == 0)
            {
                folderImportResultPaths.AddRange(FolderImportSamples.Select(sample => sample.Path).Take(16));
            }
        }

        ShowResultFiles(Math.Max(result.Added, result.PresentAssets));
        FolderImportProgressValue = 1;
        FolderImportState = FolderImportState.Done;
        NoteFolderAddedForBackupReminder(added.Items);
    }

    /// <summary>
    /// Add in place, stopped (T55, I8): what was added stays, the folder stays in the library (nothing is undone), and
    /// Continue adds the rest. Pearl's own check of its folders would add the rest later too.
    /// </summary>
    private void ShowFolderAddStopped(int added, int checkedFiles)
    {
        var name = FolderImportRunningShortName;
        var total = string.Equals(importFolderPreviewPath, ImportSourcePath.Length > 0 ? Path.GetFullPath(ImportSourcePath) : "", StringComparison.OrdinalIgnoreCase)
            ? ImportFolderPreviewTotalFiles
            : 0;
        folderImportLeftCount = total > checkedFiles ? total - checkedFiles : 0;
        IsFolderImportResultPartial = true;
        FolderImportOutcome = ImportOutcome.Stopped;
        OnPropertyChanged(nameof(FolderImportDoneNextText));
        FolderImportResultText = PearlText.Format(Strings.FolderImport_AddStoppedFrom, added, name);
        FolderImportResultTitle = added == 0
            ? Strings.FolderImport_AddStoppedNothing
            : folderImportLeftCount > 0
                ? PearlText.Format(Strings.FolderImport_AddStoppedLeft, added, folderImportLeftCount)
                : PearlText.Format(Strings.FolderImport_AddStopped, added);
        // Stopped before the first file: the folder may not have joined the library; nothing is claimed that isn't so.
        FolderImportResultSubtitle = added == 0
            ? Strings.FolderImport_AddStoppedNothingSubtitle
            : PearlText.Format(Strings.FolderImport_AddStoppedSubtitle, name);
        ShowFolderImportFailures([]);
        FolderImportStats.Clear();
        FolderImportStats.Add(new ImportResultStat($"{PearlFormat.Number(added)}", Strings.FolderImport_StatAdded));
        if (folderImportLeftCount > 0)
        {
            FolderImportStats.Add(new ImportResultStat($"{PearlFormat.Number(folderImportLeftCount)}", Strings.FolderImport_StatLeft));
        }

        ShowResultFiles(added);
        FolderImportState = FolderImportState.Done;
    }

    /// <summary>Design capture only: the scanning state with a running count (a real scan of a small folder is too quick to see).</summary>
    internal void ShowFolderImportScanningForCapture(int filesFound)
    {
        IsFolderImportProgressIndeterminate = true;
        FolderImportProgressTitle = PearlText.Plural(Strings.FolderImport_LookingCount, filesFound);
        FolderImportState = FolderImportState.Scanning;
    }

    /// <summary>Design capture only: the working state of an add or a copy, part way through.</summary>
    internal void ShowFolderImportWorkingForCapture(FolderImportMethod method, int processed, int total, int duplicates, IReadOnlyList<string> recentFiles)
    {
        folderImportRunningMethod = method;
        folderImportRunningName = FolderName(ImportSourcePath);
        OnPropertyChanged(nameof(FolderImportRunningName));
        IsFolderImportProgressIndeterminate = false;
        FolderImportProgressValue = total == 0 ? 0 : processed / (double)total;
        FolderImportProgressTitle = method == FolderImportMethod.Copy
            ? PearlText.Format(Strings.FolderImport_Copying, processed, total) + (duplicates > 0 ? " · " + PearlText.Plural(Strings.FolderImport_DuplicatesSkipped, duplicates) : "")
            : PearlText.Format(Strings.FolderImport_AddingChecked, FolderImportRunningShortName, processed, total);
        // As a running copy says it after a while (T55): what is left, its size, the time once the pace is steady.
        FolderImportRemainingText = method == FolderImportMethod.Copy
            ? $"{total - processed:N0} left · {DesktopMetadataFormatter.FormatFileSize((total - processed) * 2_400_000L)} · {ImportRemaining.DescribeTime(TimeSpan.FromSeconds((total - processed) * 0.3))}"
            : "";
        // Stop can be pressed in both (T55, I8).
        folderAddStop ??= method == FolderImportMethod.AddInPlace ? new CancellationTokenSource() : null;
        FolderImportRibbon.Clear();
        foreach (var file in recentFiles)
        {
            // As a running import would: a file or two at a time.
            FolderImportRibbon.Remember(file);
            FolderImportRibbon.Apply();
        }

        FolderImportState = FolderImportState.Working;
    }

    /// <summary>Design capture only: leaves a captured working state (back to the scanned folder).</summary>
    internal void EndFolderImportCaptureState()
    {
        FolderImportRibbon.Clear();
        FolderImportRemainingText = "";
        folderAddStop?.Dispose();
        folderAddStop = null;
        FolderImportState = FolderImportState.Ready;
    }

    private void RaiseFolderImportState()
    {
        foreach (var name in new[]
                 {
                     nameof(IsFolderImportEmpty), nameof(IsFolderImportScanning), nameof(IsFolderImportReady),
                     nameof(IsFolderImportWorking), nameof(IsFolderImportDone), nameof(IsFolderImportError),
                     nameof(IsFolderImportSourceVisible), nameof(CanChangeImportFolder), nameof(IsFolderImportBarVisible),
                     nameof(IsAddInPlaceMethod), nameof(IsCopyMethod), nameof(FolderImportSourceName), nameof(FolderImportCountsText),
                     nameof(FolderImportSourcePathShort), nameof(FolderImportMethodSummary),
                     nameof(FolderImportCopyCardText), nameof(FolderImportBarText), nameof(FolderImportPrimaryText),
                     nameof(HasFolderImportPrimary), nameof(FolderImportSecondaryText), nameof(FolderImportSecondaryHint),
                     nameof(HasFolderImportSecondary), nameof(FolderImportDoneNextText)
                 })
        {
            OnPropertyChanged(name);
        }

        folderImportPrimaryCommand?.RaiseCanExecuteChanged();
        folderImportSecondaryCommand?.RaiseCanExecuteChanged();
        folderImportDoneNextCommand?.RaiseCanExecuteChanged();
    }
}
