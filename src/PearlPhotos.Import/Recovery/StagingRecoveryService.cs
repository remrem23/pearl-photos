using PearlPhotos.Core;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Import;

public enum StagingEntryKind
{
    /// <summary>Belongs to an import that is running right now.</summary>
    Active,
    /// <summary>Belongs to an import item that did not finish; kept until recovery has handled it.</summary>
    Interrupted,
    /// <summary>A leftover temporary copy of an item that already reached a final state. Safe to remove.</summary>
    SafeToClean,
    /// <summary>Not recognisably Pearl's (unknown folder, unknown name, link): never removed automatically.</summary>
    Unknown
}

public sealed record StagingEntry(string RelativePath, StagingEntryKind Kind, long SizeBytes, string Reason);

public sealed record StagingReport(IReadOnlyList<StagingEntry> Entries)
{
    public int Count(StagingEntryKind kind) => Entries.Count(entry => entry.Kind == kind);

    public long SafeToCleanBytes => Entries.Where(entry => entry.Kind == StagingEntryKind.SafeToClean).Sum(entry => entry.SizeBytes);
}

/// <summary>
/// Classifies what is in <c>Library/Staging</c>. Pearl's own layout is <c>Staging/&lt;sessionId&gt;/&lt;itemId&gt;&lt;ext&gt;</c>;
/// only a file with exactly that shape, whose session and item exist in the catalog and whose item already reached a
/// final state (imported, skipped, failed) is "safe to clean". Anything else (unknown folders, unknown names,
/// sub-folders, links, items still pending) is kept. Cleaning re-checks every path is a regular file inside Staging.
/// </summary>
public sealed class StagingRecoveryService
{
    private static readonly HashSet<string> FinalItemStates = new(StringComparer.Ordinal) { "Imported", "SkippedDuplicate", "Failed", "Unsupported" };

    public async Task<StagingReport> ScanAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var entries = new List<StagingEntry>();
        if (!Directory.Exists(paths.Staging))
        {
            return new StagingReport(entries);
        }

        var root = new DirectoryInfo(paths.Staging);
        foreach (var file in root.EnumerateFiles())
        {
            entries.Add(new StagingEntry(file.Name, StagingEntryKind.Unknown, SafeLength(file), Strings.Health_StagingReasonNotInSession));
        }

        var sessionDirectories = root.EnumerateDirectories().ToList();
        var sessions = await new ImportFinalizationStore(paths)
            .ListSessionsForStagingAsync(sessionDirectories.Select(directory => directory.Name).ToList(), cancellationToken)
            .ConfigureAwait(false);

        foreach (var directory in sessionDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsLink(directory))
            {
                entries.Add(new StagingEntry(directory.Name, StagingEntryKind.Unknown, 0, Strings.Health_StagingReasonJunction));
                continue;
            }

            if (!sessions.TryGetValue(directory.Name, out var session))
            {
                // Not descended into: an unknown folder is reported as a whole and left exactly as it is.
                entries.Add(new StagingEntry(directory.Name + "/", StagingEntryKind.Unknown, 0, Strings.Health_StagingReasonUnknownFolder));
                continue;
            }

            foreach (var child in directory.EnumerateDirectories())
            {
                entries.Add(new StagingEntry(Relative(paths, child.FullName), StagingEntryKind.Unknown, 0, Strings.Health_StagingReasonSubfolder));
            }

            foreach (var file in directory.EnumerateFiles())
            {
                var itemId = Path.GetFileNameWithoutExtension(file.Name);
                StagingEntryKind kind;
                string reason;
                if (IsLink(file))
                {
                    (kind, reason) = (StagingEntryKind.Unknown, Strings.Health_StagingReasonLink);
                }
                else if (!session.Items.TryGetValue(itemId, out var itemStatus))
                {
                    (kind, reason) = (StagingEntryKind.Unknown, Strings.Health_StagingReasonNameMismatch);
                }
                else if (FinalItemStates.Contains(itemStatus))
                {
                    (kind, reason) = (StagingEntryKind.SafeToClean, $"Temporary copy of an item that is already {itemStatus}.");
                }
                else if (string.Equals(session.SessionStatus, "Running", StringComparison.Ordinal))
                {
                    (kind, reason) = (StagingEntryKind.Active, Strings.Health_StagingReasonActive);
                }
                else
                {
                    (kind, reason) = (StagingEntryKind.Interrupted, Strings.Health_StagingReasonInterrupted);
                }

                entries.Add(new StagingEntry(Relative(paths, file.FullName), kind, SafeLength(file), reason));
            }
        }

        return new StagingReport(entries);
    }

    /// <summary>Removes only <see cref="StagingEntryKind.SafeToClean"/> files, then empty session folders of finished imports.</summary>
    public async Task<int> CleanSafeAsync(LibraryPaths paths, CancellationToken cancellationToken = default)
    {
        var report = await ScanAsync(paths, cancellationToken).ConfigureAwait(false);
        var stagingRoot = Path.GetFullPath(paths.Staging).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var removed = 0;
        foreach (var entry in report.Entries.Where(entry => entry.Kind == StagingEntryKind.SafeToClean))
        {
            var full = Path.GetFullPath(Path.Combine(paths.Staging, entry.RelativePath));
            // Exactly Staging/<session>/<file>: two segments, inside Staging, a regular file, not a link.
            if (!full.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase)
                || entry.RelativePath.Split('/', '\\').Length != 2
                || !File.Exists(full)
                || IsLink(new FileInfo(full)))
            {
                continue;
            }

            try
            {
                File.Delete(full);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        foreach (var directory in new DirectoryInfo(paths.Staging).EnumerateDirectories())
        {
            try
            {
                if (!IsLink(directory) && !directory.EnumerateFileSystemInfos().Any()
                    && report.Entries.All(entry => !entry.RelativePath.StartsWith(directory.Name + "/", StringComparison.Ordinal) || entry.Kind == StagingEntryKind.SafeToClean))
                {
                    var sessions = await new ImportFinalizationStore(paths).ListSessionsForStagingAsync([directory.Name], cancellationToken).ConfigureAwait(false);
                    if (sessions.TryGetValue(directory.Name, out var session) && !string.Equals(session.SessionStatus, "Running", StringComparison.Ordinal))
                    {
                        directory.Delete(recursive: false);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return removed;
    }

    private static bool IsLink(FileSystemInfo info)
        => (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null;

    private static long SafeLength(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static string Relative(LibraryPaths paths, string fullPath)
        => Path.GetRelativePath(paths.Staging, fullPath).Replace('\\', '/');
}
