namespace PearlPhotos.Import;

/// <summary>
/// Optional hooks for an iPhone import started from the desktop: progress after each item, and a stop request. Stop is
/// not the cancellation token: the item being copied finishes (and is kept), then no further item is started, and the
/// session ends as Cancelled with its counts. The isolated helper carries both through files (see
/// <see cref="IPhoneImportProgressFile"/>).
/// </summary>
public sealed class IPhoneImportRunControl
{
    /// <summary>Told once before the first item (nothing processed yet) and after every item.</summary>
    public IProgress<IPhoneImportProgress>? Progress { get; init; }

    /// <summary>When set, the import stops before the next item.</summary>
    public CancellationToken StopToken { get; init; }
}

/// <summary>
/// Where an iPhone import stands: counts so far and the item just processed (null before the first one). The
/// destination path is the file the item became in the destination folder (imported items only).
/// </summary>
public sealed record IPhoneImportProgress(
    int Total,
    int Processed,
    int Imported,
    int SkippedDuplicates,
    int Failed,
    string? LastFilename = null,
    IPhoneImportItemStatus? LastStatus = null,
    string? LastDestinationPath = null);
