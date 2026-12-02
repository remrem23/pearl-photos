using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface IWindowsPortableDeviceEnumerator
{
    Task<IReadOnlyList<WindowsPortableDeviceInfo>> ListPortableDevicesAsync(
        CancellationToken cancellationToken = default);
}

public sealed record WindowsPortableDeviceInfo(
    string RawDeviceId,
    string DisplayName,
    DeviceImportBackendKind BackendKind,
    string? Model = null,
    string? Manufacturer = null,
    string? ConnectionId = null);
