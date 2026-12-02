using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed class WindowsPnpPortableDeviceEnumerator : IWindowsPortableDeviceEnumerator
{
    public Task<IReadOnlyList<WindowsPortableDeviceInfo>> ListPortableDevicesAsync(
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult<IReadOnlyList<WindowsPortableDeviceInfo>>([]);
        }

        return Task.FromResult<IReadOnlyList<WindowsPortableDeviceInfo>>(ListPresentDevices(cancellationToken));
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<WindowsPortableDeviceInfo> ListPresentDevices(CancellationToken cancellationToken)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "root\\CIMV2",
                "SELECT DeviceID, Name, Manufacturer, Description, PNPClass, Service, Status FROM Win32_PnPEntity");
            using var results = searcher.Get();

            var devices = new List<WindowsPortableDeviceInfo>();
            foreach (ManagementObject item in results)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = TryReadDevice(item);
                if (info is not null)
                {
                    devices.Add(info);
                }
            }

            return devices
                .GroupBy(device => device.RawDeviceId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToArray();
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            return [];
        }
    }

    [SupportedOSPlatform("windows")]
    private static WindowsPortableDeviceInfo? TryReadDevice(ManagementBaseObject item)
    {
        var deviceId = GetProperty(item, "DeviceID");
        var name = GetProperty(item, "Name");
        var manufacturer = GetProperty(item, "Manufacturer");
        var description = GetProperty(item, "Description");
        var pnpClass = GetProperty(item, "PNPClass");
        var service = GetProperty(item, "Service");
        var status = GetProperty(item, "Status");
        var text = string.Join(" ", new[] { deviceId, name, manufacturer, description, pnpClass, service, status }
            .Where(value => !string.IsNullOrWhiteSpace(value)));

        if (!LooksLikeIPhone(text))
        {
            return null;
        }

        var rawId = string.IsNullOrWhiteSpace(deviceId)
            ? $"{name}|{description}|{manufacturer}"
            : deviceId;
        var displayName = string.IsNullOrWhiteSpace(name)
            ? "Apple iPhone"
            : name;
        var backend = LooksLikeWpd(text)
            ? DeviceImportBackendKind.Wpd
            : DeviceImportBackendKind.Unknown;

        return new WindowsPortableDeviceInfo(
            RawDeviceId: rawId,
            DisplayName: displayName,
            BackendKind: backend,
            Model: string.IsNullOrWhiteSpace(description) ? null : description,
            Manufacturer: string.IsNullOrWhiteSpace(manufacturer) ? "Apple" : manufacturer,
            ConnectionId: rawId);
    }

    [SupportedOSPlatform("windows")]
    private static string? GetProperty(ManagementBaseObject item, string name)
    {
        try
        {
            return item.Properties[name]?.Value?.ToString();
        }
        catch (ManagementException)
        {
            return null;
        }
    }

    private static bool LooksLikeIPhone(string text)
    {
        if (text.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return text.Contains("Apple", StringComparison.OrdinalIgnoreCase)
               && text.Contains("Mobile Device", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeWpd(string text)
        => text.Contains("WPD", StringComparison.OrdinalIgnoreCase)
           || text.Contains("MTP", StringComparison.OrdinalIgnoreCase)
           || text.Contains("PTP", StringComparison.OrdinalIgnoreCase)
           || text.Contains("Portable", StringComparison.OrdinalIgnoreCase);
}
