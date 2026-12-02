using PearlPhotos.Core;

namespace PearlPhotos.Import;

public static class WpdDeviceMatcher
{
    public static bool LooksLikeIPhone(WpdDeviceInfo device)
    {
        var text = Normalize($"{device.FriendlyName} {device.Manufacturer} {device.Description} {device.DeviceId}");
        if (text.Contains("iphone", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return text.Contains("apple", StringComparison.OrdinalIgnoreCase)
               && (text.Contains("portable", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("camera", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("mtp", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("ptp", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("wpd", StringComparison.OrdinalIgnoreCase));
    }

    public static WpdDeviceInfo? FindBestDevice(
        IReadOnlyList<WpdDeviceInfo> devices,
        string? expectedDeviceId,
        string? expectedDisplayName)
    {
        var iphoneDevices = devices
            .Where(LooksLikeIPhone)
            .OrderByDescending(device => Score(device, expectedDeviceId, expectedDisplayName))
            .ToArray();

        if (iphoneDevices.Length > 0)
        {
            return iphoneDevices[0];
        }

        return devices
            .OrderByDescending(device => Score(device, expectedDeviceId, expectedDisplayName))
            .FirstOrDefault();
    }

    /// <summary>
    /// The device is the one a scan named (its session keeps "redacted-" or "iphone-" and the device id's short hash, or
    /// the raw id). False when the id can't tell, so the caller checks the object itself (T58, MULTI-02).
    /// </summary>
    public static bool IsScannedDevice(WpdDeviceInfo device, string? scannedDeviceId)
        => !string.IsNullOrWhiteSpace(scannedDeviceId)
           && (scannedDeviceId.Equals(device.DeviceId, StringComparison.OrdinalIgnoreCase)
               || scannedDeviceId.EndsWith($"-{StableHashShort(device.DeviceId)}", StringComparison.OrdinalIgnoreCase));

    public static string StableHashShort(string rawDeviceId)
        => WindowsIPhoneDeviceDetector.ComputeStableHash(rawDeviceId)[..12];

    private static int Score(WpdDeviceInfo device, string? expectedDeviceId, string? expectedDisplayName)
    {
        var score = LooksLikeIPhone(device) ? 50 : 0;
        var hash = StableHashShort(device.DeviceId);

        if (!string.IsNullOrWhiteSpace(expectedDeviceId)
            && (expectedDeviceId.Contains(hash, StringComparison.OrdinalIgnoreCase)
                || expectedDeviceId.Equals(device.DeviceId, StringComparison.OrdinalIgnoreCase)))
        {
            score += 100;
        }

        if (!string.IsNullOrWhiteSpace(expectedDisplayName)
            && device.FriendlyName.Contains(expectedDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            score += 25;
        }

        if (Normalize($"{device.FriendlyName} {device.Description}").Contains("iphone", StringComparison.OrdinalIgnoreCase))
        {
            score += 20;
        }

        return score;
    }

    private static string Normalize(string value)
        => string.Join(
            ' ',
            value.Split(new[] { ' ', '\t', '\r', '\n', '_', '-', '\\', '/', '&' }, StringSplitOptions.RemoveEmptyEntries))
            .Trim();
}
