namespace PearlPhotos.Import;

/// <summary>How an iPhone is named in its memory (T73b): "iphone-" and the short hash of its device id, as detection names it.</summary>
public static class IPhoneMemoryKeys
{
    /// <summary>
    /// The memory key of the iPhone a scan named: detection's "iphone-366a0767915b", or a session's
    /// "redacted-366a0767915b" (the same hash). Null when it carries no such hash.
    /// </summary>
    public static string? FromScannedDevice(string? scannedDeviceId)
    {
        if (string.IsNullOrWhiteSpace(scannedDeviceId))
        {
            return null;
        }

        var hash = scannedDeviceId[(scannedDeviceId.LastIndexOf('-') + 1)..];
        return hash.Length == 12 && hash.All(char.IsAsciiHexDigitLower) ? $"iphone-{hash}" : null;
    }

    /// <summary>
    /// A file's key as one string (T73b): folder, name, size and creation date to the second. The iPhone's object numbers
    /// change; this doesn't. A list on screen and the iPhone's memory match their files by it.
    /// </summary>
    public static string File(string? folder, string name, long? size, DateTimeOffset? createdUtc)
        => string.Join(
            '|',
            folder ?? "",
            name.ToUpperInvariant(),
            size?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            createdUtc is { } created ? (created.UtcTicks / TimeSpan.TicksPerSecond).ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
}
