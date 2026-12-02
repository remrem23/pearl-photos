using PearlPhotos.Core;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Import;

/// <summary>
/// How a scan that saves as it goes runs (T73b). <paramref name="RecheckUnchanged"/>: also read folders already read in
/// full whose count didn't change (the quiet background check); with <paramref name="RecheckReadBeforeUtc"/>, only those
/// last read before it, so a check cut short goes on where it stopped. <paramref name="ReadUntilUtc"/>: start no folder
/// after this, so a time limit ends with what was saved instead of nothing; <paramref name="ReadFor"/>: the same, counted
/// from the scan's start (a step of a longer read). Each scan reads at least one folder, so steps always move on.
/// </summary>
public sealed record IPhoneRememberOptions(
    bool RecheckUnchanged = false,
    DateTimeOffset? ReadUntilUtc = null,
    DateTimeOffset? RecheckReadBeforeUtc = null,
    TimeSpan? ReadFor = null,
    bool AcceptShortListing = false,
    DateTimeOffset? FreshSinceUtc = null);

/// <summary>
/// A scan that never loses what it read (T73b, D22: "14 000 files in half an hour, the cable moved, all gone"). It reads
/// the iPhone folder by folder, newest month first, and saves each folder in the library's iPhone memory as soon as it
/// is read; a pulled cable, a lock, a time limit or a closed Pearl leave everything read before. On the next connection
/// it lists the ids of every folder (cheap: T73a, 6 s on the 15 Pro), compares each folder's count with the saved one,
/// and reads again only the newest month, the folders whose count changed and those not read in full yet. The list it
/// returns is everything saved for this iPhone, planned as usual (new, in library, unsure), even after an interruption.
/// Read only, as every scan: listings and property reads.
/// </summary>
public sealed class IPhoneRememberingScanner
{
    public const string PhaseListing = "Listing";
    public const string PhaseReading = "Reading";
    public const string PhaseRechecking = "Rechecking";

    private readonly IWpdPortableDeviceApi? api;
    private readonly WpdOperationProgress? progress;
    private readonly IIPhoneImportPlanner importPlanner;
    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly TimeProvider timeProvider;

