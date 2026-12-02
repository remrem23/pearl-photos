using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>
/// Duplicate groups for the Duplicates screen: catalog facts from <see cref="DuplicateGroupStore"/>, completed with what
/// is on disk right now (file present, cloud-only, Windows Recycle Bin possible), the suggested copy to keep, and how the
/// copies' Live Photo movies compare. Only reads; nothing is changed.
/// </summary>
public sealed class DuplicateGroupService
{
    private readonly LibraryPaths paths;
    private readonly IRecycleBin recycleBin;
    private readonly DuplicatePlaces places;

    public DuplicateGroupService(LibraryPaths paths, IRecycleBin? recycleBin = null, DuplicatePlaces? places = null)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.recycleBin = recycleBin ?? DefaultRecycleBin();
        this.places = places ?? DuplicatePlaces.ForThisUser();
    }

    internal static IRecycleBin DefaultRecycleBin()
        => OperatingSystem.IsWindows() ? new WindowsRecycleBin() : new NoRecycleBin();

    /// <param name="checkFiles">Look at each copy's file (present, cloud-only, Recycle Bin). Off: catalog facts only.</param>
    public async Task<DuplicateGroupPage> ListAsync(DuplicateGroupQuery? query = null, bool checkFiles = true, CancellationToken cancellationToken = default)
    {
        query ??= new DuplicateGroupQuery();
        var (total, groups) = await new DuplicateGroupStore(paths).ListAsync(query, cancellationToken).ConfigureAwait(false);
        return new DuplicateGroupPage(total, Math.Max(0, query.Offset), groups.Select(group => Complete(group, checkFiles)).ToList());
    }

    /// <summary>The group as it is now, or null when it is no longer a group.</summary>
    public async Task<DuplicateGroupView?> GetAsync(string sha256, bool checkFiles = true, CancellationToken cancellationToken = default)
    {
        var group = await new DuplicateGroupStore(paths).GetAsync(sha256, cancellationToken).ConfigureAwait(false);
        return group is null ? null : Complete(group, checkFiles);
    }

    internal DuplicateGroupView Complete(DuplicateGroupView group, bool checkFiles)
    {
        var copies = group.Copies.Select(copy => Place(checkFiles ? CheckFiles(copy) : copy)).ToList();
        copies = MarkSameFiles(copies);
        copies = MarkBusy(copies);
        var (keeper, reasons) = DuplicateKeepRules.Choose(copies, checkFiles);
        copies = copies.Select(copy => copy with { MotionStatus = CompareMotion(copy, keeper) }).ToList();
        var others = copies.Where(copy => copy.AssetId != keeper.AssetId).ToList();
        var motion = copies.All(copy => copy.MotionFileSize is null)
            ? DuplicateGroupMotion.NoMotion
            : keeper.MotionFileSize is not null && others.All(copy => copy.MotionStatus == DuplicateMotionStatus.SameAsKeeper)
                ? DuplicateGroupMotion.AllSame
                : DuplicateGroupMotion.Differs;

        // The suggested copy first, then the others in catalog order.
        copies = [copies.Single(copy => copy.AssetId == keeper.AssetId), .. others];
        return group with
        {
            Copies = copies,
            SuggestedKeeperId = keeper.AssetId,
            SuggestionReasons = reasons,
            Motion = motion,
            ReclaimableBytesInOriginals = others.Where(copy => copy.Location == DuplicateCopyLocation.PearlOriginals).Sum(copy => copy.TotalBytes),
            ExtraBytesInLibraryFolders = others.Where(copy => copy.Location == DuplicateCopyLocation.LibraryFolder).Sum(copy => copy.TotalBytes)
        };
    }

    /// <summary>
    /// Copies that are one physical file reached by different paths (two library folders over the same folder through a
    /// <c>subst</c> letter, a network share or a link) are marked on each other and lose the Windows Recycle Bin choice.
    /// They stay visible (rather than being hidden) so the double indexing can be seen; the action service refuses to
    /// remove one while keeping the other.
    /// </summary>
    private static List<DuplicateCopyView> MarkSameFiles(List<DuplicateCopyView> copies)
    {
        // Pairwise, so an identity read in the short form still matches the same file read in the full form.
        string? SameAs(DuplicateCopyView copy)
            => copy.FileIdentity is { } identity
                ? copies.FirstOrDefault(other => other.AssetId != copy.AssetId && other.FileIdentity is { } otherIdentity && FileIdentity.SameFile(identity, otherIdentity))?.AssetId
                : null;

        return copies.Select(copy => SameAs(copy) is { } same
                ? copy with
                {
                    SameFileAsAssetId = same,
                    CanUseWindowsRecycleBin = false,
                    WindowsRecycleBinUnavailableReason = Strings.DuplicateRemoval_UnavailableSameFile
                }
                : copy)
            .ToList();
    }

    /// <summary>
    /// While a move to the Windows Recycle Bin in this library has not finished, no copy can go there; copies it involves
    /// can be neither kept nor removed.
    /// </summary>
    private List<DuplicateCopyView> MarkBusy(List<DuplicateCopyView> copies)
    {
        if (!PendingRecycleOperations.HasPending(paths))
        {
            return copies;
        }

        return copies.Select(copy =>
            {
                var busy = PendingRecycleOperations.Involves(paths, copy.AssetId) || (copy.MotionAssetId is { } motion && PendingRecycleOperations.Involves(paths, motion));
                return copy with
                {
                    IsBusy = busy,
                    CanUseWindowsRecycleBin = false,
                    WindowsRecycleBinUnavailableReason = PendingRecycleOperations.BusyMessage
                };
            })
            .ToList();
    }

    /// <summary>Suggestion only (the person decides): the rules are in <see cref="DuplicateKeepRules"/> (T129).</summary>
    internal static DuplicateCopyView Suggest(IReadOnlyList<DuplicateCopyView> copies, bool filesChecked)
        => DuplicateKeepRules.Choose(copies, filesChecked).Keeper;

    /// <summary>What kind of place the copy is in (Downloads, the Desktop, a temporary folder…), by its path.</summary>
    private DuplicateCopyView Place(DuplicateCopyView copy)
    {
        string? path;
        try
        {
            path = copy.Location == DuplicateCopyLocation.PearlOriginals ? null : copy.File.ResolveAbsolutePath(paths);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            path = null;
        }

        return copy with { PlaceKind = places.Classify(path, copy.Location == DuplicateCopyLocation.PearlOriginals, paths.Root) };
    }

    /// <summary>How <paramref name="copy"/>'s movie compares with <paramref name="keeper"/>'s, by catalog facts.</summary>
    internal static DuplicateMotionStatus CompareMotion(DuplicateCopyView copy, DuplicateCopyView keeper)
    {
        if (copy.MotionFileSize is null && keeper.MotionFileSize is null)
        {
            return DuplicateMotionStatus.NoMotion;
        }

        if (copy.AssetId == keeper.AssetId)
        {
            return DuplicateMotionStatus.SameAsKeeper;
        }

        if (copy.MotionFileSize is null || keeper.MotionFileSize is null || copy.MotionFileSize != keeper.MotionFileSize)
        {
            return DuplicateMotionStatus.Different;
        }

        if (copy.MotionSha256 is null || keeper.MotionSha256 is null)
        {
            return DuplicateMotionStatus.NotChecked;
        }

        return string.Equals(copy.MotionSha256, keeper.MotionSha256, StringComparison.Ordinal)
            ? DuplicateMotionStatus.SameAsKeeper
            : DuplicateMotionStatus.Different;
    }

    private DuplicateCopyView CheckFiles(DuplicateCopyView copy)
    {
        if (!copy.IsRootAvailable)
        {
            // An unreachable drive is not touched (it may be asleep or gone).
            return copy with
            {
                FileExists = null,
                IsCloudOnly = null,
                CanUseWindowsRecycleBin = false,
                WindowsRecycleBinUnavailableReason = Strings.DuplicateRemoval_UnavailableFolderUnreachable
            };
        }

        string path;
        try
        {
            path = copy.File.ResolveAbsolutePath(paths);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return copy with { FileExists = false, WindowsRecycleBinUnavailableReason = Strings.DuplicateRemoval_UnavailablePathInvalid };
        }

        var facts = FileFacts.Read(path);
        var checkedCopy = copy with
        {
            FileExists = facts is not null,
            IsCloudOnly = facts?.IsCloudOnly,
            FileCreatedUtc = facts?.CreationTicks is { } created ? new DateTimeOffset(created, TimeSpan.Zero) : null,
            FileModifiedUtc = facts is { } known ? new DateTimeOffset(known.MtimeTicks, TimeSpan.Zero) : null,
            FileIdentity = facts is null ? null : FileSystemLinks.TryGetIdentity(path)
        };
        if (copy.Location != DuplicateCopyLocation.LibraryFolder)
        {
            return checkedCopy with { WindowsRecycleBinUnavailableReason = Strings.DuplicateRemoval_OriginalsGoToPearlTrash };
        }

        if (facts is null)
        {
            return checkedCopy with { WindowsRecycleBinUnavailableReason = Strings.DuplicateRemoval_UnavailableFileMissing };
        }

        if (facts.Value.IsCloudOnly)
        {
            return checkedCopy with { WindowsRecycleBinUnavailableReason = Strings.DuplicateRemoval_UnavailableCloudOnly };
        }

        var availability = recycleBin.Check(path, facts.Value.Length);
        if (availability.IsAvailable && copy.Motion is { } motion)
        {
            // The Live Photo movie goes to the Recycle Bin with the photo, so it must be able to go there too.
            availability = MotionAvailability(motion);
        }

        return checkedCopy with
        {
            CanUseWindowsRecycleBin = availability.IsAvailable,
            WindowsRecycleBinUnavailableReason = availability.Reason
        };
    }

    private RecycleBinAvailability MotionAvailability(DuplicateFileLocation motion)
    {
        if (motion.IsPearlOriginal)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_UnavailableMovieInOriginals);
        }

        string motionPath;
        try
        {
            motionPath = motion.ResolveAbsolutePath(paths);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_UnavailableMoviePathInvalid);
        }

        if (FileFacts.Read(motionPath) is not { } motionFacts)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_UnavailableMovieMissing);
        }

        if (motionFacts.IsCloudOnly)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_UnavailableMovieCloudOnly);
        }

        var availability = recycleBin.Check(motionPath, motionFacts.Length);
        return availability.IsAvailable
            ? availability
            : RecycleBinAvailability.Unavailable(PearlText.Format(Strings.DuplicateRemoval_UnavailableMovie, availability.Reason));
    }
}

/// <summary>No Recycle Bin (not Windows): the Windows Recycle Bin option is never offered.</summary>
public sealed class NoRecycleBin : IRecycleBin
{
    public RecycleBinAvailability Check(string path, long size) => RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleBinOnlyOnWindows);

    public IReadOnlyList<RecycleOutcome> MoveToRecycleBin(IReadOnlyList<string> paths)
        => paths.Select(path => new RecycleOutcome(path, RecycleStatus.NotMoved, Strings.DuplicateRemoval_RecycleBinOnlyOnWindows)).ToList();
}
