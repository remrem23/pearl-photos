using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace PearlPhotos.Import;

/// <summary>A device as the work log names it (T136): its name with the owner's own words left out, maker, and what it is.</summary>
public sealed record SurveyedDevice(string Name, string? Manufacturer, string? Description, int? ProblemCode = null);

/// <summary>How far Windows shows the iPhone (T136).</summary>
public enum WindowsIPhoneVisibility
{
    /// <summary>Windows shows an iPhone as a portable device: Pearl can read it.</summary>
    Seen,

    /// <summary>An Apple device is on USB, but Windows doesn't show it as a portable device (locked, not trusted, or no driver).</summary>
    OnUsbOnly,

    /// <summary>No Apple device on USB at all (not plugged in, or a cable that only charges).</summary>
    NotOnUsb
}

/// <summary>
/// What Windows sees when the iPhone page opens and a check starts (T136): every portable device WPD lists, the Apple
/// devices on USB, and whether Apple's USB driver is installed. Written to the work log; the page tells «Windows не
/// видит iPhone» from it.
/// </summary>
public sealed record WindowsDeviceSurvey(
    IReadOnlyList<SurveyedDevice> WpdDevices,
    IReadOnlyList<SurveyedDevice> AppleUsbDevices,
    bool? AppleDriverInstalled,
    bool WpdFailed = false)
{
    public bool WpdSeesIPhone => WpdDevices.Any(device => IsIPhoneText($"{device.Name} {device.Manufacturer} {device.Description}"));

    /// <summary>An Apple device on USB whose driver Windows couldn't start (Device Manager's yellow mark; 28 = no driver).</summary>
    public bool AppleDeviceHasDriverProblem => AppleUsbDevices.Any(device => device.ProblemCode is > 0);

    public WindowsIPhoneVisibility Visibility
        => WpdSeesIPhone ? WindowsIPhoneVisibility.Seen
            : AppleUsbDevices.Count > 0 ? WindowsIPhoneVisibility.OnUsbOnly
            : WindowsIPhoneVisibility.NotOnUsb;

    /// <summary>One line for the work log (English, as the log is).</summary>
    public string ToLogLine(string when)
    {
        var wpd = WpdFailed
            ? "WPD could not be asked"
            : $"WPD devices {WpdDevices.Count}{List(WpdDevices)}";
        var usb = $"Apple USB devices {AppleUsbDevices.Count}{List(AppleUsbDevices)}";
        var driver = AppleDriverInstalled switch
        {
            true => "Apple Mobile Device USB driver installed",
            false => "Apple Mobile Device USB driver NOT installed",
            null => "Apple Mobile Device USB driver unknown"
        };
        return $"Windows devices ({when}): {wpd}; {usb}; {driver}; iPhone {Visibility}.";
    }

    private static string List(IReadOnlyList<SurveyedDevice> devices)
        => devices.Count == 0
            ? ""
            : " (" + string.Join(", ", devices.Select(device =>
                device.Name
                + (string.IsNullOrWhiteSpace(device.Manufacturer) ? "" : $" / {device.Manufacturer}")
                + (device.ProblemCode is > 0 ? $" / problem {device.ProblemCode.Value.ToString(CultureInfo.InvariantCulture)}" : ""))) + ")";

    internal static bool IsIPhoneText(string text)
        => text.Contains("iphone", StringComparison.OrdinalIgnoreCase)
           || text.Contains("ipad", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A device's name for the log: an iPhone the owner named ("Anna's iPhone") is logged as "iPhone (own name)"; a name
    /// with an apostrophe as "(own name)". Product names (Apple iPhone, Apple Mobile Device USB Composite Device) stay.
    /// </summary>
    public static string SafeName(string? name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return "(no name)";
        }

        if (IsIPhoneText(trimmed))
        {
            var product = trimmed.Replace("Apple", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (product.Equals("iPhone", StringComparison.OrdinalIgnoreCase) || product.Equals("iPad", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            return trimmed.Contains("ipad", StringComparison.OrdinalIgnoreCase) ? "iPad (own name)" : "iPhone (own name)";
        }

        return trimmed.Contains('\'') || trimmed.Contains('’') ? "(own name)" : trimmed;
    }
}

/// <summary>The Apple devices on USB and Apple's driver, as Windows lists them (T136). Replaced in tests.</summary>
public interface IWindowsUsbDeviceList
{
    IReadOnlyList<SurveyedDevice> ListAppleUsbDevices(CancellationToken cancellationToken = default);

    /// <summary>Apple's USB driver (the service of "Apple Mobile Device USB Driver") is installed; null when Windows can't say.</summary>
    bool? IsAppleDriverInstalled();
}

public sealed class WindowsDeviceSurveyor
{
    private readonly IWpdPortableDeviceApi wpd;
    private readonly IWindowsUsbDeviceList usb;

    public WindowsDeviceSurveyor(IWpdPortableDeviceApi? wpd = null, IWindowsUsbDeviceList? usb = null)
    {
        this.wpd = wpd ?? new WpdPortableDeviceApi();
        this.usb = usb ?? new WindowsUsbDeviceList();
    }

    /// <summary>Asks Windows; never throws for what Windows can't answer (that is logged as such).</summary>
    public async Task<WindowsDeviceSurvey> SurveyAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SurveyedDevice> wpdDevices = [];
        var wpdFailed = false;
        try
        {
            wpdDevices = (await wpd.ListDevicesAsync(cancellationToken).ConfigureAwait(false))
                .Select(device => new SurveyedDevice(WindowsDeviceSurvey.SafeName(device.FriendlyName), device.Manufacturer, device.Description))
                .ToArray();
        }
        catch (Exception ex) when (ex is WpdPortableDeviceException or COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            wpdFailed = true;
        }

        IReadOnlyList<SurveyedDevice> apple;
        bool? driver;
        try
        {
            apple = usb.ListAppleUsbDevices(cancellationToken);
            driver = usb.IsAppleDriverInstalled();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            apple = [];
            driver = null;
        }

        return new WindowsDeviceSurvey(wpdDevices, apple, driver, wpdFailed);
    }
}

/// <summary>Windows' own lists: Apple's devices (USB vendor 05AC) present now, and the registry entry of Apple's USB driver.</summary>
public sealed class WindowsUsbDeviceList : IWindowsUsbDeviceList
{
    /// <summary>The services of "Apple Mobile Device USB Driver" (64- and 32-bit Windows).</summary>
    private static readonly string[] AppleDriverServices = ["USBAAPL64", "USBAAPL"];

    public IReadOnlyList<SurveyedDevice> ListAppleUsbDevices(CancellationToken cancellationToken = default)
        => OperatingSystem.IsWindows() ? ListPresent(cancellationToken) : [];

    public bool? IsAppleDriverInstalled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        return IsServiceRegistered();
    }

    [SupportedOSPlatform("windows")]
    private static bool? IsServiceRegistered()
    {
        try
        {
            using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            return services is null ? null : AppleDriverServices.Any(name => services.OpenSubKey(name) is { } key && Dispose(key));
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }

        static bool Dispose(RegistryKey key)
        {
            key.Dispose();
            return true;
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<SurveyedDevice> ListPresent(CancellationToken cancellationToken)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "root\\CIMV2",
                "SELECT DeviceID, Name, Manufacturer, Description, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE DeviceID LIKE 'USB\\\\VID_05AC%'");
            using var results = searcher.Get();
            var devices = new List<SurveyedDevice>();
            foreach (ManagementObject item in results)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using (item)
                {
                    var code = item["ConfigManagerErrorCode"] is { } value ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : (int?)null;
                    devices.Add(new SurveyedDevice(
                        WindowsDeviceSurvey.SafeName(item["Name"]?.ToString()),
                        item["Manufacturer"]?.ToString(),
                        item["Description"]?.ToString(),
                        code));
                }
            }

            return devices;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            return [];
        }
    }
}
