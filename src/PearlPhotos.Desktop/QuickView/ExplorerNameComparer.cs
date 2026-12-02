using System.Runtime.InteropServices;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// File names in the order Explorer lists them by name: digits compare as numbers ("IMG_2" before "IMG_10"), case is
/// ignored. Windows' own comparison (StrCmpLogicalW), so Pearl's ← → walks a folder exactly as Explorer shows it.
/// </summary>
public sealed class ExplorerNameComparer : IComparer<string>
{
    public static ExplorerNameComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        return y is null ? 1 : StrCmpLogicalW(x, y);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);
}
