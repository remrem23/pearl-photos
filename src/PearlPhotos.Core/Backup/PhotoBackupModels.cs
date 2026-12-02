namespace PearlPhotos.Core;

/// <summary>A place copies of the photos and videos go (T114): a folder on another drive or a network folder.</summary>
/// <param name="PreviousVersionsName">The folder in it that keeps replaced versions ("Прежние версии"), fixed when made.</param>
/// <param name="LastFullMatchAtUtc">When every file of the library last matched its copy here.</param>
public sealed record PhotoBackupDestination(
    string Id,
    string RootPath,
    string? VolumeLabel,
    bool IsEnabled,
    string PreviousVersionsName,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastFullMatchAtUtc,
    string? LastError,
    DateTimeOffset? LastErrorAtUtc);

/// <summary>Why a folder can or cannot be a place for copies.</summary>
public enum PhotoBackupPlaceKind
{
    /// <summary>A new or empty folder: copies start here.</summary>
    Empty,
    /// <summary>A folder with this library's copies already (its marker file): copies go on here.</summary>
    ThisLibrarysCopy,
    /// <summary>Refused: the folder has other files.</summary>
    NotEmpty,
    /// <summary>Refused: inside the library, or inside a photo folder of the library (or holding one).</summary>
    InsideLibraryOrPhotos,
    /// <summary>Refused: a copy of another Pearl library.</summary>
    OtherLibrarysCopy,
    /// <summary>Refused: already a place of this library.</summary>
    AlreadyAdded,
    /// <summary>Refused: not a usable folder path.</summary>
    Invalid
}

/// <summary>What a chosen folder is for copies, and the warning when it is on the same drive as the photos.</summary>
/// <param name="SharesDriveWithPhotos">Allowed, with a warning: a copy on the photos' own drive does not protect from that drive failing.</param>
public sealed record PhotoBackupPlaceCheck(PhotoBackupPlaceKind Kind, string Path, string? Problem, bool SharesDriveWithPhotos)
{
    public bool IsRefused => Problem is not null;
}

/// <summary>Where a place's copying is, for Settings → Backups and the tray (T114, item 7).</summary>
public enum PhotoBackupState
{
    /// <summary>Not looked at yet in this session.</summary>
    Unknown,
    /// <summary>Every file is copied and matches.</summary>
    AllCopied,
    /// <summary>Copying: <see cref="PhotoBackupStatus.FilesDone"/> of <see cref="PhotoBackupStatus.FilesToCopy"/>.</summary>
    Copying,
    /// <summary>The drive or network folder is not there: <see cref="PhotoBackupStatus.FilesWaiting"/> wait for it.</summary>
    Waiting,
    /// <summary>Too little free space left on the place's drive: copying stopped before filling it.</summary>
    LowSpace,
    /// <summary>Copying stopped on an error (<see cref="PhotoBackupStatus.Error"/>); it is tried again later.</summary>
    Error,
    /// <summary>Turned off in Settings, or background work paused from the tray.</summary>
    Paused
}

/// <summary>One place's state now.</summary>
/// <param name="FilesToCopy">Files new or changed since the last pass (copied in this pass or still to copy).</param>
/// <param name="FilesDone">Of them, copied and checked in this pass.</param>
/// <param name="BytesToCopy">Their size in all.</param>
/// <param name="BytesDone">Copied so far.</param>
/// <param name="FilesWaiting">Files waiting for the place (not there, low space, error).</param>
/// <param name="FilesCopied">Files the place holds a checked copy of.</param>
/// <param name="FilesDeletedInOriginal">Copies whose original is gone (kept until the person removes them, D37).</param>
public sealed record PhotoBackupStatus(
    PhotoBackupDestination Destination,
    PhotoBackupState State,
    int FilesToCopy,
    int FilesDone,
    long BytesToCopy,
    long BytesDone,
    int FilesWaiting,
    int FilesCopied,
    int FilesDeletedInOriginal,
    long? FreeBytes,
    string? Error,
    bool SharesDriveWithPhotos);

/// <summary>A copy whose original was deleted (D37): listed, removed only when the person says so.</summary>
public sealed record PhotoBackupDeletedItem(string SourceKey, string CopyPath, long Size, DateTimeOffset GoneSinceUtc);
