using System.Text.RegularExpressions;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>
/// T129: which copy of a group of exact copies Pearl suggests keeping, and why, in one place. The copies are the same to
/// the last byte, so the quality is the same; the rules only choose the copy whose place and name are the best to keep.
/// <para>Two conditions come first, for safety: the copy can be kept (its folder is reachable, its file is on this PC),
/// and, of Live Photos, the copy that has its movie. Then the owner's rules, in this order:</para>
/// <list type="number">
/// <item>in albums or Favorites;</item>
/// <item>in the main photo folder: the person's own folder, then Pearl Originals, not Downloads, the Desktop or a
/// temporary folder;</item>
/// <item>the original name (IMG_1234, not "… - Copy", "(1)", "copy");</item>
/// <item>the earliest file date (created or modified);</item>
/// <item>the longest in the library.</item>
/// </list>
/// The reasons are the rules that told the chosen copy from at least one other copy (a rule all copies meet alike says
/// nothing and is left out).
/// </summary>
public static partial class DuplicateKeepRules
{
    /// <summary>The copy to suggest and the reasons, strongest first.</summary>
    public static (DuplicateCopyView Keeper, IReadOnlyList<DuplicateKeepReason> Reasons) Choose(IReadOnlyList<DuplicateCopyView> copies, bool filesChecked)
    {
        ArgumentNullException.ThrowIfNull(copies);
        if (copies.Count == 0)
        {
            throw new ArgumentException("A group has copies.", nameof(copies));
        }

        var rules = Rules(filesChecked);
        var ordered = copies.OrderBy(_ => 0);
        foreach (var rule in rules)
        {
            ordered = ordered.ThenByDescending(rule.Score);
        }

        var keeper = ordered.ThenBy(copy => copy.RelativePath, StringComparer.Ordinal).First();
        var reasons = new List<DuplicateKeepReason>();
        foreach (var rule in rules)
        {
            var mine = rule.Score(keeper);
            if (copies.Any(copy => copy.AssetId != keeper.AssetId && rule.Score(copy) < mine))
            {
                reasons.Add(rule.Reason);
            }
        }

        if (reasons.Count == 0 && copies.Count > 1)
        {
            // Nothing tells them apart: the one in Pearl the longest (or the first by its path).
            reasons.Add(DuplicateKeepReason.LongestInLibrary);
        }

        return (keeper, reasons);
    }

    private sealed record Rule(DuplicateKeepReason Reason, Func<DuplicateCopyView, double> Score);

    private static IReadOnlyList<Rule> Rules(bool filesChecked) =>
    [
        new(DuplicateKeepReason.OnlyOneCanBeKept, copy => (filesChecked ? copy.CanBeKept : copy.IsRootAvailable) ? 1 : 0),
        new(DuplicateKeepReason.WithLiveMovie, copy => copy.MotionFileSize is not null ? 1 : 0),
        new(DuplicateKeepReason.InAlbumsOrFavorites, copy => copy.AlbumCount > 0 || copy.IsFavorite ? 1 : 0),
        // The person's own photo folder first, then Pearl's folder, then Downloads, the Desktop and temporary folders.
        new(DuplicateKeepReason.InMainPhotoFolder, copy => copy.PlaceKind switch
        {
            DuplicatePlaceKind.PhotoFolder => 2,
            DuplicatePlaceKind.PearlOriginals => 1,
            _ => 0
        }),
        new(DuplicateKeepReason.OriginalName, copy => IsCopyName(Path.GetFileName(copy.RelativePath)) ? 0 : 1),
        // Earlier is better: the score is the negative date (no date: last).
        new(DuplicateKeepReason.EarliestFileDate, copy => EarliestFileDate(copy) is { } date ? -date.UtcTicks : double.MinValue),
        new(DuplicateKeepReason.LongestInLibrary, copy => -copy.ImportedAtUtc.UtcTicks)
    ];

    /// <summary>The earlier of the file's creation and modification dates, when known.</summary>
    public static DateTimeOffset? EarliestFileDate(DuplicateCopyView copy)
    {
        DateTimeOffset? modified = copy.FileModifiedUtc ?? (copy.SourceMtimeTicks is { } ticks && ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null);
        return (copy.FileCreatedUtc, modified) switch
        {
            ({ } created, { } changed) => created < changed ? created : changed,
            ({ } created, null) => created,
            (null, { } changed) => changed,
            _ => null
        };
    }

