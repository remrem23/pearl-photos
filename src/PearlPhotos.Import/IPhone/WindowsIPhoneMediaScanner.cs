using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Import;

public sealed class WindowsIPhoneMediaScanner : IIPhoneMediaScanner
{
    private readonly IIPhoneDeviceDetector deviceDetector;
    private readonly IWindowsIPhoneMediaEnumerator mediaEnumerator;
    private readonly IIPhoneImportPlanner importPlanner;
    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly TimeProvider timeProvider;
    private readonly IPhoneRememberingScanner? rememberingScanner;

    /// <param name="rememberingScanner">
    /// A scan that saves folder by folder and reads again only what changed (T73b); the whole-device scan stays for
    /// devices that show no photo folder (locked, empty) and backends that can't read folder by folder.
    /// </param>
    public WindowsIPhoneMediaScanner(
        IIPhoneDeviceDetector? deviceDetector = null,
        IWindowsIPhoneMediaEnumerator? mediaEnumerator = null,
        IIPhoneImportPlanner? importPlanner = null,
        ISupportedMediaTypePolicy? mediaTypePolicy = null,
        TimeProvider? timeProvider = null,
        IPhoneRememberingScanner? rememberingScanner = null)
    {
        this.rememberingScanner = rememberingScanner;
        this.deviceDetector = deviceDetector ?? new WindowsIPhoneDeviceDetector();
        this.mediaEnumerator = mediaEnumerator ?? new WindowsIPhoneMediaEnumerator();
        this.importPlanner = importPlanner ?? new IPhoneImportPlanner();
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The scan that saves as it goes, when there is one (T73b): its options are set per scan.</summary>
    public IPhoneRememberingScanner? RememberingScanner => rememberingScanner;

    public async Task<IPhoneMediaScanResult> ScanFirstAvailableAsync(
        LibraryPaths libraryPaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);

        var detection = await deviceDetector.DetectAsync(cancellationToken).ConfigureAwait(false);
        var device = detection.Devices.FirstOrDefault(device =>
            device.AccessStatus is IPhoneDeviceAccessStatus.Accessible
                or IPhoneDeviceAccessStatus.Connected
                or IPhoneDeviceAccessStatus.Unknown);

        if (device is null)
        {
            return IPhoneMediaScanResult.NoDevice(detection.DetectedAtUtc);
        }

        return await ScanAsync(libraryPaths, device, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IPhoneMediaScanResult> ScanAsync(
        LibraryPaths libraryPaths,
        IPhoneDeviceView device,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        ArgumentNullException.ThrowIfNull(device);

        var startedAtUtc = timeProvider.GetUtcNow();
        var scanId = AssetId.New().Value;
        if (device.AccessStatus is IPhoneDeviceAccessStatus.Locked
            or IPhoneDeviceAccessStatus.NotTrusted
            or IPhoneDeviceAccessStatus.Error
            or IPhoneDeviceAccessStatus.NotConnected)
        {
            return new IPhoneMediaScanResult(
                ScanId: scanId,
                Device: device,
                StartedAtUtc: startedAtUtc,
                FinishedAtUtc: timeProvider.GetUtcNow(),
                Candidates: Array.Empty<IPhoneMediaCandidate>(),
                Warnings:
                [
                    new IPhoneMediaScanWarning(
                        DiagnosticEventCodes.IPhoneMediaAccessUnavailable,
                        device.UserMessage,
                        device.RecommendedAction)
                ],
                UserMessage: device.UserMessage,
                BackendName: device.BackendKind.ToString(),
                ScanStatus: IPhoneMediaScanStatuses.Failed,
                TerminationReason: device.AccessStatus is IPhoneDeviceAccessStatus.Locked or IPhoneDeviceAccessStatus.NotTrusted
                    ? IPhoneScanTerminationReasons.AccessDenied
                    : IPhoneScanTerminationReasons.BackendUnavailable,
                IsFreshScan: true);
        }

        if (rememberingScanner is not null)
        {
            try
            {
                if (await rememberingScanner.ScanAsync(libraryPaths, device, cancellationToken).ConfigureAwait(false) is { } remembered)
                {
                    return remembered;
                }
            }
            catch (NotSupportedException)
            {
                // This backend reads the whole device at once.
            }
        }

        var enumeration = await mediaEnumerator.ListMediaObjectsAsync(device, cancellationToken).ConfigureAwait(false);
        if (!enumeration.IsAvailable)
        {
            if (enumeration.TerminationReason == IPhoneScanTerminationReasons.AccessDenied)
            {
                // Detection can only say "connected"; the scan is what learns the iPhone is locked or not trusted (T58).
                device = device with
                {
                    AccessStatus = IPhoneDeviceAccessStatus.Locked,
                    IsAccessible = false,
                    UserMessage = IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.Locked),
                    RecommendedAction = IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.Locked)
                };
            }

            return new IPhoneMediaScanResult(
                ScanId: scanId,
                Device: device,
                StartedAtUtc: startedAtUtc,
                FinishedAtUtc: timeProvider.GetUtcNow(),
                Candidates: Array.Empty<IPhoneMediaCandidate>(),
                Warnings:
                [
                    new IPhoneMediaScanWarning(
                        enumeration.WarningCode ?? DiagnosticEventCodes.IPhoneMediaAccessUnavailable,
                        enumeration.WarningMessage ?? "iPhone media access could not be verified.",
                        enumeration.RecommendedAction ?? IPhoneDeviceStatusMessages.GetRecommendedAction(device.AccessStatus))
                ],
                UserMessage: enumeration.WarningMessage ?? Strings.IPhoneHelper_AccessNotVerified,
                BackendName: enumeration.BackendName,
                ScanStatus: enumeration.ScanStatus,
                IsFreshScan: true,
                TraversalLimit: enumeration.TraversalLimit,
                ObjectsVisited: enumeration.ObjectsVisited,
                FoldersVisited: enumeration.FoldersVisited,
                TerminationReason: enumeration.TerminationReason,
                DepthLimit: enumeration.DepthLimit,
                DepthLimitReached: enumeration.DepthLimitReached,
                Provenance: null);
        }

        var rawCandidates = enumeration.Objects
            .Select(mediaObject => ToCandidate(device, mediaObject))
            .ToArray();
        var warnings = string.IsNullOrWhiteSpace(enumeration.WarningCode)
            ? Array.Empty<IPhoneMediaScanWarning>()
            :
            [
                new IPhoneMediaScanWarning(
                    enumeration.WarningCode,
                    enumeration.WarningMessage ?? "iPhone media scan completed with a warning.",
                    enumeration.RecommendedAction ?? IPhoneDeviceStatusMessages.GetRecommendedAction(device.AccessStatus))
            ];
        var rawScan = new IPhoneMediaScanResult(
            ScanId: scanId,
            Device: device,
            StartedAtUtc: startedAtUtc,
            FinishedAtUtc: timeProvider.GetUtcNow(),
            Candidates: rawCandidates,
            Warnings: warnings,
            UserMessage: enumeration.WarningMessage ?? Strings.IPhoneHelper_ScanCompleted,
            BackendName: enumeration.BackendName,
            ScanStatus: enumeration.ScanStatus,
            IsFreshScan: true,
            TraversalLimit: enumeration.TraversalLimit,
            ObjectsVisited: enumeration.ObjectsVisited,
            FoldersVisited: enumeration.FoldersVisited,
            TerminationReason: enumeration.TerminationReason,
            DepthLimit: enumeration.DepthLimit,
            DepthLimitReached: enumeration.DepthLimitReached,
            Provenance: new IPhoneScanProvenance(
                AppVersion: typeof(WindowsIPhoneMediaScanner).Assembly.GetName().Version?.ToString() ?? "unknown",
                BuildVersion: typeof(WindowsIPhoneMediaScanner).Assembly.GetName().Version?.ToString() ?? "unknown",
                HelperExecutablePath: Environment.ProcessPath ?? "unknown",
                ParentProcessType: "CLI",
                ScanInvocationMode: "NormalScan",
                RequestSource: "CommandLine",
                LibraryPath: libraryPaths.Root,
                ScanSessionId: null,
                Backend: enumeration.BackendName,
                TimeoutSeconds: IPhoneScanOptions.Default.TimeoutSeconds,
                MaxDepth: enumeration.DepthLimit ?? IPhoneScanOptions.Default.MaxDepth,
                ItemLimit: enumeration.TraversalLimit ?? 0,
                CandidateLimit: 0,
                PreviewEnabled: false,
                DuplicateComparisonEnabled: true,
                IsFreshScan: true,
                StartedAtUtc: startedAtUtc,
                FinishedAtUtc: timeProvider.GetUtcNow(),
                TerminationReason: enumeration.TerminationReason,
                ObjectsVisited: enumeration.ObjectsVisited ?? 0,
                FoldersVisited: enumeration.FoldersVisited ?? 0,
                CandidatesEnumerated: rawCandidates.Length,
                CandidatesPersisted: 0,
                DbCandidateRowCount: 0,
                CandidatesReturnedInJson: 0,
                CandidatesHydratedByDesktop: 0,
                CandidatesVisibleInDesktop: 0,
                HydrationFilter: null,
                FirstPersistedAtUtc: null,
                LastPersistedAtUtc: null,
                ContainerSummaries: enumeration.ContainerSummaries,
                ExtensionCounts: rawCandidates.GroupBy(candidate => candidate.Extension, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase)));

        return await importPlanner.PlanAsync(libraryPaths, rawScan, cancellationToken).ConfigureAwait(false);
    }

