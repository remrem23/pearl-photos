using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>How a place's state looks (the chip's colours).</summary>
public enum BackupPlaceTone
{
    Ok,
    Running,
    Warning,
    Problem,
    Off
}

/// <summary>
/// One place for copies on Settings → Backups (T114, the approved mock): its name and folder, its state in words
/// (All copied / Copying N of M, how much, about how long when the pace is known / The drive is not connected — N files
/// wait, the last full copy / Low space / Stopped, with the reason / Off), free space, Show in Explorer, Pause or Resume,
/// and Turn off / Forget in its ⋯ menu.
/// </summary>
public sealed class BackupPlaceViewModel : ObservableObject
{
    /// <summary>The time left is said only after the copying has gone on this long (a measured pace, not a guess).</summary>
    public static readonly TimeSpan PaceKnownAfter = TimeSpan.FromSeconds(20);

    private readonly LibraryShellViewModel shell;
    private PhotoBackupStatus status;
    private PhotoBackupAmount copies = PhotoBackupAmount.None;
    private (DateTimeOffset At, long Bytes)? paceStart;
    private TimeSpan? remaining;
    private bool isMenuOpen;

    public BackupPlaceViewModel(LibraryShellViewModel shell, PhotoBackupStatus status)
    {
        this.shell = shell;
        this.status = status;
        ShowInExplorerCommand = new RelayCommand(_ => shell.ShowBackupPlaceInExplorer(this), () => IsThere);
        PauseCommand = new RelayCommand(_ => shell.IsBackgroundWorkPaused = true);
        ResumeCommand = new RelayCommand(_ => shell.IsBackgroundWorkPaused = false);
        OpenMenuCommand = new RelayCommand(_ => IsMenuOpen = true);
        TurnOffCommand = new RelayCommand(_ => Run(shell.TurnBackupPlaceAsync(this, false)));
        TurnOnCommand = new RelayCommand(_ => Run(shell.TurnBackupPlaceAsync(this, true)));
        ForgetCommand = new RelayCommand(_ => Run(shell.ForgetBackupPlaceAsync(this)));
    }

    public string Id => status.Destination.Id;

    public PhotoBackupStatus Status => status;

    public PhotoBackupDestination Destination => status.Destination;

    /// <summary>"Drive E:", "Drive «Seagate» (F:)", "Network folder".</summary>
    public string Name => NameOf(Destination);

    /// <summary>In a sentence: "on drive E:", "on drive “Seagate”", "in the network folder".</summary>
    public string OnName => OnNameOf(Destination);

    /// <summary>For the line at the bottom left and the tray: "E:", "Seagate", "\\NAS\Photos".</summary>
    public string ShortName => ShortNameOf(Destination);

    public string Path => Destination.RootPath;

    /// <summary>A long path shortened in the middle (the whole one is the tooltip).</summary>
    public string ShortPath => TextFit.ShortenPath(Destination.RootPath, 72);

    public bool IsNetwork => IsNetworkPath(Destination.RootPath);

    public bool IsEnabled => Destination.IsEnabled;

    /// <summary>The folder is reachable now (the drive plugged in, the network folder there).</summary>
    public bool IsThere => status.State != PhotoBackupState.Waiting && Directory.Exists(Destination.RootPath);

    /// <summary>Copying waits because background work is paused (the tray, the panel, the button here).</summary>
    public bool IsHeld => shell.IsBackgroundWorkPaused && IsEnabled && status.State is PhotoBackupState.Copying or PhotoBackupState.Unknown;

    public bool IsCopying => IsEnabled && status.State == PhotoBackupState.Copying && !IsHeld;

    /// <summary>Pause shows while it copies; Resume while it waits for the pause.</summary>
    public bool CanPause => IsCopying;

    public bool CanResume => IsHeld;

    /// <summary>A whole copy is (or was) here: it counts in "Your photos are in N copies".</summary>
    public bool HoldsFullCopy => IsEnabled && Destination.LastFullMatchAtUtc is not null;

    /// <summary>All copied or copying: the place is in order.</summary>
    public bool IsInOrder => IsEnabled && status.State is PhotoBackupState.AllCopied or PhotoBackupState.Copying;

