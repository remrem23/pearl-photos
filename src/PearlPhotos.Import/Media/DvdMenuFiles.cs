using System.Text.RegularExpressions;

namespace PearlPhotos.Import;

/// <summary>
/// The menus of a DVD (VIDEO_TS.VOB, VTS_NN_0.VOB) are not videos anyone recorded: until a DVD is shown as one video
/// (T100, after the MVP) they stay out of the catalog. Decided by names alone, as the folder walk opens no file (T94): a
/// menu VOB counts as one only beside the disc's own IFO or BUP of the same name. Every other VOB is a video, as in T99.
/// </summary>
public static partial class DvdMenuFiles
{
    public static bool IsMenu(string path)
    {
        var name = Path.GetFileName(path);
        if (!name.EndsWith(".VOB", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        if (!stem.Equals("VIDEO_TS", StringComparison.OrdinalIgnoreCase) && !TitleSetMenu().IsMatch(stem))
        {
            return false;
        }

        var directory = Path.GetDirectoryName(path) ?? "";
        return File.Exists(Path.Combine(directory, stem + ".IFO")) || File.Exists(Path.Combine(directory, stem + ".BUP"));
    }

    [GeneratedRegex(@"^VTS_\d\d_0$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleSetMenu();
}
