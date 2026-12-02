using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed class WpdIPhoneMediaEnumerator : IWindowsIPhoneMediaEnumerator
{
    private const int DefaultMaxDepth = 12;
    private const int DefaultMaxItems = 0;

    private readonly IWpdPortableDeviceApi api;
    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly int maxDepth;
    private readonly int maxItems;

    public WpdIPhoneMediaEnumerator(
        IWpdPortableDeviceApi? api = null,
        ISupportedMediaTypePolicy? mediaTypePolicy = null,
        int maxDepth = DefaultMaxDepth,
        int maxItems = DefaultMaxItems)
    {
        this.api = api ?? new WpdPortableDeviceApi();
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.maxDepth = Math.Max(1, maxDepth);
        this.maxItems = Math.Max(0, maxItems);
    }

    public async Task<WindowsIPhoneMediaEnumerationResult> ListMediaObjectsAsync(
        IPhoneDeviceView device,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        if (!OperatingSystem.IsWindows())
        {
            return Unsupported("iPhone WPD media enumeration is only available on Windows.");
        }

        try
        {
            var devices = await api.ListDevicesAsync(cancellationToken).ConfigureAwait(false);
            var wpdDevice = WpdDeviceMatcher.FindBestDevice(devices, device.DeviceId, device.DisplayName);
            if (wpdDevice is null)
            {
                return WindowsIPhoneMediaEnumerationResult.Unavailable(
                    DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
                    "WPD did not expose an iPhone device to Pearl Photos.",
                    "Unlock the iPhone, tap Trust This Computer if prompted, and confirm Windows can browse it under This PC.",
                    backendName: "WPD");
            }

            var traversal = await api
                .ListObjectsAsync(wpdDevice.DeviceId, maxDepth, maxItems, cancellationToken)
                .ConfigureAwait(false);
            var objects = traversal.Objects;
            if (objects.Count == 0 && traversal.TerminationReason == IPhoneScanTerminationReasons.Exhausted)
            {
                // A trusted, unlocked iPhone always shows its Internal Storage, even with no photos. Nothing at all is
                // how iOS answers while it is locked or before Trust (T58, LCK): say so instead of "no photos found".
                return LockedOrNotTrusted();
            }

            if (traversal.TerminationReason == IPhoneScanTerminationReasons.Exhausted && objects.All(WpdPortableDeviceApi.CanContainChildren))
            {
                // iOS 18 shows Internal Storage while it is locked, with nothing in it (iPhone XS, T72), and an iPhone with
                // no photos looks the same: neither "no photos" nor "locked", but both, and what to do.
                return WindowsIPhoneMediaEnumerationResult.StorageShownEmpty(objects.Count, "WPD");
            }

            var mediaObjects = objects
                .Where(item => IsMediaCandidate(item, mediaTypePolicy))
                .Select(ToMediaObject)
                .Where(item => item is not null)
                .Cast<WindowsIPhoneMediaObject>()
                .ToArray();
            var isPartial = traversal.TerminationReason is IPhoneScanTerminationReasons.ExplicitItemLimit
                or IPhoneScanTerminationReasons.DepthLimit;
            var isExhausted = traversal.TerminationReason == IPhoneScanTerminationReasons.Exhausted;
            var scanStatus = isExhausted
                ? IPhoneMediaScanStatuses.Completed
                : isPartial
                    ? IPhoneMediaScanStatuses.Partial
                    : IPhoneMediaScanStatuses.Failed;
            var warningCode = isPartial
                ? DiagnosticEventCodes.IPhoneWpdEnumerationPartial
                : isExhausted
                    ? null
                    : DiagnosticEventCodes.IPhoneWpdEnumerationFailed;
            var warningMessage = isPartial
                ? traversal.TerminationReason == IPhoneScanTerminationReasons.DepthLimit
                    ? $"WPD enumeration reached depth limit {maxDepth}. Results are partial."
                    : $"WPD enumeration stopped after explicit object limit {maxItems}. Results are partial; rerun without --limit for full DCIM traversal."
                : isExhausted
                    ? null
                    : $"WPD enumeration stopped unexpectedly: {traversal.TerminationReason}. Results are not actionable.";
            var recommendedAction = isPartial
                ? "Run a fresh scan without --limit, or use --timeout-seconds 180 if the iPhone has a large DCIM tree."
                : isExhausted
                    ? null
                    : "Retry a fresh scan and review local diagnostics. Do not import from this failed session.";

            if (mediaObjects.Length == 0)
            {
                var dcimCount = objects.Count(item => IPhonePhotoFolders.Contains(item.Name, item.VirtualPath));
                return new WindowsIPhoneMediaEnumerationResult(
                    IsAvailable: true,
                    Objects: mediaObjects,
                    WarningCode: warningCode ?? DiagnosticEventCodes.IPhoneWpdNoMediaFound,
                    WarningMessage: warningMessage ?? (dcimCount == 0
                        ? "WPD exposed the iPhone, but no photo folders (DCIM or month folders) or media objects were found."
                        : "WPD exposed iPhone storage, but no supported media objects were readable."),
                    RecommendedAction: recommendedAction ?? "Unlock the iPhone, keep it connected, confirm Trust This Computer, and check that its photos are visible under This PC > Apple iPhone > Internal Storage.",
                    BackendName: "WPD",
                    ScanStatus: scanStatus,
                    TraversalLimit: maxItems > 0 ? maxItems : null,
                    ObjectsVisited: objects.Count,
                    FoldersVisited: CountFolders(objects),
                    TerminationReason: traversal.TerminationReason,
                    DepthLimit: maxDepth,
                    DepthLimitReached: traversal.DepthLimitReached,
                    ContainerSummaries: traversal.ContainerSummaries);
            }

            return new WindowsIPhoneMediaEnumerationResult(
                IsAvailable: true,
                Objects: mediaObjects,
                WarningCode: warningCode,
                WarningMessage: warningMessage,
                RecommendedAction: recommendedAction,
                BackendName: "WPD",
                ScanStatus: scanStatus,
                TraversalLimit: maxItems > 0 ? maxItems : null,
                ObjectsVisited: objects.Count,
                FoldersVisited: CountFolders(objects),
                TerminationReason: traversal.TerminationReason,
                DepthLimit: maxDepth,
                DepthLimitReached: traversal.DepthLimitReached,
                ContainerSummaries: traversal.ContainerSummaries);
        }
        catch (WpdPortableDeviceException ex) when (ex.ErrorCode == DiagnosticEventCodes.IPhoneWpdAccessDenied)
        {
            return LockedOrNotTrusted();
        }
        catch (WpdPortableDeviceException ex) when (ex.ErrorCode == DiagnosticEventCodes.IPhoneWpdDeviceDisconnected)
        {
            return WindowsIPhoneMediaEnumerationResult.Unavailable(
                DiagnosticEventCodes.IPhoneWpdDeviceDisconnected,
                "The iPhone disconnected during WPD enumeration. No files were copied.",
                "Reconnect the iPhone, keep it unlocked, and retry the scan.",
                backendName: "WPD");
        }
        catch (WpdPortableDeviceException ex)
        {
            return WindowsIPhoneMediaEnumerationResult.Unavailable(
                ex.ErrorCode,
                ex.Message,
                "Retry after unlocking/trusting the iPhone. If Windows Explorer shows the photos but Pearl cannot, export diagnostics.",
                backendName: "WPD");
        }
    }

    private static WindowsIPhoneMediaEnumerationResult LockedOrNotTrusted()
        => WindowsIPhoneMediaEnumerationResult.Unavailable(
            DiagnosticEventCodes.IPhoneWpdAccessDenied,
            IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.Locked),
            IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.Locked),
            backendName: "WPD");

    /// <summary>An object the scan lists as a photo or video (the scan's "Found N" counts the same, T72).</summary>
    internal static bool IsMediaCandidate(WpdObjectInfo item, ISupportedMediaTypePolicy mediaTypePolicy)
    {
        var filename = item.OriginalFilename ?? item.Name;
        if (item.ContentType == WpdConstants.ContentTypeFolder)
        {
            return false;
        }

        var extension = mediaTypePolicy.NormalizeExtension(filename);
        var hasFilenameExtension = !string.IsNullOrWhiteSpace(Path.GetExtension(filename));

        return mediaTypePolicy.IsSupported(extension)
               || item.ContentType == WpdConstants.ContentTypeImage
               || item.ContentType == WpdConstants.ContentTypeVideo
               || (hasFilenameExtension && item.VirtualPath?.Contains("DCIM", StringComparison.OrdinalIgnoreCase) == true);
    }

    private WindowsIPhoneMediaObject? ToMediaObject(WpdObjectInfo item)
    {
        var filename = item.OriginalFilename ?? item.Name;
        if (string.IsNullOrWhiteSpace(filename))
        {
            return null;
        }

        return new WindowsIPhoneMediaObject(
            ObjectId: item.ObjectId,
            Name: filename,
            SourcePath: item.ObjectId,
            ParentPath: item.VirtualPath is null ? item.ParentObjectId : ParentOf(item.VirtualPath),
            FileSize: item.Size,
            CreatedAtUtc: item.CreatedAtUtc,
            ModifiedAtUtc: item.ModifiedAtUtc,
            Width: item.Width,
            Height: item.Height,
            DurationMs: item.DurationMs,
            IsAccessible: item.IsReadable,
            IsICloudOnlyPossible: item.IsPossiblyICloudOnly);
    }

    private static WindowsIPhoneMediaEnumerationResult Unsupported(string message)
        => WindowsIPhoneMediaEnumerationResult.Unavailable(
            DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
            message,
            "Run the scan on Windows with the iPhone connected over USB.",
            backendName: "WPD");

    private static string? ParentOf(string virtualPath)
    {
        var index = virtualPath.LastIndexOf('/');
        return index <= 0 ? null : virtualPath[..index];
    }

    private static int CountFolders(IReadOnlyList<WpdObjectInfo> objects)
        => objects.Count(item => item.ContentType == WpdConstants.ContentTypeFolder
                                 || string.IsNullOrWhiteSpace(Path.GetExtension(item.OriginalFilename ?? item.Name)));
}
