using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// "Add a place…" (T114, the approved mock): three steps in one window. 1, the folder. 2, Pearl checks it and says what
/// it will copy, how much is free there, that space will not be enough (before anything starts), that the photos' own
/// drive does not protect them (allowed anyway), or why the folder can't take copies, in words. 3, Start copying: the
/// window closes and the place shows in the list with its progress.
/// </summary>
public sealed class AddBackupPlaceViewModel : ObservableObject
{
    private readonly Func<string, Task<PhotoBackupPlaceCheck>> check;
    private readonly Func<string, (long Free, long Total)?> diskSpace;
    private readonly Func<string, Task<string?>> start;
    private readonly Func<string?> pickFolder;
    private readonly PhotoBackupAmount library;
    private string path = "";
    private PhotoBackupPlaceCheck? result;
    private (long Free, long Total)? space;
    private bool isChecking;
    private bool isStarting;
    private string? startProblem;
    private int checkVersion;

    /// <param name="check">What the folder is for copies (the engine's check).</param>
    /// <param name="diskSpace">Free space on the folder's drive.</param>
    /// <param name="start">Adds the place and starts copying; the reason in words when it can't (null: started).</param>
    /// <param name="pickFolder">The folder picker (null: nothing chosen).</param>
    /// <param name="library">What the library's photos and videos come to.</param>
    public AddBackupPlaceViewModel(
        Func<string, Task<PhotoBackupPlaceCheck>> check,
        Func<string, (long Free, long Total)?> diskSpace,
        Func<string, Task<string?>> start,
        Func<string?> pickFolder,
        PhotoBackupAmount library)
    {
        this.check = check;
        this.diskSpace = diskSpace;
        this.start = start;
        this.pickFolder = pickFolder;
        this.library = library;
        ChooseFolderCommand = new RelayCommand(_ => ChooseFolder(), () => !isStarting);
        StartCommand = new AsyncRelayCommand(StartAsync, () => CanStart);
    }

    /// <summary>The window closes (the place was added and copying started).</summary>
    public event EventHandler? Started;

    public string Title => Strings.BackupsScreen_AddTitle;

    /// <summary>Step 1: the folder (typed or chosen).</summary>
    public string Path
    {
        get => path;
        set
        {
            if (SetProperty(ref path, value ?? ""))
            {
                startProblem = null;
                _ = CheckAsync();
            }
        }
    }

    public bool IsChecking
    {
        get => isChecking;
        private set
        {
            if (SetProperty(ref isChecking, value))
            {
                RaiseCheck();
            }
        }
    }

    /// <summary>Step 2 is filled: Pearl has looked at the folder.</summary>
    public bool HasCheck => result is not null && !IsChecking;

    public bool IsRefused => HasCheck && result!.IsRefused;

    /// <summary>Why the folder can't take copies, in words (never "see the log").</summary>
    public string RefusalText => IsRefused ? result!.Problem ?? "" : "";

    /// <summary>"48 189 files, 443 GB" (the whole library: what the first copy copies).</summary>
    public string WillCopyText => PearlText.Format(Strings.BackupsScreen_AddWillCopyValue,
        PearlText.Plural(Strings.BackupsScreen_FilesCount, library.Files), DesktopMetadataFormatter.FormatFileSize(library.Bytes));

    /// <summary>The folder holds this library's copy already: only what is new is copied.</summary>
    public bool IsThisLibrarysCopy => HasCheck && result!.Kind == PhotoBackupPlaceKind.ThisLibrarysCopy;

    public string FreeText => space is { } known
        ? PearlText.Format(Strings.BackupsScreen_AddFreeValue, DriveOf(result?.Path ?? path), DesktopMetadataFormatter.FormatFileSize(known.Free))
        : "";

    public bool HasFreeText => HasCheck && !IsRefused && FreeText.Length > 0;

    /// <summary>Not enough room for the whole first copy (said before it starts; Pearl stops before filling the drive).</summary>
    public bool IsShortOfSpace => HasCheck && !IsRefused && !IsThisLibrarysCopy && space is { } known
                                  && known.Free - library.Bytes < PhotoBackupPass.ReserveFor(known.Total);