    public bool NeedsLook => IsEnabled && status.State is PhotoBackupState.Waiting or PhotoBackupState.LowSpace or PhotoBackupState.Error;

    public BackupPlaceTone Tone => !IsEnabled ? BackupPlaceTone.Off
        : IsHeld ? BackupPlaceTone.Warning
        : status.State switch
        {
            PhotoBackupState.AllCopied => BackupPlaceTone.Ok,
            PhotoBackupState.Copying => BackupPlaceTone.Running,
            PhotoBackupState.Waiting or PhotoBackupState.LowSpace => BackupPlaceTone.Warning,
            PhotoBackupState.Error => BackupPlaceTone.Problem,
            _ => BackupPlaceTone.Off
        };

    public bool IsToneOk => Tone == BackupPlaceTone.Ok;

    public bool IsToneRunning => Tone == BackupPlaceTone.Running;

    public bool IsToneWarning => Tone == BackupPlaceTone.Warning;

    public bool IsToneProblem => Tone == BackupPlaceTone.Problem;

    public bool IsToneOff => Tone == BackupPlaceTone.Off;

    /// <summary>The chip: All copied, Copying, Paused, The drive is not connected, Low space, Copying stopped, Off.</summary>
    public string StateText => !IsEnabled ? Strings.BackupsScreen_StateOff
        : IsHeld ? Strings.BackupsScreen_StatePaused
        : status.State switch
        {
            PhotoBackupState.AllCopied => Strings.BackupsScreen_StateAllCopied,
            PhotoBackupState.Copying => Strings.BackupsScreen_StateCopying,
            PhotoBackupState.Waiting => IsNetwork ? Strings.BackupsScreen_StateFolderAway : Strings.BackupsScreen_StateDriveAway,
            PhotoBackupState.LowSpace => Strings.BackupsScreen_StateLowSpace,
            PhotoBackupState.Error => Strings.BackupsScreen_StateStopped,
            _ => Strings.BackupsScreen_StateNotChecked
        };

    /// <summary>The line under the name: what is there, how far the copying is, or what is wrong and what Pearl does.</summary>
    public string DetailText
    {
        get
        {
            if (!IsEnabled)
            {
                return Strings.BackupsScreen_DetailOff;
            }

            var free = status.FreeBytes is { } bytes ? PearlText.Format(Strings.BackupsScreen_FreeOnDrive, DesktopMetadataFormatter.FormatFileSize(bytes)) : "";
            switch (status.State)
            {
                case PhotoBackupState.AllCopied:
                {
                    var parts = new List<string>
                    {
                        PearlText.Plural(Strings.BackupsScreen_FilesCount, copies.Files),
                        DesktopMetadataFormatter.FormatFileSize(copies.Bytes)
                    };
                    if (Destination.LastFullMatchAtUtc is { } at)
                    {
                        parts.Add(PearlText.Format(Strings.BackupsScreen_CheckedAt, DesktopMetadataFormatter.FormatDateInSentence(at, DateTimeOffset.Now)));
                    }

                    if (free.Length > 0)
                    {
                        parts.Add(free);
                    }

                    return string.Join(" · ", parts);
                }

                case PhotoBackupState.Copying:
                {
                    var parts = new List<string>
                    {
                        PearlText.Format(Strings.BackupsScreen_CopyingFiles, status.FilesDone, status.FilesToCopy),
                        PearlText.Format(Strings.BackupsScreen_CopyingBytes, DesktopMetadataFormatter.FormatFileSize(status.BytesDone), DesktopMetadataFormatter.FormatFileSize(status.BytesToCopy))
                    };
                    if (!IsHeld && BackgroundActivityRowViewModel.FormatRemaining(remaining) is { Length: > 0 } left)
                    {
                        parts.Add(left);
                    }

                    if (Destination.LastFullMatchAtUtc is null)
                    {
                        parts.Add(Strings.BackupsScreen_FirstCopyInBackground);
                    }

                    return string.Join(" · ", parts);
                }

                case PhotoBackupState.Waiting:
                {
                    var waiting = PearlText.Plural(Strings.BackupsScreen_WaitingFiles, status.FilesWaiting, DesktopMetadataFormatter.FormatFileSize(WaitingBytes));
                    var last = Destination.LastFullMatchAtUtc is { } at
                        ? PearlText.Format(Strings.BackupsScreen_LastFullCopy, DayInSentence(at))
                        : Strings.BackupsScreen_NoFullCopyYet;
                    return $"{waiting} {(IsNetwork ? Strings.BackupsScreen_ConnectFolder : Strings.BackupsScreen_ConnectDrive)} {last}";
                }

                case PhotoBackupState.LowSpace:
                    return PearlText.Format(Strings.BackupsScreen_DetailLowSpace,
                        status.FreeBytes is { } left2 ? DesktopMetadataFormatter.FormatFileSize(left2) : "?",
                        PearlText.Plural(Strings.BackupsScreen_FilesCount, status.FilesWaiting));

                case PhotoBackupState.Error:
                    return PearlText.Format(Strings.BackupsScreen_DetailStopped, ReasonInWords(status.Error));

                default:
                    return free.Length > 0 ? $"{Strings.BackupsScreen_DetailNotChecked} · {free}" : Strings.BackupsScreen_DetailNotChecked;
            }
        }
    }

