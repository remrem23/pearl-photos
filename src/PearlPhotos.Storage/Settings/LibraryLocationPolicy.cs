using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public enum LibraryLocationKind
{
    /// <summary>The folder already holds a Pearl library: it can be opened.</summary>
    ExistingLibrary,
    /// <summary>An empty folder: a new library can be made in it.</summary>
    EmptyFolder,
    /// <summary>The folder does not exist yet: a new library can be made there.</summary>
    NewFolder,
    /// <summary>Refused: the folder has other files and is not a Pearl library.</summary>
    NotEmpty,
    /// <summary>Refused: the folder is inside another Pearl library.</summary>
    InsideLibrary,
    /// <summary>Refused: the folder is one of the library's photo folders or inside one.</summary>
    InsideLibraryFolder,
    /// <summary>Refused: the path is a file, or not a usable path.</summary>
    Invalid
}

/// <summary>What a chosen folder is, for opening or creating a library there, and why it is refused when it is.</summary>
/// <param name="IsInsideProgramFolder">
/// T117: allowed, with a warning first: an uninstall or an update leaves it, but deleting the program folder by hand
/// would take the catalog along (the photos in the person's folders stay).
/// </param>
public sealed record LibraryLocationCheck(LibraryLocationKind Kind, string Path, string? Problem, bool IsInsideProgramFolder = false)
{
    public bool IsLibrary => Kind == LibraryLocationKind.ExistingLibrary;

    public bool CanCreate => Kind is LibraryLocationKind.EmptyFolder or LibraryLocationKind.NewFolder;

    public bool IsRefused => Problem is not null;
}

/// <summary>
/// Where a library may live (first start, the CLI, Settings → Library). A library is opened from a Pearl library
/// folder, made in an empty or new folder, and never put inside another library or inside a photo folder of the library
/// (Pearl's own files would then show up as photos). Nothing here writes.
/// </summary>
public static class LibraryLocationPolicy
{
    public static string NotEmptyMessage => Strings.Folders_LocationNotEmpty;

    public static string InsideLibraryMessage => Strings.Folders_LocationInsideLibrary;

    /// <summary>The warning before a library goes inside the program folder (T117).</summary>
    public static string InsideProgramFolderMessage => Strings.Folders_LocationInsideProgram;

    /// <summary>
    /// The folder the beta was unzipped to (T10): the folder with <c>RELEASE_MANIFEST.json</c> above the running exe, or
    /// the exe's own folder. A library there would go with it when a new version is unzipped over it. Tests set it.
    /// </summary>
    public static string? ProgramFolder { get; set; } = FindProgramFolder(AppContext.BaseDirectory);

    /// <summary>The library's folder name on a drive (T117): "Pearl Photos Library", "Pearl Photos Library 2"…</summary>
    public const string SuggestedFolderName = "Pearl Photos Library";

    /// <summary>Less free space than this on the library's drive: the first start says so and offers a roomier drive.</summary>
    public const long LowSpaceBytes = 20L * 1024 * 1024 * 1024;

    /// <summary>A drive and its free space (T117).</summary>
    public sealed record DriveSpace(string Root, long FreeBytes, bool IsLocalFixed);

    /// <summary>This computer's drives; tests replace it.</summary>
    public static Func<IReadOnlyList<DriveSpace>> Drives { get; set; } = ReadDrives;

