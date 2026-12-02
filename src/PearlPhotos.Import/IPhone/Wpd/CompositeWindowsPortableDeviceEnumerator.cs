namespace PearlPhotos.Import;

public sealed class CompositeWindowsPortableDeviceEnumerator : IWindowsPortableDeviceEnumerator
{
    private readonly IReadOnlyList<IWindowsPortableDeviceEnumerator> enumerators;

    public CompositeWindowsPortableDeviceEnumerator(params IWindowsPortableDeviceEnumerator[] enumerators)
    {
        this.enumerators = enumerators.Length == 0
            ? [new WpdPortableDeviceEnumerator(), new WindowsPnpPortableDeviceEnumerator()]
            : enumerators;
    }

    public async Task<IReadOnlyList<WindowsPortableDeviceInfo>> ListPortableDevicesAsync(
        CancellationToken cancellationToken = default)
    {
        var devices = new List<WindowsPortableDeviceInfo>();
        foreach (var enumerator in enumerators)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = await enumerator.ListPortableDevicesAsync(cancellationToken).ConfigureAwait(false);
            devices.AddRange(next);
        }

        return devices
            .Where(device => !IsAppleSupportComponent(device))
            .GroupBy(DeviceKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(ScoreDevice).First())
            .ToArray();
    }

    private static string DeviceKey(WindowsPortableDeviceInfo device)
    {
        var text = $"{device.Manufacturer} {device.Model} {device.DisplayName}";
        return text.Contains("iphone", StringComparison.OrdinalIgnoreCase)
            ? "apple-iphone"
            : WindowsIPhoneDeviceDetector.ComputeStableHash(device.RawDeviceId)[..12];
    }

    private static int ScoreDevice(WindowsPortableDeviceInfo device)
    {
        var text = $"{device.DisplayName} {device.Manufacturer} {device.Model} {device.RawDeviceId}";
        var score = device.BackendKind == PearlPhotos.Core.DeviceImportBackendKind.Wpd ? 30 : 0;
        if (text.Contains("iphone", StringComparison.OrdinalIgnoreCase))
        {
            score += 20;
        }

        if (text.Contains("ethernet", StringComparison.OrdinalIgnoreCase)
            || text.Contains("composite", StringComparison.OrdinalIgnoreCase)
            || text.Contains("usb device", StringComparison.OrdinalIgnoreCase))
        {
            score -= 40;
        }

        return score;
    }

    private static bool IsAppleSupportComponent(WindowsPortableDeviceInfo device)
    {
        var text = $"{device.DisplayName} {device.Manufacturer} {device.Model} {device.RawDeviceId}";
        if (!text.Contains("apple", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (text.Contains("iphone", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return text.Contains("mobile usb", StringComparison.OrdinalIgnoreCase)
               || text.Contains("composite", StringComparison.OrdinalIgnoreCase)
               || text.Contains("ethernet", StringComparison.OrdinalIgnoreCase)
               || text.Contains("usb device", StringComparison.OrdinalIgnoreCase);
    }
}