    /// <summary>The bar while it copies (0..1 of the bytes of this pass).</summary>
    public double Fraction => status.BytesToCopy > 0 ? Math.Clamp(status.BytesDone / (double)status.BytesToCopy, 0, 1)
        : status.FilesToCopy > 0 ? Math.Clamp(status.FilesDone / (double)status.FilesToCopy, 0, 1) : 0;

    public bool ShowsBar => IsEnabled && status.State == PhotoBackupState.Copying;

    /// <summary>
    /// T185: the place is on the photos' own drive (the check made when it was added, the command line's warning): the card
    /// says that a failing drive takes the photos and this copy together.
    /// </summary>
    public bool SharesDriveWithPhotos => status.SharesDriveWithPhotos;

    public long WaitingBytes => Math.Max(0, status.BytesToCopy - status.BytesDone);

    /// <summary>The time left, from the pace measured in this copying (null until it is known).</summary>
    public TimeSpan? Remaining => remaining;

    public bool IsMenuOpen
    {
        get => isMenuOpen;
        set => SetProperty(ref isMenuOpen, value);
    }

    public ICommand ShowInExplorerCommand { get; }

    public ICommand PauseCommand { get; }

    public ICommand ResumeCommand { get; }

    public ICommand OpenMenuCommand { get; }

    public ICommand TurnOffCommand { get; }

    public ICommand TurnOnCommand { get; }

    public ICommand ForgetCommand { get; }

