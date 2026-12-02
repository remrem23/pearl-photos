using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed record IPhoneImportRequest(
    string SessionId,
    IReadOnlyList<string> SelectedItemIds,
    ImportOptions Options,
    string? ExpectedActiveSessionId = null,
    bool AllowPartialScan = false,
    string? ConfirmedDestinationFolderId = null,
    string? ConfirmedDestinationFolderPath = null,
    bool? ConfirmedSkipExactDuplicates = null,
    IPhoneImportRunControl? RunControl = null);

public sealed record ValidatedIPhoneImportRequest(
    ImportSession Session,
    IReadOnlyList<ImportSessionItem> Items,
    LibraryFolder DestinationFolder,
    ImportOptions Options);

public interface IIPhoneImportGate
{
    Task<ValidatedIPhoneImportRequest> ValidateAsync(
        LibraryPaths paths,
        IPhoneImportRequest request,
        CancellationToken cancellationToken = default);
}

public sealed class IPhoneImportGate : IIPhoneImportGate
{
    /// <summary>Room kept free beyond the estimate: the catalog, thumbnails and the system need some too.</summary>
    internal const long SpaceMarginBytes = 512L * 1024 * 1024;

    private readonly ILibraryFolderService libraryFolderService;
    private readonly Func<string, long?> freeBytesAt;

    /// <param name="freeBytesAt">Free bytes on the volume of a folder, or null when unknown (tests pass their own).</param>
    public IPhoneImportGate(ILibraryFolderService? libraryFolderService = null, Func<string, long?>? freeBytesAt = null)
    {
        this.libraryFolderService = libraryFolderService ?? new LibraryFolderService();
        this.freeBytesAt = freeBytesAt ?? FreeBytesOnVolume;
    }

    public async Task<ValidatedIPhoneImportRequest> ValidateAsync(
        LibraryPaths paths,
        IPhoneImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(request);
        var sessionRepository = new ImportSessionRepository(paths);
        var itemRepository = new ImportSessionItemRepository(paths);
        var session = await sessionRepository.GetByIdAsync(request.SessionId, cancellationToken).ConfigureAwait(false)
            ?? throw new IPhoneImportGateException("The iPhone scan session no longer exists.");
        if (!string.Equals(session.SourceType, ImportSourceType.IPhone.ToString(), StringComparison.Ordinal))
        {
            throw new IPhoneImportGateException("The requested session is not an iPhone scan session.");
        }

        if (!string.IsNullOrWhiteSpace(request.ExpectedActiveSessionId)
            && !string.Equals(request.ExpectedActiveSessionId, session.Id, StringComparison.Ordinal))
        {
            throw new IPhoneImportGateException("The requested scan session is stale and is not the current Desktop scan.");
        }

        var completed = string.Equals(session.ScanStatus, IPhoneMediaScanStatuses.Completed, StringComparison.Ordinal)
            && string.Equals(session.ScanTerminationReason, IPhoneScanTerminationReasons.Exhausted, StringComparison.Ordinal);
        var partial = string.Equals(session.ScanStatus, IPhoneMediaScanStatuses.Partial, StringComparison.Ordinal);
        if (!completed && !(partial && request.AllowPartialScan && session.PartialImportAcknowledged))
        {
            throw new IPhoneImportGateException(partial
                ? $"The scan is incomplete ({session.ScanTerminationReason ?? "unknown reason"}). Explicit acknowledgement is required."
                : $"This scan cannot be imported: {session.ScanStatus ?? "Unknown"}/{session.ScanTerminationReason ?? "UnknownFailure"}.");
        }

        if (!session.IsActionable)
        {
            throw new IPhoneImportGateException("This scan session is historical or stale and is not actionable.");
        }

        if (request.SelectedItemIds.Count == 0)
        {
            throw new IPhoneImportGateException("Select at least one eligible iPhone item before importing.");
        }

        var requestedIds = request.SelectedItemIds.ToHashSet(StringComparer.Ordinal);
        if (requestedIds.Count != request.SelectedItemIds.Count)
        {
            throw new IPhoneImportGateException("The import request contains duplicate item ids.");
        }

        var allItems = await itemRepository.ListBySessionIdAsync(session.Id, cancellationToken).ConfigureAwait(false);
        var selected = allItems.Where(item => requestedIds.Contains(item.Id)).ToArray();
        if (selected.Length != requestedIds.Count)
        {
            throw new IPhoneImportGateException("An item is unknown or belongs to a different scan session.");
        }

        if (selected.Any(item => !item.IsSelected))
        {
            throw new IPhoneImportGateException("Every requested item must be explicitly selected in the current scan session.");
        }

        if (selected.Any(item => item.Status != ImportItemStatus.Pending
            || !IPhoneImportSelectionPolicy.IsEligible(item.PlanningStatus, item.AccessStatus)))
        {
            throw new IPhoneImportGateException("One or more selected items are unsupported, inaccessible, failed, or otherwise ineligible.");
        }

        if (string.IsNullOrWhiteSpace(request.Options.DestinationFolderId)
            && string.IsNullOrWhiteSpace(request.Options.DestinationFolderPath))
        {
            throw new IPhoneImportGateException("Choose an explicit iPhone import destination folder.");
        }

        if (request.ConfirmedSkipExactDuplicates is { } confirmedPolicy
            && confirmedPolicy != request.Options.SkipExactDuplicates)
        {
            throw new IPhoneImportGateException("The duplicate policy changed after confirmation.");
        }

        if (!MatchesConfirmedDestination(request))
        {
            throw new IPhoneImportGateException("The destination changed after confirmation.");
        }

        var destination = await libraryFolderService.ResolveImportDestinationAsync(
            paths,
            request.Options.DestinationFolderId,
            request.Options.DestinationFolderPath,
            cancellationToken).ConfigureAwait(false);
        var destinationRoot = AssetOriginalPathResolver.ResolveStorageRoot(paths, destination.RootPath);
        Directory.CreateDirectory(destinationRoot);
        var probe = Path.Combine(destinationRoot, $".pearl-write-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(probe, [], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IPhoneImportGateException(Strings.IPhone_GateNotWritable, ex);
        }
        finally
        {
            if (File.Exists(probe))
            {
                File.Delete(probe);
            }
        }

        EnsureEnoughSpace(paths, destinationRoot, selected, request.Options);
        return new ValidatedIPhoneImportRequest(session, selected, destination, request.Options);
    }

