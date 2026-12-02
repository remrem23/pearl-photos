using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>Why a duplicate action was refused (nothing was changed) or stopped part-way (the result lists what was done).</summary>
public enum DuplicateRefusal
{
    None,
    GroupNotFound,
    CopyNotInGroup,
    KeeperIsRemoved,
    KeeperUnavailable,
    KeeperMissing,
    KeeperCloudOnly,
    KeeperChanged,
    CopyUnavailable,
    CopyMissing,
    CopyCloudOnly,
    CopyChanged,
    MotionDiffers,
    MotionUnavailable,

    /// <summary>A copy to remove is the very file of the copy to keep (or of another copy to remove), reached by another path.</summary>
    SameFileAsKeeper,

    /// <summary>Pearl could not read a file's physical identity, so it cannot rule out two paths to one file.</summary>
    FileIdentityUnknown,

    RecycleBinOnlyForLibraryFolders,
    RecycleBinUnavailable,

    /// <summary>
    /// T100 stage C: a DVD movie is many files (its VOBs, IFO and BUP); Pearl doesn't move them to the Recycle Bin one by
    /// one. It can go to Pearl Trash (all its parts with it), or its VIDEO_TS folder can be removed in Explorer.
    /// </summary>
    DvdMovieInRecycleBin,

    /// <summary>Windows did not take a file; the action stopped. What was already done is listed in the result.</summary>
    RecycleBinFailed,

    /// <summary>A file left its folder without Windows confirming it is in the Recycle Bin. Reported as an incident.</summary>
    RecycleBinIncident,

    /// <summary>Windows did not finish in time; the action stopped. Files may still arrive in the Recycle Bin.</summary>
    RecycleBinTimedOut,

    /// <summary>An earlier move to the Windows Recycle Bin that did not finish in time is still running.</summary>
    RecycleBinBusy,

    CatalogChanged,

    /// <summary>Files are in the Windows Recycle Bin but Pearl could not record everything; the next folder check will.</summary>
    CatalogUpdateFailed,

    /// <summary>The group is not the one the person saw and confirmed: a copy joined it (or left it) meanwhile (T91).</summary>
    GroupChanged
}

public sealed record DuplicateActionResult(
    bool Succeeded,
    DuplicateRefusal Refusal,
    string Message,
    IReadOnlyList<string> MovedToPearlTrash,
    IReadOnlyList<string> MovedToWindowsRecycleBin,
    int FavoritesTransferred = 0,
    int AlbumMembershipsTransferred = 0)
{
    /// <summary>Copies the action meant to remove that were left exactly as they were.</summary>
    public IReadOnlyList<string> LeftUnchanged { get; init; } = [];

    public static DuplicateActionResult Refused(DuplicateRefusal refusal, string message, IReadOnlyList<string>? unchanged = null)
        => new(false, refusal, message, [], []) { LeftUnchanged = unchanged ?? [] };
}

/// <summary>
/// The only actions on duplicate copies, each one started by the person. Nothing is ever deleted permanently, and the last
/// copy of a photo can never be removed:
/// <list type="bullet">
/// <item>Before anything changes: the copy that stays must be reachable and on this PC, and its file's SHA-256 is computed
/// again now and must still be the group's; every copy to remove is hashed again now and must match (Live Photo movies
/// must be byte-identical to the kept copy's movie). A cloud-only copy may only be removed from Pearl, without reading it
/// (owner decision D13). Any mismatch refuses the whole action with a reason and changes nothing.</item>
/// <item>Under the library write lock, right before acting: the files' size and time, their physical identity (no copy to
/// remove may be the kept file through another path) and the catalog rows are checked once more.</item>
/// <item><see cref="DuplicateRemovalMode.PearlTrashOnly"/>: the copy goes to Pearl Trash (file untouched, restorable).</item>
/// <item><see cref="DuplicateRemovalMode.WindowsRecycleBin"/>: a copy in the user's library folder (photo and Live Photo
/// movie in one Windows operation) moves to the Windows Recycle Bin through <see cref="IRecycleBin"/>, which never
/// deletes permanently. This is the only code in Pearl that may remove a file from a user's folder.</item>
/// <item>Whatever left a folder is always recorded (Missing), even when something later fails; once a file has moved,
/// cancellation no longer applies. The result lists exactly what was done and what was not.</item>
/// </list>
/// Copies in Pearl Originals only ever go to Pearl Trash. Favorites and album memberships of removed copies are copied to
/// the kept copy in the same catalog transaction (on by default).
/// </summary>
public sealed class DuplicateActionService
{
    private readonly LibraryPaths paths;
    private readonly Func<Func<Task>, CancellationToken, Task> writeGate;
    private readonly IRecycleBin recycleBin;
    private readonly DuplicateGroupService groups;