    internal void Update(PhotoBackupStatus next, PhotoBackupAmount? held, DateTimeOffset now)
    {
        if (next.State == PhotoBackupState.Copying && !shell.IsBackgroundWorkPaused)
        {
            // The pace of this copying: from the first report of it; a new pass (fewer bytes done) starts it again.
            if (paceStart is not { } start || next.BytesDone < start.Bytes || status.State != PhotoBackupState.Copying)
            {
                paceStart = (now, next.BytesDone);
                remaining = null;
            }
            else if (now - start.At >= PaceKnownAfter && next.BytesDone > start.Bytes)
            {
                var perSecond = (next.BytesDone - start.Bytes) / (now - start.At).TotalSeconds;
                remaining = TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, next.BytesToCopy - next.BytesDone) / perSecond));
            }
        }
        else
        {
            paceStart = null;
            remaining = null;
        }

        status = next;
        if (held is { } amount)
        {
            copies = amount;
        }

        RaiseAll();
    }

    internal void RaiseAll()
    {
        foreach (var name in new[]
                 {
                     nameof(Status), nameof(Destination), nameof(Name), nameof(OnName), nameof(ShortName), nameof(Path), nameof(ShortPath), nameof(IsEnabled), nameof(IsThere), nameof(IsHeld),
                     nameof(IsCopying), nameof(CanPause), nameof(CanResume), nameof(HoldsFullCopy), nameof(IsInOrder), nameof(NeedsLook), nameof(Tone),
                     nameof(IsToneOk), nameof(IsToneRunning), nameof(IsToneWarning), nameof(IsToneProblem), nameof(IsToneOff), nameof(StateText),
                     nameof(DetailText), nameof(Fraction), nameof(ShowsBar), nameof(WaitingBytes), nameof(Remaining), nameof(SharesDriveWithPhotos)
                 })
        {
            OnPropertyChanged(name);
        }

        (ShowInExplorerCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>"Drive E:", "Drive «Seagate» (F:)", "Network folder".</summary>
    public static string NameOf(PhotoBackupDestination destination)
    {
        if (IsNetworkPath(destination.RootPath))
        {
            return Strings.BackupsScreen_NetworkFolder;
        }

        var drive = System.IO.Path.GetPathRoot(destination.RootPath)?.TrimEnd('\\') ?? "";
        var label = LabelOf(destination);
        return label is null ? PearlText.Format(Strings.BackupsScreen_DriveName, drive) : PearlText.Format(Strings.BackupsScreen_DriveNameLabeled, label, drive);
    }

    /// <summary>"on drive E:" / "на диске E:", "на диске «Seagate»", "в сетевой папке".</summary>
    public static string OnNameOf(PhotoBackupDestination destination)
    {
        if (IsNetworkPath(destination.RootPath))
        {
            return Strings.BackupsScreen_OnNetwork;
        }

        var label = LabelOf(destination);
        return label is null
            ? PearlText.Format(Strings.BackupsScreen_OnDrive, System.IO.Path.GetPathRoot(destination.RootPath)?.TrimEnd('\\') ?? destination.RootPath)
            : PearlText.Format(Strings.BackupsScreen_OnDriveLabeled, label);
    }

    /// <summary>"E:", "Seagate", or the network folder's share.</summary>
    public static string ShortNameOf(PhotoBackupDestination destination)
    {
        if (IsNetworkPath(destination.RootPath))
        {
            return System.IO.Path.GetPathRoot(destination.RootPath)?.TrimEnd('\\') ?? destination.RootPath;
        }

        return LabelOf(destination) ?? System.IO.Path.GetPathRoot(destination.RootPath)?.TrimEnd('\\') ?? destination.RootPath;
    }

    /// <summary>"today", "yesterday" (in a sentence), or "3 November 2026".</summary>
    private static string DayInSentence(DateTimeOffset at)
    {
        var day = DesktopMetadataFormatter.FormatDayWords(at, DateTimeOffset.Now);
        return day == Strings.Format_Today || day == Strings.Format_Yesterday ? char.ToLower(day[0], PearlLanguage.Current) + day[1..] : day;
    }

    internal static bool IsNetworkPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>The drive's own name when it has one ("Seagate" of "Seagate (F:)").</summary>
    private static string? LabelOf(PhotoBackupDestination destination)
    {
        var label = destination.VolumeLabel;
        if (string.IsNullOrWhiteSpace(label))
        {
            return null;
        }

        var open = label.LastIndexOf(" (", StringComparison.Ordinal);
        return open > 0 && label.EndsWith(')') ? label[..open] : null;
    }

    /// <summary>
    /// The reason copying stopped, in plain words where Pearl knows it (no access, the drive is write-protected, the name
    /// is too long), else Windows' own words; never "see the log".
    /// </summary>
    internal static string ReasonInWords(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return Strings.BackupsScreen_ReasonUnknown;
        }

        var text = error.Trim();
        if (text.Contains("denied", StringComparison.OrdinalIgnoreCase) || text.Contains("отказано", StringComparison.OrdinalIgnoreCase))
        {
            return Strings.BackupsScreen_ReasonNoAccess;
        }

        if (text.Contains("write-protected", StringComparison.OrdinalIgnoreCase) || text.Contains("защищ", StringComparison.OrdinalIgnoreCase))
        {
            return Strings.BackupsScreen_ReasonWriteProtected;
        }

        if (text.Contains("too long", StringComparison.OrdinalIgnoreCase) || text.Contains("слишком длин", StringComparison.OrdinalIgnoreCase))
        {
            return Strings.BackupsScreen_ReasonTooLong;
        }

        if (text.Contains("did not match", StringComparison.OrdinalIgnoreCase))
        {
            return Strings.BackupsScreen_ReasonMismatch;
        }

        return text.TrimEnd('.');
    }

    private static void Run(Task task) => _ = task.ContinueWith(t => PearlLog.Warning("backup", "A backup place action failed.", t.Exception), TaskContinuationOptions.OnlyOnFaulted);
}