    private IPhoneMediaCandidate ToCandidate(IPhoneDeviceView device, WindowsIPhoneMediaObject mediaObject)
    {
        var extension = mediaTypePolicy.NormalizeExtension(mediaObject.Name);
        var mediaType = mediaTypePolicy.GetMediaTypeGuess(extension);
        var accessStatus = mediaObject.IsAccessible
            ? IPhoneMediaAccessStatus.Readable
            : IPhoneMediaAccessStatus.Inaccessible;
        if (mediaObject.IsICloudOnlyPossible)
        {
            accessStatus = IPhoneMediaAccessStatus.ICloudOnlyPossible;
        }

        return new IPhoneMediaCandidate(
            CandidateId: AssetId.New().Value,
            DeviceId: device.DeviceId,
            DeviceDisplayName: device.DisplayName,
            SourceObjectId: mediaObject.ObjectId,
            SourcePath: mediaObject.SourcePath,
            ParentPath: mediaObject.ParentPath,
            OriginalFilename: mediaObject.Name,
            Extension: extension,
            MediaTypeGuess: mediaType,
            FileSize: mediaObject.FileSize,
            CreatedAtUtc: mediaObject.CreatedAtUtc,
            ModifiedAtUtc: mediaObject.ModifiedAtUtc,
            Width: mediaObject.Width,
            Height: mediaObject.Height,
            DurationMs: mediaObject.DurationMs,
            FastFingerprint: string.Empty,
            PlanningStatus: IPhoneMediaPlanningStatus.Unknown,
            AccessStatus: accessStatus);
    }
}
