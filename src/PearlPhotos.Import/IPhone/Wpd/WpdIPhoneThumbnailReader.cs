using PearlPhotos.Core;

namespace PearlPhotos.Import;

/// <summary>
/// The thumbnails of an iPhone's objects over Windows Portable Devices, for the isolated helper. The device is found
/// the way an import finds it (the scan session's device key and name) and is only read.
/// </summary>
public sealed class WpdIPhoneThumbnailReader : IIPhoneThumbnailReader
{
    private readonly WpdPortableDeviceApi api;

    public WpdIPhoneThumbnailReader(WpdPortableDeviceApi? api = null)
    {
        this.api = api ?? new WpdPortableDeviceApi();
    }

    public async Task<IIPhoneThumbnailSession?> OpenAsync(string? deviceKey, string? deviceName, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var devices = await api.ListDevicesAsync(cancellationToken).ConfigureAwait(false);
        var device = WpdDeviceMatcher.FindBestDevice(devices, deviceKey, deviceName);

        // T58, MULTI-02: another iPhone has other photos under the same object ids; no thumbnail beats a wrong one.
        return device is null || !WpdDeviceMatcher.IsScannedDevice(device, deviceKey)
            ? null
            : new LocatingSession(api.OpenThumbnailSession(device.DeviceId), api.OpenReadSession(device.DeviceId));
    }

    /// <summary>Thumbnails of files found by their key (T73b, F), the way an import finds them (T75).</summary>
    private sealed class LocatingSession(IIPhoneThumbnailSession thumbnails, IWpdReadSession files) : IIPhoneThumbnailSession
    {
        public byte[]? Read(string objectId, int maxBytes, CancellationToken cancellationToken = default)
            => thumbnails.Read(objectId, maxBytes, cancellationToken);

        public byte[]? ReadHead(string objectId, int maxBytes, CancellationToken cancellationToken = default)
            => thumbnails.ReadHead(objectId, maxBytes, cancellationToken);

        public string? Locate(string? objectId, IPhoneMediaCandidate file, CancellationToken cancellationToken = default)
            => WpdIPhoneMediaTransferService.FindScannedFileAsync(files, objectId ?? "", file, cancellationToken).GetAwaiter().GetResult();

        public void Dispose()
        {
            files.Dispose();
            thumbnails.Dispose();
        }
    }
}
