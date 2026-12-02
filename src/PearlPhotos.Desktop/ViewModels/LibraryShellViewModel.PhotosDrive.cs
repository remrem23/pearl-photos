using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T174 (the owner, Beta 8): the sidebar card's "Free … on X:" is about the drive new photos go to: the folder imports
/// go to (the one marked "Used for imports"), else the library's first folder. It used to be the drive of Pearl's own
/// data (the catalog and previews: G: for the owner, whose photos are on D:), read once at start. Now it is read again
/// when the window comes back, after an import, a folder removed, Trash emptied, and once a minute; always off the UI
/// thread (a sleeping hard disk can take seconds to answer). Pearl's data drive stays in Settings → Storage.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>The folder new photos go to (its drive is the card's), as last read from the library's folders.</summary>
    private string? photosDriveFolder;

    private int photosDriveVersion;
    private long photosDriveReadAt = long.MinValue;
    private string libraryStorageUsageTip = "";

    /// <summary>Reads a drive's free and total bytes; null when it is not ready. Tests give their own.</summary>
    internal Func<string, (long Free, long Total)?> ReadDriveSpace { get; set; } = ReadDriveInfo;

    /// <summary>The card's tooltip while it shows the free space: which drive this is.</summary>
    public string LibraryStorageUsageTip
    {
        get => libraryStorageUsageTip;
        private set => SetProperty(ref libraryStorageUsageTip, value);
    }

    /// <summary>The drive's root the card speaks of now ("D:\"), or null (tests).</summary>
    internal string? PhotosDriveRoot { get; private set; }

    /// <summary>The import folder, else the library's first folder (Pearl Originals is inside the library).</summary>
    internal static string? PhotosFolderOf(IEnumerable<LibraryFolder> folders, string libraryRoot)
    {
        var active = folders.Where(folder => folder.IsActive).ToList();
        var folder = active.FirstOrDefault(candidate => candidate.IsDefaultImportDestination) ?? active.FirstOrDefault();
        return folder is null ? null : new LibraryFolderRowViewModel(folder, libraryRoot).AbsoluteRootPath;
    }

    /// <summary>
    /// The window came back (shown, activated) or the minute passed: the free space is read again, at most every 10 s
    /// for the window's comings and goings.
    /// </summary>
    public void RequestPhotosDriveRefresh(bool soon = false)
    {
        if (soon && Environment.TickCount64 - photosDriveReadAt < 10_000)
        {
            return;
        }

        ObserveBackgroundFault(RefreshPhotosDriveAsync());
    }

    /// <summary>Reads the free space of the photos' drive off the UI thread and shows it on the card.</summary>
    internal async Task RefreshPhotosDriveAsync()
    {
        var version = ++photosDriveVersion;
        photosDriveReadAt = Environment.TickCount64;
        if (currentPaths is null)
        {
            ShowPhotosDrive(null, null);
            return;
        }

        string? root = null;
        try
        {
            root = photosDriveFolder is { Length: > 0 } folder ? Path.GetPathRoot(Path.GetFullPath(folder)) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        (long Free, long Total)? space = null;
        if (!string.IsNullOrWhiteSpace(root))
        {
            var read = ReadDriveSpace;
            try
            {
                space = await Task.Run(() => read(root)).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // The free space is informational: the card keeps the library's size then.
            }
        }

        if (version == photosDriveVersion)
        {
            ShowPhotosDrive(root, space);
        }
    }

    private void ShowPhotosDrive(string? root, (long Free, long Total)? space)
    {
        // The card says what the drive has left and its bar is how full the drive is (T51).
        PhotosDriveRoot = space is null ? null : root;
        if (currentPaths is null)
        {
            LibraryDriveUsedFraction = 0;
            LibraryStorageUsageTip = "";
            LibraryStorageUsageText = Strings.Library_NoLibraryYet;
            return;
        }

        if (space is not { Total: > 0 } drive || root is null)
        {
            LibraryDriveUsedFraction = 0;
            LibraryStorageUsageTip = "";
            LibraryStorageUsageText = PearlText.Format(Strings.Library_SizeInLibrary, DashboardLibrarySize);
            return;
        }

        LibraryStorageUsageText = FreeOnDriveLine(drive.Free, root.TrimEnd('\\'));
        LibraryStorageUsageTip = Strings.Library_PhotosDriveTip;
        LibraryDriveUsedFraction = Math.Clamp((drive.Total - drive.Free) / (double)drive.Total, 0, 1);
    }

    /// <summary>
    /// T196: the card's "Свободно 357 ГБ на G:" on one line: the size whole from 100 up (it fits the card in both
    /// languages, the window low or not). When it cannot fit (a network folder, "\\NAS\Фото"), it parts only where the
    /// sense does: "Свободно 357 ГБ" / "на \\NAS\Фото"; the size and the drive with its word never part.
    /// </summary>
    internal static string FreeOnDriveLine(long free, string drive)
    {
        const char place = '\u0001';
        var line = PearlText.Format(Strings.Library_FreeOnDrive, PearlFormat.ShortSize(free), place.ToString());
        var at = line.IndexOf(place, StringComparison.Ordinal);
        if (at > 0 && line[at - 1] == ' ')
        {
            line = string.Concat(line.AsSpan(0, at - 1), "\u00A0", line.AsSpan(at));
        }

        return line.Replace(place.ToString(), drive, StringComparison.Ordinal);
    }

    private static (long Free, long Total)? ReadDriveInfo(string root)
    {
        var drive = new DriveInfo(root);
        return drive is { IsReady: true, TotalSize: > 0 } ? (drive.AvailableFreeSpace, drive.TotalSize) : null;
    }
}