    public DuplicateActionService(
        LibraryPaths paths,
        Func<Func<Task>, CancellationToken, Task>? writeGate = null,
        IRecycleBin? recycleBin = null)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.writeGate = writeGate ?? ((write, _) => write());
        this.recycleBin = recycleBin ?? DuplicateGroupService.DefaultRecycleBin();
        groups = new DuplicateGroupService(paths, this.recycleBin);
    }

    /// <summary>
    /// Removes one copy. <paramref name="keepAssetId"/> is the copy it is checked against and that receives favorites and
    /// albums; by default the suggested copy (other than the removed one).
    /// </summary>
    public async Task<DuplicateActionResult> RemoveCopyAsync(
        string sha256,
        string removeAssetId,
        DuplicateRemovalMode mode,
        string? keepAssetId = null,
        bool transferMemberships = true,
        CancellationToken cancellationToken = default)
    {
        var group = await groups.GetAsync(sha256, checkFiles: true, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return DuplicateActionResult.Refused(DuplicateRefusal.GroupNotFound, "These copies are no longer duplicates in the library.");
        }

        keepAssetId ??= DuplicateGroupService.Suggest(group.Copies.Where(copy => copy.AssetId != removeAssetId).ToList(), filesChecked: true).AssetId;
        return await ExecuteAsync(group, keepAssetId, [removeAssetId], _ => mode, wholeGroup: false, transferMemberships, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps <paramref name="keepAssetId"/> and removes every other copy: copies in library folders with
    /// <paramref name="libraryFolderMode"/>, copies in Pearl Originals always to Pearl Trash.
    /// </summary>
    /// <param name="confirmedCopyIds">The copies the person saw when confirming; when given, a group that has other copies
    /// now (one found by the background check while the dialog was open) is refused, so no unseen copy is removed.</param>
    public async Task<DuplicateActionResult> KeepOneRemoveOthersAsync(
        string sha256,
        string keepAssetId,
        DuplicateRemovalMode libraryFolderMode,
        bool transferMemberships = true,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? confirmedCopyIds = null)
    {
        var group = await groups.GetAsync(sha256, checkFiles: true, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return DuplicateActionResult.Refused(DuplicateRefusal.GroupNotFound, "These copies are no longer duplicates in the library.");
        }

        if (RefuseChangedGroup(group, confirmedCopyIds) is { } changed)
        {
            return changed;
        }

        var removals = group.Copies.Where(copy => copy.AssetId != keepAssetId).Select(copy => copy.AssetId).ToList();
        return await ExecuteAsync(
                group,
                keepAssetId,
                removals,
                copy => copy.Location == DuplicateCopyLocation.LibraryFolder ? libraryFolderMode : DuplicateRemovalMode.PearlTrashOnly,
                wholeGroup: true,
                transferMemberships,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>"Keep all": the group is not shown again unless another copy joins it.</summary>
    public async Task<DuplicateActionResult> KeepAllAsync(
        string sha256,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? confirmedCopyIds = null)
    {
        var group = await groups.GetAsync(sha256, checkFiles: false, cancellationToken).ConfigureAwait(false);
        if (group is null)
        {
            return DuplicateActionResult.Refused(DuplicateRefusal.GroupNotFound, "These copies are no longer duplicates in the library.");
        }

        if (RefuseChangedGroup(group, confirmedCopyIds) is { } changed)
        {
            return changed;
        }

        await writeGate(() => new DuplicateActionStore(paths).DismissAsync(sha256, group.CopyCount, cancellationToken), cancellationToken).ConfigureAwait(false);
        await DiagnoseAsync(DiagnosticEventCodes.DuplicateGroupKept, DiagnosticSeverity.Info, $"All {group.CopyCount} copies of a duplicate group were kept.", null).ConfigureAwait(false);
        return new DuplicateActionResult(true, DuplicateRefusal.None, $"All {group.CopyCount} copies are kept.", [], []);
    }

    private static DuplicateActionResult? RefuseChangedGroup(DuplicateGroupView group, IReadOnlyCollection<string>? confirmedCopyIds)
        => confirmedCopyIds is null
           || group.Copies.Select(copy => copy.AssetId).ToHashSet(StringComparer.Ordinal).SetEquals(confirmedCopyIds)
            ? null
            : DuplicateActionResult.Refused(
                DuplicateRefusal.GroupChanged,
                $"The group has {group.CopyCount} copies now, not the {confirmedCopyIds.Count} that were shown.");

    private async Task<DuplicateActionResult> ExecuteAsync(
        DuplicateGroupView group,
        string keepAssetId,
        IReadOnlyList<string> removeAssetIds,
        Func<DuplicateCopyView, DuplicateRemovalMode> modeFor,
        bool wholeGroup,
        bool transferMemberships,
        CancellationToken cancellationToken)
    {
        var preparation = await PrepareAsync(group, keepAssetId, removeAssetIds, modeFor, wholeGroup, cancellationToken).ConfigureAwait(false);
        if (preparation.Result is { } refused)
        {
            await DiagnoseAsync(DiagnosticEventCodes.DuplicateActionRefused, DiagnosticSeverity.Warning, $"Duplicate action refused ({refused.Refusal}): {refused.Message}", null).ConfigureAwait(false);
            return refused with { LeftUnchanged = removeAssetIds };
        }

        var prepared = preparation.Prepared!;
        DuplicateActionResult? result = null;
        var incidents = new List<string>();
        var trashed = new List<string>();
        await writeGate(
                async () => result = await ApplyUnderLockAsync(prepared, transferMemberships, incidents, trashed, cancellationToken).ConfigureAwait(false),
                cancellationToken)
            .ConfigureAwait(false);
        var outcome = result!;

        foreach (var incident in incidents)
        {
            await DiagnoseAsync(DiagnosticEventCodes.DuplicateRecycleBinIncident, DiagnosticSeverity.Error, incident, null).ConfigureAwait(false);
        }

        // The same event Pearl Trash writes, for every asset (photo or movie) that went there.
        foreach (var assetId in trashed)
        {
            await DiagnoseAsync(DiagnosticEventCodes.AssetMovedToTrash, DiagnosticSeverity.Info, "Asset moved to Pearl Photos Trash.", assetId).ConfigureAwait(false);
        }

        foreach (var assetId in outcome.MovedToWindowsRecycleBin)
        {
            await DiagnoseAsync(DiagnosticEventCodes.DuplicateCopyMovedToWindowsRecycleBin, DiagnosticSeverity.Info, "Duplicate copy moved to the Windows Recycle Bin by the user's choice.", assetId).ConfigureAwait(false);
        }

        foreach (var assetId in outcome.MovedToPearlTrash)
        {
            await DiagnoseAsync(DiagnosticEventCodes.DuplicateCopyRemoved, DiagnosticSeverity.Info, "Duplicate copy moved to Pearl Trash; the file was not touched.", assetId).ConfigureAwait(false);
        }

        if (!outcome.Succeeded)
        {
            await DiagnoseAsync(DiagnosticEventCodes.DuplicateActionRefused, DiagnosticSeverity.Warning, $"Duplicate action stopped ({outcome.Refusal}): {outcome.Message}", null).ConfigureAwait(false);
        }

        return outcome;
    }

    private sealed record PreparedFile(string Path, FileFacts Facts);

    /// <param name="StillPath">The photo's path (also for a cloud-only copy, whose file is not read).</param>
    /// <param name="Still">Null for a cloud-only copy removed from Pearl only.</param>
    private sealed record PreparedRemoval(DuplicateCopyView Copy, DuplicateRemovalMode Mode, string StillPath, PreparedFile? Still, PreparedFile? Motion);

    private sealed record PreparedAction(string Sha256, DuplicateCopyView Keeper, PreparedFile KeeperStill, PreparedFile? KeeperMotion, IReadOnlyList<PreparedRemoval> Removals);

    private sealed record Preparation(PreparedAction? Prepared, DuplicateActionResult? Result);

    /// <summary>All checks that read files, outside the write lock: the catalog group as it is now, then SHA-256 now.</summary>
    private async Task<Preparation> PrepareAsync(
        DuplicateGroupView group,
        string keepAssetId,
        IReadOnlyList<string> removeAssetIds,
        Func<DuplicateCopyView, DuplicateRemovalMode> modeFor,
        bool wholeGroup,
        CancellationToken cancellationToken)
    {
        static Preparation Refuse(DuplicateRefusal refusal, string message) => new(null, DuplicateActionResult.Refused(refusal, message));

        var keeper = group.Copies.FirstOrDefault(copy => copy.AssetId == keepAssetId);
        var removed = removeAssetIds.Select(id => group.Copies.FirstOrDefault(copy => copy.AssetId == id)).ToList();
        if (keeper is null || removed.Count == 0 || removed.Any(copy => copy is null))
        {
            return Refuse(DuplicateRefusal.CopyNotInGroup, Strings.DuplicateRemoval_CopyNotInGroup);
        }

        if (removeAssetIds.Contains(keepAssetId, StringComparer.Ordinal))
        {
            return Refuse(DuplicateRefusal.KeeperIsRemoved, Strings.DuplicateRemoval_KeeperIsRemoved);
        }

        if (!keeper.IsRootAvailable)
        {
            return Refuse(DuplicateRefusal.KeeperUnavailable, "The copy to keep is in a folder that is not reachable now.");
        }

        if (keeper.FileExists != true)
        {
            return Refuse(DuplicateRefusal.KeeperMissing, "The copy to keep is not on disk.");
        }

        if (keeper.IsCloudOnly == true)
        {
            return Refuse(DuplicateRefusal.KeeperCloudOnly, "The copy to keep is only in the cloud (not on this PC).");
        }

        if (BusyRefusal(keeper, removed.Select(copy => copy!).ToList(), modeFor) is { } busy)
        {
            return new Preparation(null, busy);
        }

        var dvdMovies = new DvdMovieStore(paths);
        foreach (var copy in removed.Select(copy => copy!))
        {
            if (modeFor(copy) == DuplicateRemovalMode.WindowsRecycleBin && await dvdMovies.FindAsync(copy.AssetId, cancellationToken).ConfigureAwait(false) is not null)
            {
                return Refuse(DuplicateRefusal.DvdMovieInRecycleBin, Strings.DuplicateRemoval_DvdMovieNotToRecycleBin);
            }
        }

        foreach (var copy in removed.Select(copy => copy!))
        {
            var mode = modeFor(copy);
            if (copy.FileIdentity is { } copyIdentity && keeper.FileIdentity is { } keeperIdentity && FileIdentity.SameFile(copyIdentity, keeperIdentity))
            {
                return Refuse(DuplicateRefusal.SameFileAsKeeper, $"{copy.RelativePath} is the same file as the copy to keep, reached by another path. Nothing was changed.");
            }

            // D13: only a copy in the user's folder may be removed from Pearl without reading it.
            var cloudOnlyFromPearl = copy.IsCloudOnly == true && mode == DuplicateRemovalMode.PearlTrashOnly && copy.Location == DuplicateCopyLocation.LibraryFolder;
            if (copy.IsCloudOnly == true && copy.Location == DuplicateCopyLocation.PearlOriginals)
            {
                return Refuse(DuplicateRefusal.CopyCloudOnly, $"A copy in Pearl Originals ({copy.RelativePath}) is only in the cloud, so Pearl cannot check it is identical. Nothing was changed.");
            }

            var motion = DuplicateGroupService.CompareMotion(copy, keeper);
            var motionOk = copy.MotionFileSize is null ? !wholeGroup || keeper.MotionFileSize is null : motion is DuplicateMotionStatus.SameAsKeeper or DuplicateMotionStatus.NotChecked;
            if (!motionOk && !cloudOnlyFromPearl)
            {
                return Refuse(DuplicateRefusal.MotionDiffers, Strings.DuplicateRemoval_MoviesNotIdentical);
            }

            if (!copy.IsRootAvailable)
            {
                return Refuse(DuplicateRefusal.CopyUnavailable, $"A copy to remove ({copy.RelativePath}) is in a folder that is not reachable now.");
            }

            if (copy.FileExists != true)
            {
                return Refuse(DuplicateRefusal.CopyMissing, $"A copy to remove ({copy.RelativePath}) is not on disk.");
            }

            if (copy.IsCloudOnly == true && mode != DuplicateRemovalMode.PearlTrashOnly)
            {
                return Refuse(DuplicateRefusal.CopyCloudOnly, $"A copy to remove ({copy.RelativePath}) is only in the cloud; it can only be removed from Pearl.");
            }

            if (mode == DuplicateRemovalMode.WindowsRecycleBin)
            {
                if (copy.Location != DuplicateCopyLocation.LibraryFolder)
                {
                    return Refuse(DuplicateRefusal.RecycleBinOnlyForLibraryFolders, Strings.DuplicateRemoval_OriginalsGoToPearlTrash);
                }

                if (!copy.CanUseWindowsRecycleBin)
                {
                    return Refuse(DuplicateRefusal.RecycleBinUnavailable, copy.WindowsRecycleBinUnavailableReason ?? "The Windows Recycle Bin cannot take this file.");
                }
            }
        }

        // SHA-256 now: the kept copy first (and its movie), then every copy to remove.
        var keeperStill = await HashAsync(keeper.File, cancellationToken).ConfigureAwait(false);
        if (keeperStill is not { } keeperStillFile || keeperStillFile.Hash != group.Sha256)
        {
            return Refuse(DuplicateRefusal.KeeperChanged, "The copy to keep has changed on disk since it was checked. Nothing was changed.");
        }

        (PreparedFile File, string Hash)? keeperMotion = null;
        if (keeper.Motion is { } keeperMotionLocation)
        {
            keeperMotion = await HashAsync(keeperMotionLocation, cancellationToken).ConfigureAwait(false);
            if (keeperMotion is null)
            {
                return Refuse(DuplicateRefusal.MotionUnavailable, Strings.DuplicateRemoval_KeeperMovieUnreadable);
            }
        }

        var removals = new List<PreparedRemoval>();
        foreach (var copy in removed.Select(copy => copy!))
        {
            var mode = modeFor(copy);
            string stillPath;
            try
            {
                stillPath = copy.File.ResolveAbsolutePath(paths);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Refuse(DuplicateRefusal.CopyMissing, $"A copy to remove ({copy.RelativePath}) has a path Pearl cannot use.");
            }

            if (copy.IsCloudOnly == true && mode == DuplicateRemovalMode.PearlTrashOnly && copy.Location == DuplicateCopyLocation.LibraryFolder)
            {
                // D13: removed from Pearl only, without reading it (reading would download it). The file is not touched.
                removals.Add(new PreparedRemoval(copy, mode, stillPath, null, null));
                continue;
            }

            var still = await HashAsync(copy.File, cancellationToken).ConfigureAwait(false);
            if (still is not { } stillFile || stillFile.Hash != group.Sha256)
            {
                return Refuse(DuplicateRefusal.CopyChanged, $"A copy to remove ({copy.RelativePath}) is no longer identical to the copy to keep. Nothing was changed.");
            }

            PreparedFile? motionFile = null;
            if (copy.Motion is { } motionLocation)
            {
                var motion = await HashAsync(motionLocation, cancellationToken).ConfigureAwait(false);
                if (motion is null)
                {
                    return Refuse(DuplicateRefusal.MotionUnavailable, PearlText.Format(Strings.DuplicateRemoval_MovieUnreadable, copy.RelativePath));
                }

                if (keeperMotion is null || motion.Value.Hash != keeperMotion.Value.Hash)
                {
                    return Refuse(DuplicateRefusal.MotionDiffers, PearlText.Format(Strings.DuplicateRemoval_MovieNotIdentical, copy.RelativePath));
                }

                if (mode == DuplicateRemovalMode.WindowsRecycleBin && motionLocation.IsPearlOriginal)
                {
                    return Refuse(DuplicateRefusal.RecycleBinUnavailable, "The Live Photo movie of this copy is in Pearl Originals.");
                }

                motionFile = motion.Value.File;
            }

            removals.Add(new PreparedRemoval(copy, mode, stillPath, stillFile.File, motionFile));
        }

        return new Preparation(new PreparedAction(group.Sha256, keeper, keeperStillFile.File, keeperMotion?.File, removals), null);
    }

    /// <summary>
    /// Under the write lock: same files, no two paths to one file, same catalog rows; then the Recycle Bin, then one catalog
    /// transaction. Once a file has left its folder, cancellation no longer applies and that file is always recorded.
    /// </summary>
    private async Task<DuplicateActionResult> ApplyUnderLockAsync(
        PreparedAction action,
        bool transferMemberships,
        List<string> incidents,
        List<string> trashed,
        CancellationToken cancellationToken)
    {
        var unchangedAll = action.Removals.Select(removal => removal.Copy.AssetId).ToList();

        // A late move to the Recycle Bin may have started since the checks outside the lock.
        if (BusyRefusal(action.Keeper, action.Removals.Select(removal => removal.Copy).ToList(), copy => action.Removals.First(removal => removal.Copy.AssetId == copy.AssetId).Mode) is { } busy)
        {
            return busy with { LeftUnchanged = unchangedAll };
        }

        var keeperFiles = action.KeeperMotion is null ? new[] { action.KeeperStill } : new[] { action.KeeperStill, action.KeeperMotion };
        var removedFiles = action.Removals.SelectMany(removal => new[] { removal.Still, removal.Motion }.OfType<PreparedFile>()).ToList();
        foreach (var file in keeperFiles.Concat(removedFiles))
        {
            if (FileFacts.Read(file.Path) is not { } now || now.Length != file.Facts.Length || now.MtimeTicks != file.Facts.MtimeTicks)
            {
                return DuplicateActionResult.Refused(
                    keeperFiles.Contains(file) ? DuplicateRefusal.KeeperChanged : DuplicateRefusal.CopyChanged,
                    "A file changed while it was being checked. Nothing was changed.",
                    unchangedAll);
            }
        }

        if (CheckIdentities(action) is { } identityRefusal)
        {
            return identityRefusal with { LeftUnchanged = unchangedAll };
        }

        var store = new DuplicateActionStore(paths);
        try
        {
            await store.VerifyAsync(BuildPlan(action, action.Removals, new HashSet<string>(), transferMemberships), cancellationToken).ConfigureAwait(false);
        }
        catch (DuplicateCatalogChangedException ex)
        {
            return DuplicateActionResult.Refused(DuplicateRefusal.CatalogChanged, ex.Message, unchangedAll);
        }

        // Windows Recycle Bin first, one copy (photo and movie together) at a time; stop at the first copy not fully taken.
        var applied = new List<PreparedRemoval>();
        var recycledMotions = new HashSet<string>(StringComparer.Ordinal);
        var goneAssets = new List<string>();
        var stopReason = DuplicateRefusal.None;
        string? stopped = null;
        foreach (var removal in action.Removals.Where(removal => removal.Mode == DuplicateRemovalMode.WindowsRecycleBin))
        {
            var files = removal.Motion is null ? new[] { removal.StillPath } : new[] { removal.StillPath, removal.Motion.Path };
            var outcomes = Recycle(files);
            var still = outcomes[0];
            var motion = outcomes.Count > 1 ? outcomes[1] : null;
            var stillGone = still.Recycled || !File.Exists(removal.StillPath);
            var motionGone = motion is not null && (motion.Recycled || !File.Exists(removal.Motion!.Path));

            if (stillGone)
            {
                applied.Add(removal);
                goneAssets.Add(removal.Copy.AssetId);
            }

            if (motionGone)
            {
                recycledMotions.Add(removal.Copy.AssetId);
                goneAssets.Add(removal.Copy.MotionAssetId!);
            }

            // A time-out with a late result is judged when the Shell has finished (TrackLateResult), not now.
            foreach (var outcome in outcomes.Where(outcome => !outcome.Recycled && !File.Exists(outcome.Path) && outcome.LateResult is null))
            {
                incidents.Add($"{Path.GetFileName(outcome.Path)} ({removal.Copy.RelativePath}) left its folder but Windows did not confirm it is in the Recycle Bin ({outcome.Status}): {outcome.Reason}");
            }

            if (outcomes.Any(outcome => outcome.Status == RecycleStatus.GoneWithoutConfirmation))
            {
                stopReason = DuplicateRefusal.RecycleBinIncident;
                stopped = PearlText.Format(Strings.DuplicateRemoval_StoppedIncident, removal.Copy.RelativePath);
                break;
            }

            if (outcomes.Any(outcome => outcome.Status == RecycleStatus.TimedOut))
            {
                stopReason = DuplicateRefusal.RecycleBinTimedOut;
                stopped = PearlText.Format(Strings.DuplicateRemoval_StoppedTimedOut, removal.Copy.RelativePath, TimeoutText);
                if (outcomes.Select(outcome => outcome.LateResult).FirstOrDefault(late => late is not null) is { } late)
                {
                    TrackLateResult(removal, late);
                }

                break;
            }

            if (!still.Recycled || (motion is not null && !motion.Recycled))
            {
                stopReason = DuplicateRefusal.RecycleBinFailed;
                stopped = stillGone
                    ? PearlText.Format(Strings.DuplicateRemoval_StoppedMovieStayed, removal.Copy.RelativePath, motion?.Reason)
                    : $"{removal.Copy.RelativePath}: {still.Reason}";
                break;
            }
        }

        if (stopped is null)
        {
            applied.AddRange(action.Removals.Where(removal => removal.Mode == DuplicateRemovalMode.PearlTrashOnly));
        }

        var unchanged = unchangedAll.Except(applied.Select(removal => removal.Copy.AssetId)).ToList();
        if (applied.Count == 0 && goneAssets.Count == 0)
        {
            return DuplicateActionResult.Refused(
                stopReason == DuplicateRefusal.None ? DuplicateRefusal.RecycleBinFailed : stopReason,
                stopReason == DuplicateRefusal.RecycleBinTimedOut ? stopped! : PearlText.Format(Strings.DuplicateRemoval_NothingChangedReason, stopped),
                unchanged);
        }

        // From here the catalog must learn what happened to files that already left their folders, even if cancelled.
        var writeToken = goneAssets.Count > 0 ? CancellationToken.None : cancellationToken;
        var recycledIds = applied.Where(removal => removal.Mode == DuplicateRemovalMode.WindowsRecycleBin).Select(removal => removal.Copy.AssetId).ToList();
        DuplicateCatalogChange change;
        try
        {
            if (applied.Count == 0)
            {
                // Only a movie left (its photo stayed): record just that file.
                throw new DuplicateCatalogChangedException("Only part of a copy moved.");
            }

            change = await store.ApplyAsync(BuildPlan(action, applied, recycledMotions, transferMemberships), writeToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (goneAssets.Count > 0 && ex is not OutOfMemoryException)
        {
            var recorded = await TryMarkMissingAsync(store, goneAssets).ConfigureAwait(false);
            if (applied.Count > 0)
            {
                incidents.Add($"The catalog could not record a duplicate action after files moved to the Windows Recycle Bin: {ex.GetType().Name}: {ex.Message}");
            }

            return new DuplicateActionResult(
                false,
                stopReason == DuplicateRefusal.None ? DuplicateRefusal.CatalogUpdateFailed : stopReason,
                (recorded
                    ? Strings.DuplicateRemoval_RecordedMissing
                    : Strings.DuplicateRemoval_CouldNotRecord)
                + (stopped is null ? "" : " " + stopped),
                [],
                recycledIds)
            {
                LeftUnchanged = unchangedAll.Except(recycledIds).ToList()
            };
        }

        trashed.AddRange(change.MovedToPearlTrash);
        var toPearlTrash = applied.Where(removal => removal.Mode == DuplicateRemovalMode.PearlTrashOnly).Select(removal => removal.Copy.AssetId).ToList();
        return stopped is null
            ? new DuplicateActionResult(true, DuplicateRefusal.None, Summary(toPearlTrash.Count, recycledIds.Count), toPearlTrash, recycledIds, change.FavoritesTransferred, change.AlbumMembershipsTransferred)
            : new DuplicateActionResult(
                false,
                stopReason,
                // The screen shows what follows "Stopped: " (DuplicateRemoval_StoppedReason, in the language shown).
                $"{Summary(toPearlTrash.Count, recycledIds.Count)} {PearlText.Format(Strings.DuplicateRemoval_StoppedReason, stopped)}",
                toPearlTrash,
                recycledIds,
                change.FavoritesTransferred,
                change.AlbumMembershipsTransferred)
            {
                LeftUnchanged = unchanged
            };
    }

    private static string TimeoutText
        => OperatingSystem.IsWindows()
            ? PearlText.Format(Strings.DuplicateRemoval_TimeoutMinutes, WindowsRecycleBin.DefaultTimeout.TotalMinutes)
            : Strings.DuplicateRemoval_TimeLimit;

    /// <summary>
    /// While an earlier move to the Windows Recycle Bin of this library is still running, no copy goes to the Recycle Bin,
    /// and the copies it involves can be neither kept nor removed.
    /// </summary>
    private DuplicateActionResult? BusyRefusal(DuplicateCopyView keeper, IReadOnlyList<DuplicateCopyView> removed, Func<DuplicateCopyView, DuplicateRemovalMode> modeFor)
    {
        if (!PendingRecycleOperations.HasPending(paths))
        {
            return null;
        }

        bool Involved(DuplicateCopyView copy)
            => PendingRecycleOperations.Involves(paths, copy.AssetId) || (copy.MotionAssetId is { } motion && PendingRecycleOperations.Involves(paths, motion));

        return Involved(keeper) || removed.Any(Involved) || removed.Any(copy => modeFor(copy) == DuplicateRemovalMode.WindowsRecycleBin)
            ? DuplicateActionResult.Refused(DuplicateRefusal.RecycleBinBusy, PendingRecycleOperations.BusyMessage + " Nothing was changed.")
            : null;
    }

    /// <summary>
    /// The Shell kept working after the time limit: when it finishes, files that left their folders are recorded as missing
    /// (under the write lock) and the outcome goes to Diagnostics.
    /// </summary>
    private void TrackLateResult(PreparedRemoval removal, Task<IReadOnlyList<RecycleOutcome>> late)
    {
        var files = new List<(string Path, string AssetId)> { (removal.StillPath, removal.Copy.AssetId) };
        if (removal.Motion is not null && removal.Copy.MotionAssetId is { } motionId)
        {
            files.Add((removal.Motion.Path, motionId));
        }

        PendingRecycleOperations.Track(paths, files.Select(file => file.AssetId), late, async outcomes =>
        {
            var gone = files.Where(file => !File.Exists(file.Path)).Select(file => file.AssetId).ToList();
            if (gone.Count > 0)
            {
                await writeGate(() => new DuplicateActionStore(paths).MarkMissingAsync(gone, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
            }

            foreach (var outcome in outcomes)
            {
                var assetId = files.FirstOrDefault(file => string.Equals(file.Path, outcome.Path, StringComparison.OrdinalIgnoreCase)).AssetId;
                var (code, severity, message) = outcome.Status switch
                {
                    RecycleStatus.Recycled => (DiagnosticEventCodes.DuplicateCopyMovedToWindowsRecycleBin, DiagnosticSeverity.Info, "A late move to the Windows Recycle Bin finished; the file is there and recorded as missing."),
                    RecycleStatus.NotMoved when File.Exists(outcome.Path) => (DiagnosticEventCodes.DuplicateActionRefused, DiagnosticSeverity.Warning, $"A late move to the Windows Recycle Bin finished without moving the file: {outcome.Reason}"),
                    _ => (DiagnosticEventCodes.DuplicateRecycleBinIncident, DiagnosticSeverity.Error, $"A late move to the Windows Recycle Bin finished, but Windows did not confirm the file is there ({outcome.Status}): {outcome.Reason}")
                };
                await DiagnoseAsync(code, severity, message, assetId).ConfigureAwait(false);
            }
        });
    }

    /// <summary>The Recycle Bin call, never throwing: an error is reported per file by what is on disk afterwards.</summary>
    private IReadOnlyList<RecycleOutcome> Recycle(IReadOnlyList<string> files)
    {
        string? error = null;
        try
        {
            var outcomes = recycleBin.MoveToRecycleBin(files);
            if (outcomes.Count == files.Count)
            {
                return outcomes;
            }

            error = Strings.DuplicateRemoval_RecycleGaveNoResult;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = PearlText.Format(Strings.DuplicateRemoval_RecycleFailed, ex.Message);
        }

        return files.Select(file => File.Exists(file)
                ? new RecycleOutcome(file, RecycleStatus.NotMoved, error)
                : new RecycleOutcome(file, RecycleStatus.GoneWithoutConfirmation, error))
            .ToList();
    }

    /// <summary>
    /// No copy to remove may be the kept file (or its movie) through another path, and no two copies to remove may be one
    /// file; when an identity cannot be read, the action is refused.
    /// </summary>
    private static DuplicateActionResult? CheckIdentities(PreparedAction action)
    {
        // Compared pairwise with FileIdentity.SameFile: the same file may come back in the short or the full form.
        var seen = new List<FileIdentity>();
        foreach (var file in action.KeeperMotion is null ? new[] { action.KeeperStill } : new[] { action.KeeperStill, action.KeeperMotion })
        {
            if (FileSystemLinks.TryGetIdentity(file.Path) is not { } id)
            {
                return DuplicateActionResult.Refused(DuplicateRefusal.FileIdentityUnknown, "Pearl cannot confirm which file the copy to keep really is (a link or share it cannot resolve). Nothing was changed.");
            }

            seen.Add(id);
        }

        foreach (var removal in action.Removals)
        {
            var files = removal.Motion is null ? new[] { removal.StillPath } : new[] { removal.StillPath, removal.Motion.Path };
            foreach (var file in files)
            {
                if (FileSystemLinks.TryGetIdentity(file) is not { } id)
                {
                    return DuplicateActionResult.Refused(DuplicateRefusal.FileIdentityUnknown, $"Pearl cannot confirm which file {removal.Copy.RelativePath} really is (a link or share it cannot resolve). Nothing was changed.");
                }

                if (seen.Any(other => FileIdentity.SameFile(other, id)))
                {
                    return DuplicateActionResult.Refused(DuplicateRefusal.SameFileAsKeeper, $"{removal.Copy.RelativePath} is the same file as the copy to keep (or another copy here), reached by another path. Nothing was changed.");
                }

                seen.Add(id);
            }
        }

        return null;
    }

    private static async Task<bool> TryMarkMissingAsync(DuplicateActionStore store, IReadOnlyCollection<string> assetIds)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await store.MarkMissingAsync(assetIds, CancellationToken.None).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException)
            {
                await Task.Delay(250 * (attempt + 1), CancellationToken.None).ConfigureAwait(false);
            }
        }

        return false;
    }

    private static DuplicateActionPlan BuildPlan(PreparedAction action, IReadOnlyList<PreparedRemoval> removals, IReadOnlySet<string> recycledMotions, bool transferMemberships)
        => new(
            action.Sha256,
            action.Keeper.AssetId,
            action.Keeper.MotionAssetId,
            removals.Select(removal => new DuplicateRemoval(
                    removal.Copy.AssetId,
                    removal.Copy.MotionAssetId,
                    removal.Mode,
                    MotionRecycled: recycledMotions.Contains(removal.Copy.AssetId)))
                .ToList(),
            transferMemberships);

    private static string Summary(int pearlTrash, int recycleBin)
        => (pearlTrash, recycleBin) switch
        {
            // Shown when a move to the Recycle Bin went wrong part-way (the screen quotes the whole message).
            (0, 0) => Strings.DuplicateRemoval_SummaryNone,
            (> 0, 0) => PearlText.Plural(Strings.DuplicateRemoval_SummaryToPearlTrash, pearlTrash),
            (0, > 0) => PearlText.Plural(Strings.DuplicateRemoval_SummaryToRecycleBin, recycleBin),
            _ => PearlText.Format(Strings.DuplicateRemoval_SummaryBoth, pearlTrash, recycleBin)
        };

    private async Task<(PreparedFile File, string Hash)?> HashAsync(DuplicateFileLocation location, CancellationToken cancellationToken)
    {
        string path;
        try
        {
            path = location.ResolveAbsolutePath(paths);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }

        if (FileFacts.Read(path) is not { } before || before.IsCloudOnly)
        {
            return null;
        }

        string hash;
        try
        {
            hash = await FileContentHasher.ComputeSha256Async(path, yieldToInput: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (FileFacts.Read(path) is not { } after || after.Length != before.Length || after.MtimeTicks != before.MtimeTicks)
        {
            return null;
        }

        return (new PreparedFile(path, before), hash);
    }

    private async Task DiagnoseAsync(string code, DiagnosticSeverity severity, string message, string? assetId)
    {
        try
        {
            await new DiagnosticEventRepository(paths).AddAsync(new DiagnosticEvent(
                    AssetId.New().Value,
                    severity,
                    DiagnosticModules.Trash,
                    code,
                    message,
                    DateTimeOffset.UtcNow,
                    AssetId: assetId))
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            // Diagnostics are best effort; the action itself is already recorded in the catalog.
        }
    }
}
