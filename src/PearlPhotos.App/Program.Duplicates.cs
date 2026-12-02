using System.Globalization;
using PearlPhotos.Core;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.App;

/// <summary>Exact-duplicate commands for QA: run the background hashing pass, and report what it found.</summary>
public static partial class Program
{
    /// <summary>
    /// --hash-duplicates &lt;library&gt;: hashes every duplicate candidate now (files whose size matches another file).
    /// Files are only read; results are written to the catalog in short batches under the library write lock.
    /// </summary>
    private static async Task<int> HashDuplicatesAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var runner = new HashBackfillRunner(paths, writeGate: (write, _) => WithLibraryWriteLockAsync(paths, "CLI duplicate hashing", write));
        var result = await runner.RunAsync().ConfigureAwait(false);
        Console.WriteLine($"Duplicate candidates waiting for a hash: {result.Pending}");
        Console.WriteLine($"Hashed: {result.Hashed}; changed while reading (not recorded): {result.Discarded}; cloud-only (skipped): {result.SkippedCloudOnly}; unavailable: {result.SkippedUnavailable}; unreadable: {result.Failed}");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Elapsed: {result.Duration.TotalSeconds:0.0} s"));
        Console.WriteLine("Files were only read; nothing was changed, moved or deleted.");
        return 0;
    }

    /// <summary>
    /// --duplicates-report &lt;library&gt; [--limit n]: exact-duplicate groups (the Duplicates screen's model) with the suggested
    /// copy to keep. Read-only for files; paths are shown relative to their root (Pearl Originals or a numbered library folder).
    /// </summary>
    private static async Task<int> DuplicatesReportAsync(string rootPath, string[] flags)
    {
        var limit = 50;
        if (flags.Length == 2 && string.Equals(flags[0], "--limit", StringComparison.Ordinal))
        {
            if (!int.TryParse(flags[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) || limit < 0)
            {
                Console.Error.WriteLine("--limit must be zero or a positive integer.");
                return 2;
            }
        }
        else if (flags.Length != 0)
        {
            Console.Error.WriteLine("Usage: --duplicates-report <library-path> [--limit n]");
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var (candidates, hashed) = await new HashBackfillStore(paths).CountAsync().ConfigureAwait(false);
        var service = new DuplicateGroupService(paths);
        var groups = new List<DuplicateGroupView>();
        int total;
        do
        {
            var page = await service.ListAsync(new DuplicateGroupQuery(Offset: groups.Count, Limit: 500)).ConfigureAwait(false);
            total = page.TotalGroups;
            groups.AddRange(page.Groups);
            if (page.Groups.Count == 0)
            {
                break;
            }
        }
        while (groups.Count < total);

        var folderLabels = groups
            .SelectMany(group => group.Copies)
            .Where(copy => copy.Location == DuplicateCopyLocation.LibraryFolder && copy.FolderId is not null)
            .Select(copy => copy.FolderId!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select((id, index) => (id, label: $"Folder {index + 1}"))
            .ToDictionary(item => item.id, item => item.label, StringComparer.Ordinal);
        var extraOriginals = groups.Sum(group => group.Copies.Count(copy => copy.AssetId != group.SuggestedKeeperId && copy.Location == DuplicateCopyLocation.PearlOriginals));
        var extraFolders = groups.Sum(group => group.Copies.Count(copy => copy.AssetId != group.SuggestedKeeperId && copy.Location == DuplicateCopyLocation.LibraryFolder));

        Console.WriteLine($"Duplicate candidates (same size as another file): {candidates}");
        Console.WriteLine($"Candidates with a current SHA-256: {hashed}");
        Console.WriteLine($"Exact duplicate groups: {groups.Count} ({groups.Sum(group => group.CopyCount)} photos; a Live Photo counts once)");
        Console.WriteLine($"Extra copies in Pearl Originals: {extraOriginals} ({FormatFileSize(groups.Sum(group => group.ReclaimableBytesInOriginals))})");
        Console.WriteLine($"Extra copies in your library folders: {extraFolders} ({FormatFileSize(groups.Sum(group => group.ExtraBytesInLibraryFolders))})");
        Console.WriteLine("Extra copies: every copy but the suggested one per group (sizes include Live Photo movies). Groups you chose to keep are not listed. Nothing is removed.");

        foreach (var (group, index) in groups.Take(limit).Select((group, index) => (group, index)))
        {
            Console.WriteLine();
            var motion = group.Motion switch
            {
                DuplicateGroupMotion.AllSame => "; Live Photo movies identical",
                DuplicateGroupMotion.Differs => "; Live Photo movies differ (only one copy at a time)",
                _ => ""
            };
            Console.WriteLine($"Group {index + 1}: {group.CopyCount} copies, {FormatFileSize(group.FileSize)} each, SHA-256 {group.Sha256[..12]}…{motion}");
            foreach (var copy in group.Copies)
            {
                var root = copy.Location == DuplicateCopyLocation.PearlOriginals
                    ? "Pearl"
                    : copy.FolderId is { } id && folderLabels.TryGetValue(id, out var label) ? label : "Folder";
                var marks = (copy.AssetId == group.SuggestedKeeperId ? " [suggested to keep]" : "")
                    + (copy.IsLivePhoto ? " [LIVE]" : "")
                    + (copy.IsFavorite ? " [favorite]" : "")
                    + (copy.AlbumCount > 0 ? $" [{copy.AlbumCount} album(s)]" : "")
                    + (!copy.CanBeKept ? " [offline]" : "")
                    + (copy.Location == DuplicateCopyLocation.LibraryFolder && !copy.CanUseWindowsRecycleBin ? " [no Windows Recycle Bin]" : "");
                Console.WriteLine($"  {root}: {copy.RelativePath}{marks}");
            }
        }

        if (groups.Count > limit)
        {
            Console.WriteLine();
            Console.WriteLine($"... {groups.Count - limit} more groups (use --limit).");
        }

        return 0;
    }
}
