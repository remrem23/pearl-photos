using PearlPhotos.Core;
using PearlPhotos.Diagnostics;

namespace PearlPhotos.Import;

public static class IPhoneDetectionDiagnosticReporter
{
    public static Task WriteStartedAsync(
        IDiagnosticEventWriter writer,
        CancellationToken cancellationToken = default)
        => writer.InfoAsync(
            DiagnosticModules.DeviceImport,
            DiagnosticEventCodes.IPhoneDetectionStarted,
            "iPhone USB detection started.",
            cancellationToken: cancellationToken);

    public static async Task WriteResultAsync(
        IDiagnosticEventWriter writer,
        IPhoneDetectionResult result,
        CancellationToken cancellationToken = default)
    {
        if (result.DeviceCount == 0)
        {
            await writer.InfoAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneNotDetected,
                    "No iPhone detected during local USB detection.",
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        foreach (var device in result.Devices)
        {
            var (severity, code) = MapStatus(device.AccessStatus);
            var message = $"iPhone USB status {device.AccessStatus}; device hash {ShortHash(device.StableDeviceHash)}.";
            await WriteBySeverityAsync(writer, severity, code, message, cancellationToken).ConfigureAwait(false);
        }
    }

    public static Task WriteFailureAsync(
        IDiagnosticEventWriter writer,
        string message,
        CancellationToken cancellationToken = default)
        => writer.ErrorAsync(
            DiagnosticModules.DeviceImport,
            DiagnosticEventCodes.IPhoneDetectionFailed,
            message,
            cancellationToken: cancellationToken);

    private static (DiagnosticSeverity Severity, string Code) MapStatus(IPhoneDeviceAccessStatus status)
        => status switch
        {
            IPhoneDeviceAccessStatus.Accessible => (DiagnosticSeverity.Info, DiagnosticEventCodes.IPhoneAccessible),
            IPhoneDeviceAccessStatus.Locked => (DiagnosticSeverity.Warning, DiagnosticEventCodes.IPhoneLocked),
            IPhoneDeviceAccessStatus.NotTrusted => (DiagnosticSeverity.Warning, DiagnosticEventCodes.IPhoneNotTrusted),
            IPhoneDeviceAccessStatus.Connected => (DiagnosticSeverity.Info, DiagnosticEventCodes.IPhoneDetected),
            IPhoneDeviceAccessStatus.Error => (DiagnosticSeverity.Error, DiagnosticEventCodes.IPhoneDetectionFailed),
            _ => (DiagnosticSeverity.Warning, DiagnosticEventCodes.IPhoneAccessUnknown)
        };

    private static Task WriteBySeverityAsync(
        IDiagnosticEventWriter writer,
        DiagnosticSeverity severity,
        string eventCode,
        string message,
        CancellationToken cancellationToken)
        => severity switch
        {
            DiagnosticSeverity.Error => writer.ErrorAsync(DiagnosticModules.DeviceImport, eventCode, message, cancellationToken: cancellationToken),
            DiagnosticSeverity.Warning => writer.WarningAsync(DiagnosticModules.DeviceImport, eventCode, message, cancellationToken: cancellationToken),
            _ => writer.InfoAsync(DiagnosticModules.DeviceImport, eventCode, message, cancellationToken: cancellationToken)
        };

    private static string ShortHash(string? value)
        => string.IsNullOrWhiteSpace(value) ? "-" : value[..Math.Min(value.Length, 12)];
}
