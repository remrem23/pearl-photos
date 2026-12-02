using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public sealed class IPhoneDeviceRowViewModel
{
    public IPhoneDeviceRowViewModel(IPhoneDeviceView device)
    {
        Device = device;
        DeviceId = device.DeviceId;
        SessionSourceKey = device.ConnectionId ?? device.DeviceId;
        AccessStatus = device.AccessStatus;
        DisplayName = device.DisplayName;
        Model = string.IsNullOrWhiteSpace(device.Model) ? "Unknown model" : device.Model;
        Manufacturer = string.IsNullOrWhiteSpace(device.Manufacturer) ? "Apple" : device.Manufacturer;
        Backend = device.BackendKind.ToString();
        Status = device.AccessStatus.ToString();
        IsAccessible = device.IsAccessible;
        Message = device.UserMessage;
        RecommendedAction = device.RecommendedAction;
        StableHashShort = string.IsNullOrWhiteSpace(device.StableDeviceHash)
            ? "-"
            : device.StableDeviceHash[..Math.Min(device.StableDeviceHash.Length, 12)];
        LastSeen = DesktopMetadataFormatter.FormatDate(device.LastSeenAtUtc);
    }

    /// <summary>The device as detected: a known iPhone's saved list is found by it (T73b).</summary>
    public IPhoneDeviceView Device { get; }

    public string DeviceId { get; }

    /// <summary>How a scan of this device names it in its import session (the session's SourcePath).</summary>
    public string SessionSourceKey { get; }

    public IPhoneDeviceAccessStatus AccessStatus { get; }

    public string DisplayName { get; }

    public string Model { get; }

    public string Manufacturer { get; }

    public string Backend { get; }

    public string Status { get; }

    public bool IsAccessible { get; }

    public bool CanAttemptScan => AccessStatus is
        IPhoneDeviceAccessStatus.Accessible
        or IPhoneDeviceAccessStatus.Connected
        or IPhoneDeviceAccessStatus.Unknown;

    public string Message { get; }

    public string RecommendedAction { get; }

    public string StableHashShort { get; }

    public string LastSeen { get; }
}
