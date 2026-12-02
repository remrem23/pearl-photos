using System.IO;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>One thing the quick viewer can show: a photo (with its Live Photo movie beside it, if any) or a video.</summary>
public sealed record QuickViewItem(string Path, QuickViewKind Kind, string? MotionPath = null)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>The files of the opened file's folder that ← → walks through, in Explorer's order, and where the file is.</summary>
public sealed record QuickViewFolderList(IReadOnlyList<QuickViewItem> Items, int Index)
{
    public static QuickViewFolderList Single(QuickViewItem item) => new([item], 0);
}

/// <summary>
/// Lists the folder of the opened file (its own folder only, never the folders inside it), read-only: what the catalog
/// would show, in the order Explorer lists names. A movie named like a still beside it (IMG_0001.HEIC + IMG_0001.MOV)
/// is taken as that still's Live Photo and not listed on its own, as in the library; the movie opened by itself stays.
/// </summary>
public static class QuickViewFolder
{
    public static QuickViewItem ItemFor(string path)
        => new(path, QuickViewFormats.Kind(path) ?? QuickViewKind.Photo);

    public static QuickViewFolderList Build(string openedPath, CancellationToken cancellationToken = default)
    {
        var opened = ItemFor(openedPath);
        var folder = Path.GetDirectoryName(openedPath);
        if (string.IsNullOrEmpty(folder))
        {
            return QuickViewFolderList.Single(opened);
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            // Explorer does not show hidden or system files by default; neither does the quick viewer.
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Directory,
            MatchType = MatchType.Simple
        };

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(folder, "*", options)
                .Where(QuickViewFormats.IsSupported)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return QuickViewFolderList.Single(opened);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Arrange(files, openedPath);
    }

    /// <summary>Pairs Live Photos and sorts; the opened file is always in the list (also when hidden or unusual).</summary>
    public static QuickViewFolderList Arrange(IReadOnlyCollection<string> files, string openedPath)
    {
        var stills = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (QuickViewFormats.CanBeLiveStill(file))
            {
                stills.TryAdd(StemKey(file), file);
            }
        }

        var motions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<QuickViewItem>(files.Count + 1);
        foreach (var file in files)
        {
            if (QuickViewFormats.CanBeLiveMotion(file) && stills.ContainsKey(StemKey(file))
                && !string.Equals(file, openedPath, StringComparison.OrdinalIgnoreCase))
            {
                motions.TryAdd(StemKey(file), file);
                continue;
            }

            items.Add(ItemFor(file));
        }

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item.Kind == QuickViewKind.Photo && motions.TryGetValue(StemKey(item.Path), out var motion))
            {
                items[index] = item with { MotionPath = motion };
            }
        }

        if (!items.Any(item => string.Equals(item.Path, openedPath, StringComparison.OrdinalIgnoreCase)))
        {
            items.Add(ItemFor(openedPath) with { MotionPath = motions.GetValueOrDefault(StemKey(openedPath)) });
        }

        items.Sort((left, right) => ExplorerNameComparer.Instance.Compare(Path.GetFileName(left.Path), Path.GetFileName(right.Path)));
        var position = items.FindIndex(item => string.Equals(item.Path, openedPath, StringComparison.OrdinalIgnoreCase));
        return new QuickViewFolderList(items, Math.Max(0, position));
    }

    private static string StemKey(string path) => Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));
}
