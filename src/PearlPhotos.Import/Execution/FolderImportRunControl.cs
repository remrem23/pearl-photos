using PearlPhotos.Core;

namespace PearlPhotos.Import;

/// <summary>
/// Optional hooks for a folder copy started from the desktop: progress after each file, and a stop request. Stop is
/// not the cancellation token: the file being copied finishes (and is kept), then no further file is started.
/// </summary>
public sealed class FolderImportRunControl
{
    /// <summary>Told once before the first file (nothing processed yet) and after every file.</summary>
    public IProgress<FolderImportProgress>? Progress { get; init; }

    /// <summary>When set, the import stops before the next file; the session ends as Cancelled with its counts.</summary>
    public CancellationToken StopToken { get; init; }
}

/// <summary>Where a folder copy stands: counts so far and the file just processed (null before the first one).</summary>
public sealed record FolderImportProgress(
    int Total,
    int Processed,
    int Imported,
    int SkippedDuplicates,
    int Failed,
    string? LastSourcePath,
    ImportItemStatus? LastStatus);
