using Microsoft.Win32;
using PearlPhotos.Core;
using System.Runtime.Versioning;

namespace PearlPhotos.Import;

public sealed class WindowsRegistryPortableDeviceEnumerator : IWindowsPortableDeviceEnumerator
{
    private const int MaxDepth = 5;

    private static readonly string[] RootSubKeys =
    [
        @"SYSTEM\CurrentControlSet\Enum\USB",
        @"SYSTEM\CurrentControlSet\Enum\USBSTOR",
        @"SYSTEM\CurrentControlSet\Enum\SWD\WPDBUSENUM"
    ];

    public Task<IReadOnlyList<WindowsPortableDeviceInfo>> ListPortableDevicesAsync(
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult<IReadOnlyList<WindowsPortableDeviceInfo>>([]);
        }

        var devices = new List<WindowsPortableDeviceInfo>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryEnumerateView(view, devices, cancellationToken);
        }

        var unique = devices
            .GroupBy(device => device.RawDeviceId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();

        return Task.FromResult<IReadOnlyList<WindowsPortableDeviceInfo>>(unique);
    }

    [SupportedOSPlatform("windows")]
    private static void TryEnumerateView(
        RegistryView view,
        List<WindowsPortableDeviceInfo> devices,
        CancellationToken cancellationToken)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            foreach (var rootSubKey in RootSubKeys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var rootKey = baseKey.OpenSubKey(rootSubKey);
                if (rootKey is null)
                {
                    continue;
                }

                EnumerateKey(rootKey, rootSubKey, depth: 0, devices, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Device detection is best-effort. A protected registry branch should not make no-device smoke fail.
        }
    }

    [SupportedOSPlatform("windows")]
    private static void EnumerateKey(
        RegistryKey key,
        string keyPath,
        int depth,
        List<WindowsPortableDeviceInfo> devices,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var values = ReadInterestingValues(key);
        if (LooksLikeIPhone(values))
        {
            var device = CreateDeviceInfo(keyPath, values);
            if (!devices.Any(existing => string.Equals(existing.RawDeviceId, device.RawDeviceId, StringComparison.OrdinalIgnoreCase)))
            {
                devices.Add(device);
            }
        }

        if (depth >= MaxDepth)
        {
            return;
        }

        foreach (var subKeyName in SafeGetSubKeyNames(key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var subKey = key.OpenSubKey(subKeyName);
                if (subKey is not null)
                {
                    EnumerateKey(subKey, $"{keyPath}\\{subKeyName}", depth + 1, devices, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Continue scanning sibling device nodes.
            }
        }
    }

    private static WindowsPortableDeviceInfo CreateDeviceInfo(
        string keyPath,
        IReadOnlyDictionary<string, string> values)
    {
        var displayName = FirstNonEmpty(values, "FriendlyName", "DeviceDesc", "Model") ?? "Apple iPhone";
        displayName = CleanRegistryDisplayValue(displayName);
        if (!displayName.Contains("iPhone", StringComparison.OrdinalIgnoreCase)
            && Flatten(values).Contains("Apple Mobile Device", StringComparison.OrdinalIgnoreCase))
        {
            displayName = "Apple iPhone";
        }

        var manufacturer = FirstNonEmpty(values, "Manufacturer", "Mfg");
        var model = FirstNonEmpty(values, "Model", "DeviceDesc");
        var backend = LooksLikeWpd(keyPath, values)
            ? DeviceImportBackendKind.Wpd
            : DeviceImportBackendKind.Unknown;

        return new WindowsPortableDeviceInfo(
            RawDeviceId: keyPath,
            DisplayName: displayName,
            BackendKind: backend,
            Model: string.IsNullOrWhiteSpace(model) ? null : CleanRegistryDisplayValue(model),
            Manufacturer: string.IsNullOrWhiteSpace(manufacturer) ? null : CleanRegistryDisplayValue(manufacturer),
            ConnectionId: keyPath);
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyDictionary<string, string> ReadInterestingValues(RegistryKey key)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in SafeGetValueNames(key))
        {
            var value = key.GetValue(name);
            var text = value switch
            {
                string stringValue => stringValue,
                string[] strings => string.Join(" ", strings.Where(item => !string.IsNullOrWhiteSpace(item))),
                _ => value?.ToString()
            };

            if (!string.IsNullOrWhiteSpace(text))
            {
                values[name] = text;
            }
        }

        return values;
    }

    private static bool LooksLikeIPhone(IReadOnlyDictionary<string, string> values)
    {
        var text = Flatten(values);
        if (text.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return text.Contains("Apple", StringComparison.OrdinalIgnoreCase)
               && text.Contains("Mobile Device", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeWpd(string keyPath, IReadOnlyDictionary<string, string> values)
    {
        var text = $"{keyPath} {Flatten(values)}";
        return text.Contains("WPDBUSENUM", StringComparison.OrdinalIgnoreCase)
               || text.Contains("WPD", StringComparison.OrdinalIgnoreCase)
               || text.Contains("MTP", StringComparison.OrdinalIgnoreCase)
               || text.Contains("PTP", StringComparison.OrdinalIgnoreCase)
               || text.Contains("Portable", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FirstNonEmpty(IReadOnlyDictionary<string, string> values, params string[] names)
    {
        foreach (var name in names)
        {
            if (values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string Flatten(IReadOnlyDictionary<string, string> values)
        => string.Join(" ", values.Select(pair => $"{pair.Key} {pair.Value}"));

    private static string CleanRegistryDisplayValue(string value)
    {
        var index = value.LastIndexOf(';');
        var cleaned = index >= 0 && index + 1 < value.Length
            ? value[(index + 1)..]
            : value;
        return cleaned.Trim();
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> SafeGetSubKeyNames(RegistryKey key)
    {
        try
        {
            return key.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> SafeGetValueNames(RegistryKey key)
    {
        try
        {
            return key.GetValueNames();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }
}