    /// <summary>
    /// A name Windows, a browser or a person gives a second copy: "IMG_1234 - Copy", "IMG_1234 - копия (2)", "IMG_1234 (1)",
    /// "IMG_1234 copy", "Копия IMG_1234", "Copy of IMG_1234".
    /// </summary>
    public static bool IsCopyName(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName ?? "");
        return CopyName().IsMatch(name);
    }

    [GeneratedRegex(@"(\s-\s(copy|копия)(\s\(\d+\))?$)|(\s\(\d+\)$)|([\s_-](copy|копия)(\s?\d+)?$)|(^(копия|copy of)\s)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyName();
}

/// <summary>
/// What kind of place a copy is in, in a person's words (T129): the main photo folder, Downloads, the Desktop, a
/// temporary folder, or Pearl's own folder.
/// </summary>
public sealed class DuplicatePlaces
{
    private readonly string[] downloads;
    private readonly string[] desktops;
    private readonly string[] temporary;

    public DuplicatePlaces(IEnumerable<string> downloads, IEnumerable<string> desktops, IEnumerable<string> temporary)
    {
        this.downloads = Normalize(downloads);
        this.desktops = Normalize(desktops);
        this.temporary = Normalize(temporary);
    }

    /// <summary>This user's folders: Downloads, the Desktop and the temporary folders.</summary>
    public static DuplicatePlaces ForThisUser()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new DuplicatePlaces(
            [KnownDownloads() ?? "", string.IsNullOrEmpty(profile) ? "" : Path.Combine(profile, "Downloads")],
            [Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)],
            [Path.GetTempPath(), string.IsNullOrEmpty(local) ? "" : Path.Combine(local, "Temp"), Environment.GetEnvironmentVariable("TEMP") ?? "", Environment.GetEnvironmentVariable("TMP") ?? ""]);
    }

    /// <param name="libraryRoot">
    /// The library's own folder: a place that holds the library itself is not a passing place for it (a library kept in a
    /// temporary folder, as tests do, would otherwise make every copy "temporary").
    /// </param>
    public DuplicatePlaceKind Classify(string? absolutePath, bool isPearlOriginals, string? libraryRoot = null)
    {
        if (isPearlOriginals)
        {
            return DuplicatePlaceKind.PearlOriginals;
        }

        if (string.IsNullOrWhiteSpace(absolutePath))
        {
            return DuplicatePlaceKind.PhotoFolder;
        }

        string full;
        try
        {
            full = Path.GetFullPath(absolutePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return DuplicatePlaceKind.PhotoFolder;
        }

        var library = libraryRoot is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot)) + Path.DirectorySeparatorChar;
        return Under(full, temporary, library) || (HasTemporarySegment(full) && !(library is not null && HasTemporarySegment(library))) ? DuplicatePlaceKind.Temporary
            : Under(full, downloads, library) ? DuplicatePlaceKind.Downloads
            : Under(full, desktops, library) ? DuplicatePlaceKind.Desktop
            : DuplicatePlaceKind.PhotoFolder;
    }

    private static bool Under(string path, string[] folders, string? library)
        => folders.Any(folder => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                                 && !(library is not null && library.StartsWith(folder, StringComparison.OrdinalIgnoreCase)));

    /// <summary>"…\Temp\…", "…\tmp\…": a folder made for things that do not stay.</summary>
    private static bool HasTemporarySegment(string path)
        => path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .SkipLast(1)
            .Any(segment => segment.Equals("Temp", StringComparison.OrdinalIgnoreCase) || segment.Equals("tmp", StringComparison.OrdinalIgnoreCase));

    private static string[] Normalize(IEnumerable<string> folders)
        => folders.Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder =>
            {
                try
                {
                    return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return "";
                }
            })
            .Where(folder => folder.Length > 1)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>Downloads as Windows has it (it can be moved to another drive), or null.</summary>
    private static string? KnownDownloads()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var downloadsId = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        return SHGetKnownFolderPath(ref downloadsId, 0, IntPtr.Zero, out var path) == 0 ? path : null;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] out string path);
}