    /// <summary>
    /// Where the first start offers to make a new library (T117, the owner's walkthrough): on the drive Pearl was installed
    /// or unzipped to, at its root (<c>D:\Pearl Photos Library</c>; taken by other files: "… 2"), so a drive chosen for
    /// space in the installer gets the photos' catalog and previews too. Not Pictures on C:.
    /// </summary>
    public static string? SuggestedNewLibraryPath()
        => SuggestedOnDrive(ProgramFolder is { } program ? Path.GetPathRoot(program) : null)
           ?? SuggestedOnDrive(Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)));

    /// <summary>The first name free (or holding a Pearl library already) at the root of <paramref name="driveRoot"/>.</summary>
    public static string? SuggestedOnDrive(string? driveRoot)
    {
        if (string.IsNullOrWhiteSpace(driveRoot))
        {
            return null;
        }

        for (var number = 1; number <= 50; number++)
        {
            var path = Path.Combine(driveRoot, number == 1 ? SuggestedFolderName : $"{SuggestedFolderName} {number}");
            if (Check(path) is { IsRefused: false })
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>The drive <paramref name="path"/> is on, with its free space; null when it is not known.</summary>
    public static DriveSpace? DriveOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return root is null ? null : Drives().FirstOrDefault(drive => string.Equals(drive.Root, root, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>The local, non-removable drive with the most free space.</summary>
    public static DriveSpace? RoomiestDrive() => Drives().Where(drive => drive.IsLocalFixed).MaxBy(drive => drive.FreeBytes);

    private static IReadOnlyList<DriveSpace> ReadDrives()
    {
        var drives = new List<DriveSpace>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                // Network and disc drives can take seconds to answer and are no place for a library's catalog.
                if (drive.DriveType is DriveType.Fixed or DriveType.Removable && drive.IsReady)
                {
                    drives.Add(new DriveSpace(drive.RootDirectory.FullName, drive.AvailableFreeSpace, drive.DriveType == DriveType.Fixed));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A drive that cannot answer is left out.
            }
        }

        return drives;
    }

    public static string? FindProgramFolder(string? baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            return null;
        }

        var exeFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
        var package = Path.GetDirectoryName(exeFolder);
        return package is not null && File.Exists(Path.Combine(package, "RELEASE_MANIFEST.json")) ? package : exeFolder;
    }

    public static LibraryLocationCheck Check(string rootPath, IEnumerable<string>? libraryFolderRoots = null)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return new LibraryLocationCheck(LibraryLocationKind.Invalid, rootPath ?? "", Strings.Folders_LocationChoose);
        }

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new LibraryLocationCheck(LibraryLocationKind.Invalid, rootPath, PearlText.Format(Strings.Folders_LocationNotAPath, rootPath));
        }

        if (File.Exists(full))
        {
            return new LibraryLocationCheck(LibraryLocationKind.Invalid, full, PearlText.Format(Strings.Folders_LocationIsAFile, full));
        }

        // T117: no longer refused, only said before it is used (IsInsideProgramFolder).
        var insideProgram = ProgramFolder is { } program && IsSameOrInside(full, program);
        var check = CheckPlace(full, libraryFolderRoots);
        return check.IsRefused ? check : check with { IsInsideProgramFolder = insideProgram };
    }

    private static LibraryLocationCheck CheckPlace(string full, IEnumerable<string>? libraryFolderRoots)
    {
        foreach (var folderRoot in libraryFolderRoots ?? [])
        {
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderRoot));
            if (IsSameOrInside(full, folder))
            {
                return new LibraryLocationCheck(LibraryLocationKind.InsideLibraryFolder, full,
                    PearlText.Format(Strings.Folders_LocationInsidePhotoFolder, folder));
            }
        }

        for (var parent = Path.GetDirectoryName(full); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
        {
            if (IsPearlLibrary(LibraryPaths.FromRoot(parent)))
            {
                return new LibraryLocationCheck(LibraryLocationKind.InsideLibrary, full, InsideLibraryMessage);
            }
        }

        if (!Directory.Exists(full))
        {
            return new LibraryLocationCheck(LibraryLocationKind.NewFolder, full, null);
        }

        if (IsPearlLibrary(LibraryPaths.FromRoot(full)))
        {
            return new LibraryLocationCheck(LibraryLocationKind.ExistingLibrary, full, null);
        }

        try
        {
            return Directory.EnumerateFileSystemEntries(full).Any()
                ? new LibraryLocationCheck(LibraryLocationKind.NotEmpty, full, NotEmptyMessage)
                : new LibraryLocationCheck(LibraryLocationKind.EmptyFolder, full, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LibraryLocationCheck(LibraryLocationKind.Invalid, full, PearlText.Format(Strings.Folders_LocationUnreadable, ex.Message));
        }
    }

    /// <summary>Throws when a library may not be opened or made at <paramref name="rootPath"/> (first start, the CLI).</summary>
    public static void EnsureCanCreateOrOpen(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("Library path cannot be empty.", nameof(rootPath));
        }

        var check = Check(rootPath);
        if (check.Kind == LibraryLocationKind.Invalid && File.Exists(check.Path))
        {
            throw new IOException(check.Problem);
        }

        if (check.IsRefused)
        {
            throw new InvalidOperationException(check.Problem);
        }
    }

    public static bool IsPearlLibrary(LibraryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (File.Exists(paths.ManifestFile) || File.Exists(paths.DatabaseFile))
        {
            return true;
        }

        return LibraryPaths.RequiredRelativeFolders
            .All(relativeFolder => Directory.Exists(Path.Combine(paths.Root, relativeFolder)));
    }

    private static bool IsSameOrInside(string path, string folder)
        => string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
           || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
