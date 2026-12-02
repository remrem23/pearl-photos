using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed class WpdDiagnostics
{
    private readonly IWpdPortableDeviceApi api;
    private readonly ISupportedMediaTypePolicy mediaTypePolicy;

    public WpdDiagnostics(IWpdPortableDeviceApi? api = null, ISupportedMediaTypePolicy? mediaTypePolicy = null)
    {
        this.api = api ?? new WpdPortableDeviceApi();
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
    }

    public async Task<WpdDiagnosticDumpResult> DumpAsync(
        int maxDepth,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var capturedAt = DateTimeOffset.UtcNow;
        if (!OperatingSystem.IsWindows())
        {
            return new WpdDiagnosticDumpResult(
                capturedAt,
                [],
                DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
                "WPD diagnostics are only available on Windows.");
        }

        try
        {
            var devices = await api.ListDevicesAsync(cancellationToken).ConfigureAwait(false);
            var summaries = new List<WpdDiagnosticDeviceSummary>();
            foreach (var device in devices.Where(WpdDeviceMatcher.LooksLikeIPhone))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var traversal = await api
                        .ListObjectsAsync(device.DeviceId, maxDepth, limit, cancellationToken)
                        .ConfigureAwait(false);
                    var objects = traversal.Objects;
                    var isPartial = traversal.TerminationReason is IPhoneScanTerminationReasons.ExplicitItemLimit
                        or IPhoneScanTerminationReasons.DepthLimit;
                    var isExhausted = traversal.TerminationReason == IPhoneScanTerminationReasons.Exhausted;
                    var media = objects
                        .Where(item => mediaTypePolicy.IsSupported(item.OriginalFilename ?? item.Name))
                        .ToArray();
                    var sampleMedia = media.Take(10).ToArray();
                    var extensionCounts = media
                        .Select(item => Path.GetExtension(item.OriginalFilename ?? item.Name).TrimStart('.').ToLowerInvariant())
                        .Where(extension => !string.IsNullOrWhiteSpace(extension))
                        .GroupBy(extension => extension, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

                    var folderCount = objects.Count(item => item.ContentType == WpdConstants.ContentTypeFolder
                                                            || string.IsNullOrWhiteSpace(Path.GetExtension(item.OriginalFilename ?? item.Name)));
                    summaries.Add(new WpdDiagnosticDeviceSummary(
                        DisplayName: device.FriendlyName,
                        Manufacturer: device.Manufacturer,
                        Description: device.Description,
                        StableHashShort: WpdDeviceMatcher.StableHashShort(device.DeviceId),
                        ObjectCount: objects.Count,
                        RootChildCount: objects.Count(item => string.Equals(item.ParentObjectId, WpdConstants.DeviceObjectId, StringComparison.OrdinalIgnoreCase)),
                        // DCIM on older iOS, month folders on iOS 18 (T72).
                        DcimObjectCount: objects.Count(item => IPhonePhotoFolders.Contains(item.Name, item.VirtualPath)),
                        MediaObjectCount: media.Length,
                        ExtensionCounts: extensionCounts,
                        SampleMedia: sampleMedia,
                        WarningCode: isPartial
                            ? DiagnosticEventCodes.IPhoneWpdEnumerationPartial
                            : isExhausted
                                ? null
                                : DiagnosticEventCodes.IPhoneWpdEnumerationFailed,
                        WarningMessage: traversal.TerminationReason switch
                        {
                            IPhoneScanTerminationReasons.ExplicitItemLimit => $"WPD diagnostics stopped after explicit object limit {limit}; counts are partial.",
                            IPhoneScanTerminationReasons.DepthLimit => $"WPD diagnostics reached depth limit {maxDepth}; counts are partial.",
                            _ when isExhausted => null,
                            _ => $"WPD diagnostics stopped unexpectedly: {traversal.TerminationReason}."
                        },
                        SampleObjects: objects.Take(20).ToArray(),
                        ScanStatus: isExhausted
                            ? IPhoneMediaScanStatuses.Completed
                            : isPartial
                                ? IPhoneMediaScanStatuses.Partial
                                : IPhoneMediaScanStatuses.Failed,
                        TraversalLimit: limit > 0 ? limit : null,
                        FolderCount: folderCount,
                        TerminationReason: traversal.TerminationReason,
                        DepthLimit: maxDepth,
                        DepthLimitReached: traversal.DepthLimitReached));
                }
                catch (WpdPortableDeviceException ex)
                {
                    summaries.Add(new WpdDiagnosticDeviceSummary(
                        DisplayName: device.FriendlyName,
                        Manufacturer: device.Manufacturer,
                        Description: device.Description,
                        StableHashShort: WpdDeviceMatcher.StableHashShort(device.DeviceId),
                        ObjectCount: 0,
                        RootChildCount: 0,
                        DcimObjectCount: 0,
                        MediaObjectCount: 0,
                        ExtensionCounts: new Dictionary<string, int>(),
                        SampleMedia: [],
                        WarningCode: ex.ErrorCode,
                        WarningMessage: ex.Message,
                        SampleObjects: [],
                        ScanStatus: IPhoneMediaScanStatuses.Failed,
                        TerminationReason: IPhoneScanTerminationReasons.EnumerationError,
                        Opened: false));
                }
            }

            return new WpdDiagnosticDumpResult(capturedAt, summaries);
        }
        catch (WpdPortableDeviceException ex)
        {
            return new WpdDiagnosticDumpResult(capturedAt, [], ex.ErrorCode, ex.Message);
        }
    }
}