    /// <param name="api">The iPhone's WPD; null for a scanner that only plans saved lists (<see cref="PlanSavedAsync"/>).</param>
    public IPhoneRememberingScanner(
        IWpdPortableDeviceApi? api,
        WpdOperationProgress? progress = null,
        IIPhoneImportPlanner? importPlanner = null,
        ISupportedMediaTypePolicy? mediaTypePolicy = null,
        TimeProvider? timeProvider = null)
    {
        this.api = api;
        this.progress = progress;
        this.importPlanner = importPlanner ?? new IPhoneImportPlanner();
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public IPhoneRememberOptions Options { get; set; } = new();

    /// <summary>
    /// Reads what is needed and returns everything saved for this iPhone as a planned session; null when the iPhone shows
    /// no photo folder at all (locked, or empty: the whole-device scan then says which, as before).
    /// </summary>
    public async Task<IPhoneMediaScanResult?> ScanAsync(LibraryPaths libraryPaths, IPhoneDeviceView device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        ArgumentNullException.ThrowIfNull(device);
        var api = this.api ?? throw new InvalidOperationException("This scanner only plans saved lists.");

        var startedAt = timeProvider.GetUtcNow();
        var store = new IPhoneMemoryStore(libraryPaths);
        IPhoneKnownDevice? known = null;
        var termination = IPhoneScanTerminationReasons.Exhausted;
        string? stopMessage = null;
        int foldersTotal = 0, objectsTotal = 0;
        var allRead = false;
        try
        {
            var devices = await api.ListDevicesAsync(cancellationToken).ConfigureAwait(false);
            var wpdDevice = WpdDeviceMatcher.FindBestDevice(devices, device.DeviceId, device.DisplayName)
                ?? throw new WpdPortableDeviceException(DiagnosticEventCodes.IPhoneWpdDeviceDisconnected, "Windows doesn't show the iPhone.");
            using var session = api.OpenScanSession(wpdDevice.DeviceId);

            progress?.Folders(PhaseListing, 0, 0, 0, 0);
            var folders = (await session.ListPhotoFoldersAsync(cancellationToken).ConfigureAwait(false))
                .OrderByDescending(folder => folder.Path, StringComparer.Ordinal)
                .ToList();
            if (folders.Count == 0)
            {
                // A known iPhone that shows no photo folder is locked (iOS shows an empty storage then): its saved list
                // stays, and the scan goes on once it is unlocked. An unknown one gets the whole-device scan's words.
                if (await store.FindDeviceAsync(device.DeviceId, cancellationToken).ConfigureAwait(false) is not { } locked
                    || (await store.ListFilesAsync(locked.Id, cancellationToken: cancellationToken).ConfigureAwait(false)).Count == 0)
                {
                    return null;
                }

                known = locked;
                termination = IPhoneScanTerminationReasons.AccessDenied;
                stopMessage = LockedMessage;
                return await PlanAsync(libraryPaths, device, store, known, startedAt, termination, stopMessage, false, 0, 0).ConfigureAwait(false);
            }

            var ids = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var folder in folders)
            {
                ids[folder.Path] = await session.ListIdsAsync(folder, cancellationToken).ConfigureAwait(false);
            }

            var counts = ids.ToDictionary(pair => pair.Key, pair => pair.Value.Count, StringComparer.Ordinal);

            // A listing with real objects outside it is short for this whole connection (T73c), also inside the folders it
            // shows (3 files of 999): nothing from it is saved, or saved files would look deleted.
            var listed = folders.Select(folder => folder.ObjectId).Concat(ids.Values.SelectMany(list => list)).ToList();
            var outside = IPhoneListingNumbers.OutsideOf(listed);
            var shortListing = outside.Count > 0 && await session.AnyMissingFromListingAsync(outside, cancellationToken).ConfigureAwait(false);
            if (shortListing && !Options.AcceptShortListing)
            {
                known = await store.FindDeviceAsync(device.DeviceId, cancellationToken).ConfigureAwait(false);
                return await PlanAsync(libraryPaths, device, store, known, startedAt, IPhoneScanTerminationReasons.ListedPartly, ListedPartlyMessage, false, 0, 0).ConfigureAwait(false);
            }

            if (await store.FindDeviceAsync(device.DeviceId, cancellationToken).ConfigureAwait(false) is null
                && await store.FindByListingAsync(device.Model, counts, cancellationToken).ConfigureAwait(false) is { } same)
            {
                // Not known by its device hash, but its model and its folders are a saved iPhone's: the same one.
                await store.RekeyAsync(same.Id, device.DeviceId, cancellationToken).ConfigureAwait(false);
            }

            known = await store.BeginVisitAsync(device.DeviceId, device.DisplayName, device.Model, startedAt, cancellationToken).ConfigureAwait(false);
            foldersTotal = folders.Count;
            objectsTotal = ids.Values.Sum(list => list.Count);
            // Without a number to check, nothing says a month left out is gone: it stays marked. That alone isn't a short
            // listing: nothing asks to plug in again, and what is shown is read as usual.
            await store.SaveListingAsync(known.Id, counts, timeProvider.GetUtcNow(), cancellationToken, shortListing || !IPhoneListingNumbers.HasNumbers(listed)).ConfigureAwait(false);
            var saved = (await store.ListFoldersAsync(known.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(folder => folder.Path, StringComparer.Ordinal);
            // Pearl has seen more on this iPhone than it shows now: no file is taken for deleted. What it shows is read as usual.
            // From a short listing, or one that can't be checked, the rest stays in the list, marked and not importable, until it
            // shows again or is forgotten (T73c). A whole listing simply doesn't have that month any more: it leaves the screen,
            // its rows stay (T77).
            var filesPerFolder = (await store.ListFilesAsync(known.Id, cancellationToken: cancellationToken).ConfigureAwait(false))
                .GroupBy(file => file.Facts.FolderPath, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

            // The newest month always (new photos land there), then what isn't read in full, and a month last read before it
            // ended, once; the rest only when asked.
            var newest = folders[0].Path;
            // T133: a month read in full by an earlier step of this same check is not read again: before, every step began
            // with the newest month (and the months read before they ended), and a large one ate each step's time, so a
            // check of 14 000 files ended "partly read" step after step.
            bool ReadInThisCheck(string path) => Options.FreshSinceUtc is { } since && saved[path].IsRead && saved[path].ReadAtUtc is { } readAt && readAt >= since;
            bool MustRead(string path) => !ReadInThisCheck(path) && (path == newest || !saved[path].IsRead || WasReadBeforeItsMonthEnded(path, saved[path].ReadAtUtc));
            var toRead = folders.Where(folder => MustRead(folder.Path)).ToList();
            var read = new HashSet<string>(folders.Where(folder => !MustRead(folder.Path)).Select(folder => folder.Path), StringComparer.Ordinal);
            if (Options.RecheckUnchanged)
            {
                toRead.AddRange(folders.Where(folder => !toRead.Contains(folder)
                                                        && (Options.RecheckReadBeforeUtc is not { } before || saved[folder.Path].ReadAtUtc is not { } readAt || readAt < before)));
            }

            var filesToRead = toRead.Sum(folder => ids[folder.Path].Count);
            var filesReadNow = 0;
            var readNow = 0;
            Report(PhaseReading);
            var deadline = Options.ReadFor is { } readFor ? startedAt + readFor : (DateTimeOffset?)null;
            if (Options.ReadUntilUtc is { } until && (deadline is null || until < deadline))
            {
                deadline = until;
            }

            foreach (var folder in toRead)
            {
                if (readNow > 0 && deadline is { } stopAt && timeProvider.GetUtcNow() >= stopAt)
                {
                    termination = IPhoneScanTerminationReasons.TimedOut;
                    stopMessage = "The scan reached its time limit. Everything read so far is saved; the next scan goes on from here.";
                    break;
                }

                var rechecking = read.Contains(folder.Path);
                var objects = await session.ReadObjectsAsync(folder, ids[folder.Path], cancellationToken).ConfigureAwait(false);
                var unreadable = objects.Count(info => !info.IsReadable);
                var facts = new List<IPhoneFileFacts>();
                foreach (var info in objects.Where(info => info.IsReadable && WpdIPhoneMediaEnumerator.IsMediaCandidate(info, mediaTypePolicy)))
                {
                    facts.Add(ToFacts(folder.Path, info));
                }

                var result = await store.SaveFolderAsync(
                    known.Id,
                    folder.Path,
                    facts,
                    ids[folder.Path].Count - unreadable,
                    timeProvider.GetUtcNow(),
                    cancellationToken,
                    // From a short listing a folder can show 3 of its 999: nothing is taken for gone, and it isn't "read".
                    ids[folder.Path].Count + (shortListing ? 1 : 0)).ConfigureAwait(false);
                filesPerFolder[folder.Path] = result.Files;
                read.Add(folder.Path);
                readNow++;
                filesReadNow += ids[folder.Path].Count;
                Report(rechecking ? PhaseRechecking : PhaseReading);
            }

            allRead = folders.All(folder => read.Contains(folder.Path));
            if (shortListing && termination == IPhoneScanTerminationReasons.Exhausted)
            {
                // Asked to go on all the same (plugging in again gave the same): what it showed, said to be only that.
                termination = IPhoneScanTerminationReasons.ListedPartly;
                stopMessage = ShownPartMessage;
            }

            void Report(string phase)
                => progress?.Folders(phase, read.Count, foldersTotal, filesPerFolder.Values.Sum(), objectsTotal, filesToRead, filesReadNow, toRead.Count, readNow);
        }
        catch (WpdPortableDeviceException ex)
        {
            termination = ex.ErrorCode == DiagnosticEventCodes.IPhoneWpdAccessDenied
                ? IPhoneScanTerminationReasons.AccessDenied
                : IPhoneScanTerminationReasons.DeviceDisconnected;
            stopMessage = termination == IPhoneScanTerminationReasons.AccessDenied
                ? LockedMessage
                : "The iPhone was disconnected. Everything read so far is saved; plug it in and the scan goes on from here.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            termination = IPhoneScanTerminationReasons.Cancelled;
            stopMessage = "The scan was stopped. Everything read so far is saved.";
        }

        if (known is null)
        {
            if (termination == IPhoneScanTerminationReasons.Exhausted)
            {
                return null;
            }

            known = await store.FindDeviceAsync(device.DeviceId, CancellationToken.None).ConfigureAwait(false);
        }

        return await PlanAsync(libraryPaths, device, store, known, startedAt, termination, stopMessage, allRead, objectsTotal, foldersTotal).ConfigureAwait(false);
    }

    /// <summary>
    /// Photos go on landing in a month until it ends, and one deleted meanwhile keeps its count the same. So a month is read
    /// once more after it ended; a day later, as the iPhone's folders go by its own time zone. Folders not named by month: no.
    /// </summary>
    internal static bool WasReadBeforeItsMonthEnded(string folderPath, DateTimeOffset? readAtUtc)
    {
        var name = folderPath[(folderPath.LastIndexOf('/') + 1)..];
        return readAtUtc is { } readAt
               && name.Length >= 6
               && int.TryParse(name.AsSpan(0, 4), out var year) && year is >= 2000 and < 3000
               && int.TryParse(name.AsSpan(4, 2), out var month) && month is >= 1 and <= 12
               && readAt < new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1).AddDays(1);
    }

    /// <summary>What a scan says when the listing leaves out objects that exist.</summary>
    public const string ListedPartlyMessage = "It looks like your iPhone showed only part of its photos just now. Nothing was lost: unplug it, wait a few seconds and plug it in again, and Pearl goes on.";

    /// <summary>What a scan says when it shows what a short listing gave, after plugging in again didn't help.</summary>
    public const string ShownPartMessage = "Your iPhone showed only part of its photos again. Here is what it showed; what it didn't show isn't taken for deleted. You can import from this list, or plug it in again later.";

    /// <summary>What a scan says when the iPhone locks, or shows nothing because it is locked.</summary>
    public const string LockedMessage = "The iPhone is locked or stopped trusting this computer. Everything read so far is saved; unlock it and the scan goes on from here.";

    /// <summary>Everything saved for this iPhone, whatever stopped the read, planned: never "nothing found" after an interruption.</summary>
    private async Task<IPhoneMediaScanResult> PlanAsync(
        LibraryPaths libraryPaths,
        IPhoneDeviceView device,
        IPhoneMemoryStore store,
        IPhoneKnownDevice? known,
        DateTimeOffset startedAt,
        string termination,
        string? stopMessage,
        bool allRead,
        int objectsTotal,
        int foldersTotal)
    {
        if (known is not null)
        {
            await store.TouchAsync(known.Id, timeProvider.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
        }

        var files = known is null ? [] : await store.ListFilesAsync(known.Id, cancellationToken: CancellationToken.None).ConfigureAwait(false);
        var hidden = known is null ? [] : await HiddenFoldersAsync(store, known.Id, CancellationToken.None).ConfigureAwait(false);
        var candidates = files.Select(file => ToCandidate(device, file, hidden)).ToArray();
        var completed = allRead && termination == IPhoneScanTerminationReasons.Exhausted;
        var raw = new IPhoneMediaScanResult(
            ScanId: AssetId.New().Value,
            Device: device,
            StartedAtUtc: startedAt,
            FinishedAtUtc: timeProvider.GetUtcNow(),
            Candidates: candidates,
            Warnings: stopMessage is null
                ? []
                : [new IPhoneMediaScanWarning(DiagnosticEventCodes.IPhoneWpdEnumerationPartial, stopMessage, Strings.IPhoneHelper_ScanGoesOn)],
            UserMessage: stopMessage ?? Strings.IPhoneHelper_ScanCompleted,
            BackendName: "WPD",
            ScanStatus: completed ? IPhoneMediaScanStatuses.Completed : IPhoneMediaScanStatuses.Partial,
            IsFreshScan: true,
            ObjectsVisited: objectsTotal,
            FoldersVisited: foldersTotal,
            TerminationReason: termination);
        var planned = await importPlanner.PlanAsync(libraryPaths, raw, CancellationToken.None).ConfigureAwait(false);
        return stopMessage is null ? planned : planned with { UserMessage = stopMessage };
    }

    /// <summary>
    /// Everything saved for this iPhone as a planned session, without asking the iPhone anything (T73b): what a known
    /// iPhone shows at once, before its check, and after Pearl restarts. Null when nothing was saved for it.
    /// </summary>
    public async Task<IPhoneMediaScanResult?> PlanSavedAsync(LibraryPaths libraryPaths, IPhoneDeviceView device, CancellationToken cancellationToken = default)
    {
        var store = new IPhoneMemoryStore(libraryPaths);
        if (await store.FindDeviceAsync(device.DeviceId, cancellationToken).ConfigureAwait(false) is not { } known)
        {
            return null;
        }

        var files = await store.ListFilesAsync(known.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (files.Count == 0)
        {
            return null;
        }

        var folders = await store.ListFoldersAsync(known.Id, cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        var hidden = folders.Where(folder => folder.MissingSinceUtc is not null).Select(folder => folder.Path).ToHashSet(StringComparer.Ordinal);
        var raw = new IPhoneMediaScanResult(
            ScanId: AssetId.New().Value,
            Device: device,
            StartedAtUtc: now,
            FinishedAtUtc: now,
            Candidates: files.Select(file => ToCandidate(device, file, hidden)).ToArray(),
            Warnings: [],
            UserMessage: Strings.IPhoneHelper_SavedList,
            BackendName: "Saved",
            ScanStatus: folders.All(folder => folder.IsRead || folder.MissingSinceUtc is not null || folder.AbsentSinceUtc is not null) ? IPhoneMediaScanStatuses.Completed : IPhoneMediaScanStatuses.Partial,
            IsFreshScan: false,
            ObjectsVisited: folders.Sum(folder => folder.ChildCount ?? 0),
            FoldersVisited: folders.Count,
            TerminationReason: IPhoneScanTerminationReasons.Exhausted);
        return await importPlanner.PlanAsync(libraryPaths, raw, cancellationToken).ConfigureAwait(false);
    }

    private IPhoneFileFacts ToFacts(string folderPath, WpdObjectInfo info)
    {
        var name = info.OriginalFilename ?? info.Name;
        return new IPhoneFileFacts(
            folderPath,
            name,
            info.Size,
            info.CreatedAtUtc,
            info.ModifiedAtUtc,
            mediaTypePolicy.GetMediaTypeGuess(mediaTypePolicy.NormalizeExtension(name)).ToString(),
            info.ObjectId);
    }

    private static async Task<HashSet<string>> HiddenFoldersAsync(IPhoneMemoryStore store, string deviceId, CancellationToken cancellationToken)
        => (await store.ListFoldersAsync(deviceId, cancellationToken).ConfigureAwait(false))
            .Where(folder => folder.MissingSinceUtc is not null)
            .Select(folder => folder.Path)
            .ToHashSet(StringComparer.Ordinal);

    private IPhoneMediaCandidate ToCandidate(IPhoneDeviceView device, IPhoneKnownFile file, IReadOnlySet<string> hiddenFolders)
    {
        var facts = file.Facts;
        var extension = mediaTypePolicy.NormalizeExtension(facts.Name);
        // The object number it had when last read: after a reconnect it may name another file, so an import and a
        // thumbnail check it by folder, name, size and date first, and find the file in its folder when it doesn't (T75).
        var objectId = facts.ObjectId;
        return new IPhoneMediaCandidate(
            CandidateId: AssetId.New().Value,
            DeviceId: device.DeviceId,
            DeviceDisplayName: device.DisplayName,
            OriginalFilename: facts.Name,
            Extension: extension,
            MediaTypeGuess: mediaTypePolicy.GetMediaTypeGuess(extension),
            FastFingerprint: string.Empty,
            PlanningStatus: IPhoneMediaPlanningStatus.Unknown,
            // A file of a folder the iPhone doesn't show can't be read now: it isn't ticked or imported, only listed.
            AccessStatus: hiddenFolders.Contains(facts.FolderPath) ? IPhoneMediaAccessStatus.Inaccessible : IPhoneMediaAccessStatus.Readable,
            SourceObjectId: objectId,
            SourcePath: objectId,
            ParentPath: facts.FolderPath,
            FileSize: facts.Size,
            CreatedAtUtc: facts.CreatedAtUtc,
            ModifiedAtUtc: facts.ModifiedAtUtc);
    }
}
