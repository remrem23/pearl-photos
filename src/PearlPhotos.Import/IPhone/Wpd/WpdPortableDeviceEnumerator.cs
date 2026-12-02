using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed class WpdPortableDeviceEnumerator : IWindowsPortableDeviceEnumerator
{
    private readonly IWpdPortableDeviceApi api;

    public WpdPortableDeviceEnumerator(IWpdPortableDeviceApi? api = null)
    {
        this.api = api ?? new WpdPortableDeviceApi();
    }

    public async Task<IReadOnlyList<WindowsPortableDeviceInfo>> ListPortableDevicesAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            var devices = await api.ListDevicesAsync(cancellationToken).ConfigureAwait(false);
            return devices
                .Where(WpdDeviceMatcher.LooksLikeIPhone)
                .Select(device => new WindowsPortableDeviceInfo(
                    RawDeviceId: device.DeviceId,
                    DisplayName: string.IsNullOrWhiteSpace(device.FriendlyName) ? "Apple iPhone" : device.FriendlyName,
                    BackendKind: DeviceImportBackendKind.Wpd,
                    Model: device.Description,
                    Manufacturer: string.IsNullOrWhiteSpace(device.Manufacturer) ? "Apple" : device.Manufacturer,
                    ConnectionId: device.DeviceId))
                .GroupBy(device => device.RawDeviceId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToArray();
        }
        catch (WpdPortableDeviceException)
        {
            return [];
        }
    }
}
