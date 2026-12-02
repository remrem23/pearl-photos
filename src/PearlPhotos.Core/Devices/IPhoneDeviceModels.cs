using PearlPhotos.Core.Localization;

namespace PearlPhotos.Core;

public enum DeviceImportBackendKind
{
    Wpd,
    Unknown
}

public enum IPhoneDeviceAccessStatus
{
    Unknown,
    NotConnected,
    Connected,
    Locked,
    NotTrusted,
    Accessible,
    MediaNotAccessible,
    Error
}

public sealed record IPhoneDeviceView(
    string DeviceId,
    string DisplayName,
    DeviceImportBackendKind BackendKind,
    IPhoneDeviceAccessStatus AccessStatus,
    bool IsAccessible,
    DateTimeOffset LastSeenAtUtc,
    string UserMessage,
    string RecommendedAction,
    string? Model = null,
    string? Manufacturer = null,
    bool? IsLocked = null,
    bool? IsTrusted = null,
    string? StableDeviceHash = null,
    string? ConnectionId = null);

public sealed record IPhoneDetectionResult(
    DateTimeOffset DetectedAtUtc,
    IReadOnlyList<IPhoneDeviceView> Devices,
    IReadOnlyList<string> Diagnostics)
{
    public int DeviceCount => Devices.Count;

    public int AccessibleCount => Devices.Count(device => device.AccessStatus == IPhoneDeviceAccessStatus.Accessible);

    public int WarningCount => Devices.Count(device => device.AccessStatus is
        IPhoneDeviceAccessStatus.Locked
        or IPhoneDeviceAccessStatus.NotTrusted
        or IPhoneDeviceAccessStatus.MediaNotAccessible
        or IPhoneDeviceAccessStatus.Unknown
        or IPhoneDeviceAccessStatus.Connected);

    public int ErrorCount => Devices.Count(device => device.AccessStatus == IPhoneDeviceAccessStatus.Error);

    public static IPhoneDetectionResult NoDevices(DateTimeOffset detectedAtUtc)
        => new(
            detectedAtUtc,
            Array.Empty<IPhoneDeviceView>(),
            ["No iPhone detected."]);
}

public static class IPhoneDeviceStatusMessages
{
    public static string NoDeviceMessage => Strings.IPhoneDevice_NoDevice;
    public static string NoDeviceAction => Strings.IPhoneDevice_NoDeviceAction;

    public static string GetUserMessage(IPhoneDeviceAccessStatus status)
        => status switch
        {
            IPhoneDeviceAccessStatus.NotConnected => NoDeviceMessage,
            IPhoneDeviceAccessStatus.Accessible => Strings.IPhoneDevice_Ready,
            IPhoneDeviceAccessStatus.Locked => Strings.IPhoneDevice_Locked,
            IPhoneDeviceAccessStatus.NotTrusted => Strings.IPhoneDevice_NotTrusted,
            IPhoneDeviceAccessStatus.MediaNotAccessible => Strings.IPhoneDevice_MediaNotAccessible,
            IPhoneDeviceAccessStatus.Connected => Strings.IPhoneDevice_Connected,
            IPhoneDeviceAccessStatus.Error => Strings.IPhoneDevice_Error,
            _ => Strings.IPhoneDevice_Unknown
        };

    public static string GetRecommendedAction(IPhoneDeviceAccessStatus status)
        => status switch
        {
            IPhoneDeviceAccessStatus.NotConnected => NoDeviceAction,
            IPhoneDeviceAccessStatus.Accessible => Strings.IPhoneDevice_ReadyAction,
            IPhoneDeviceAccessStatus.Locked => Strings.IPhoneDevice_LockedAction,
            IPhoneDeviceAccessStatus.NotTrusted => Strings.IPhoneDevice_NotTrustedAction,
            IPhoneDeviceAccessStatus.MediaNotAccessible => Strings.IPhoneDevice_MediaNotAccessibleAction,
            IPhoneDeviceAccessStatus.Connected => Strings.IPhoneDevice_ConnectedAction,
            IPhoneDeviceAccessStatus.Error => Strings.IPhoneDevice_ErrorAction,
            _ => Strings.IPhoneDevice_UnknownAction
        };
}