    public string ShortOfSpaceText => space is { } known
        ? PearlText.Format(Strings.BackupsScreen_AddShortOfSpace,
            DesktopMetadataFormatter.FormatFileSize(library.Bytes + PhotoBackupPass.ReserveFor(known.Total)),
            DesktopMetadataFormatter.FormatFileSize(known.Free))
        : "";

    /// <summary>On the photos' own drive: allowed, with the warning that it does not protect from that drive failing.</summary>
    public bool IsSameDrive => HasCheck && !IsRefused && result!.SharesDriveWithPhotos;

    /// <summary>Another drive: the copy protects the photos if their drive breaks.</summary>
    public bool IsOtherDrive => HasCheck && !IsRefused && !result!.SharesDriveWithPhotos;

    public string? StartProblem
    {
        get => startProblem;
        private set
        {
            startProblem = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasStartProblem));
        }
    }

    public bool HasStartProblem => !string.IsNullOrEmpty(startProblem);

    public bool CanStart => HasCheck && !IsRefused && !isStarting;

    public bool IsStarting => isStarting;

    /// <summary>The path Pearl checked (as the engine wrote it).</summary>
    public string CheckedPath => result?.Path ?? path;

    public ICommand ChooseFolderCommand { get; }

    public ICommand StartCommand { get; }

    /// <summary>Tests: the check of the path now (the window starts it on each change).</summary>
    public Task Checking { get; private set; } = Task.CompletedTask;

    private void ChooseFolder()
    {
        if (pickFolder() is { Length: > 0 } chosen)
        {
            Path = chosen;
        }
    }

    private Task CheckAsync()
    {
        Checking = CheckCoreAsync();
        return Checking;
    }

    private async Task CheckCoreAsync()
    {
        var version = ++checkVersion;
        if (string.IsNullOrWhiteSpace(path))
        {
            result = null;
            space = null;
            RaiseCheck();
            return;
        }

        IsChecking = true;
        try
        {
            var found = await check(path).ConfigureAwait(true);
            var free = found.IsRefused ? null : diskSpace(ExistingAncestor(found.Path));
            if (version != checkVersion)
            {
                return;
            }

            result = found;
            space = free;
        }
        finally
        {
            if (version == checkVersion)
            {
                IsChecking = false;
            }
        }
    }

    internal async Task StartAsync()
    {
        if (!CanStart)
        {
            return;
        }

        isStarting = true;
        RaiseCheck();
        try
        {
            var problem = await start(CheckedPath).ConfigureAwait(true);
            if (problem is null)
            {
                Started?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                StartProblem = problem;
            }
        }
        finally
        {
            isStarting = false;
            RaiseCheck();
        }
    }

    private void RaiseCheck()
    {
        foreach (var name in new[]
                 {
                     nameof(HasCheck), nameof(IsRefused), nameof(RefusalText), nameof(IsThisLibrarysCopy), nameof(FreeText), nameof(HasFreeText),
                     nameof(IsShortOfSpace), nameof(ShortOfSpaceText), nameof(IsSameDrive), nameof(IsOtherDrive), nameof(CanStart), nameof(IsStarting),
                     nameof(CheckedPath), nameof(WillCopyText), nameof(HasStartProblem), nameof(StartProblem)
                 })
        {
            OnPropertyChanged(name);
        }

        (StartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ChooseFolderCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>A new folder doesn't exist yet: its drive's free space is read where the path does exist.</summary>
    private static string ExistingAncestor(string folder)
    {
        var current = folder;
        while (!string.IsNullOrEmpty(current) && !System.IO.Directory.Exists(current))
        {
            current = System.IO.Path.GetDirectoryName(current);
        }

        return string.IsNullOrEmpty(current) ? folder : current;
    }

    private static string DriveOf(string folder)
        => BackupPlaceViewModel.IsNetworkPath(folder)
            ? System.IO.Path.GetPathRoot(folder)?.TrimEnd('\\') ?? folder
            : System.IO.Path.GetPathRoot(folder)?.TrimEnd('\\') ?? folder;
}
