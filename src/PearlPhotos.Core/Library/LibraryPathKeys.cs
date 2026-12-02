namespace PearlPhotos.Core;

/// <summary>
/// Windows-style path identity for library roots and files inside them: full path, no trailing
/// separator (except drive roots), compared case-insensitively.
/// </summary>
public static class LibraryPathKeys
{
    public static string NormalizeRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Folder path cannot be empty.", nameof(path));
        }

        var full = Path.GetFullPath(path.Trim());
        var root = Path.GetPathRoot(full) ?? string.Empty;
        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length < root.Length ? root : trimmed;
    }

    public static string RootKey(string normalizedRoot)
        => normalizedRoot.TrimEnd('\\', '/').ToUpperInvariant();

    public static string RelativeKey(string relativePath)
        => relativePath.Replace('\\', '/').Trim('/').ToUpperInvariant();

    public static string ToStoredRelative(string relativePath)
        => relativePath.Replace('\\', '/').Trim('/');

    /// <summary>True when <paramref name="candidate"/> is the same folder as, or inside, <paramref name="root"/>.</summary>
    public static bool IsSameOrInside(string candidate, string root)
    {
        var candidateKey = RootKey(NormalizeRoot(candidate));
        var rootKey = RootKey(NormalizeRoot(root));
        return candidateKey == rootKey
            || candidateKey.StartsWith(rootKey + "\\", StringComparison.Ordinal)
            || candidateKey.StartsWith(rootKey + "/", StringComparison.Ordinal);
    }
}