    /// <summary>
    /// Refuses an import that can't fit before anything is copied (T58), instead of failing item after item once the disk
    /// is full. The estimate is the sizes the iPhone reported, doubled for HEIC/HEIF (with Transfer to Mac or PC set to
    /// Automatic they arrive as larger JPEGs), without items already in the library when exact duplicates are skipped,
    /// plus 5% and a fixed margin. Each item passes through staging, so a staging folder on another drive needs room for
    /// the largest one. A volume whose free space can't be read (a network share) isn't checked.
    /// </summary>
    private void EnsureEnoughSpace(LibraryPaths paths, string destinationRoot, IReadOnlyList<ImportSessionItem> items, ImportOptions options)
    {
        static long Estimate(ImportSessionItem item)
        {
            var size = Math.Max(0, item.FileSize ?? 0);
            var extension = Path.GetExtension(item.SourceName);
            return extension.Equals(".HEIC", StringComparison.OrdinalIgnoreCase) || extension.Equals(".HEIF", StringComparison.OrdinalIgnoreCase)
                ? size * 2
                : size;
        }

        var toCopy = items
            .Where(item => !(options.SkipExactDuplicates
                             && string.Equals(item.PlanningStatus, IPhoneMediaPlanningStatus.LikelyExisting.ToString(), StringComparison.Ordinal)))
            .ToArray();
        if (toCopy.Length == 0)
        {
            return;
        }

        var total = toCopy.Sum(Estimate);
        var needed = total + total / 20 + SpaceMarginBytes;
        Check(destinationRoot, needed, Strings.IPhone_GateLibraryFolder);

        var stagingRoot = Path.GetPathRoot(Path.GetFullPath(paths.Staging));
        if (!string.Equals(stagingRoot, Path.GetPathRoot(Path.GetFullPath(destinationRoot)), StringComparison.OrdinalIgnoreCase))
        {
            var largest = toCopy.Max(Estimate);
            Check(paths.Staging, largest + largest / 20 + SpaceMarginBytes, Strings.IPhone_GateWorkingFolder);
        }

        void Check(string folder, long neededBytes, string what)
        {
            if (freeBytesAt(folder) is { } free && free < neededBytes)
            {
                var drive = Path.GetPathRoot(Path.GetFullPath(folder))?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                throw new IPhoneImportGateException(
                    PearlText.Format(Strings.IPhone_GateNoSpace, drive, what, FormatSize(neededBytes), FormatSize(free)));
            }
        }
    }

    private static long? FreeBytesOnVolume(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)
                ? null
                : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string FormatSize(long bytes)
        => bytes >= 1024L * 1024 * 1024
            ? PearlText.Format(Strings.IPhone_GateSizeGB, bytes / (1024d * 1024 * 1024))
            : PearlText.Format(Strings.IPhone_GateSizeMB, Math.Max(1, bytes / (1024 * 1024)));

    private static bool MatchesConfirmedDestination(IPhoneImportRequest request)
    {
        if (request.ConfirmedDestinationFolderId is not null
            && !string.Equals(request.ConfirmedDestinationFolderId, request.Options.DestinationFolderId, StringComparison.Ordinal))
        {
            return false;
        }

        if (request.ConfirmedDestinationFolderPath is null)
        {
            return true;
        }

        return string.Equals(
            Path.GetFullPath(request.ConfirmedDestinationFolderPath),
            Path.GetFullPath(request.Options.DestinationFolderPath ?? ""),
            StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class IPhoneImportGateException : InvalidOperationException
{
    public IPhoneImportGateException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
