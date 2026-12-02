using PearlPhotos.Core;
using PearlPhotos.Diagnostics;

namespace PearlPhotos.Import;

public static class IPhoneMediaScanDiagnosticReporter
{
    public static Task WriteStartedAsync(
        IDiagnosticEventWriter writer,
        CancellationToken cancellationToken = default)
        => WriteStartedCoreAsync(writer, cancellationToken);

    private static async Task WriteStartedCoreAsync(
        IDiagnosticEventWriter writer,
        CancellationToken cancellationToken)
    {
        await writer.InfoAsync(
                DiagnosticModules.DeviceImport,
                DiagnosticEventCodes.IPhoneMediaScanStarted,
                "iPhone media scan started.",
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        await writer.InfoAsync(
                DiagnosticModules.DeviceImport,
                DiagnosticEventCodes.IPhoneWpdEnumerationStarted,
                "Windows iPhone media enumeration started.",
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task WriteResultAsync(
        IDiagnosticEventWriter writer,
        IPhoneMediaScanResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Device is null)
        {
            await writer.InfoAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneNotDetected,
                    "iPhone media scan found no connected iPhone.",
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (result.TotalFound == 0 && result.Warnings.Count > 0)
        {
            await writer.WarningAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneMediaAccessUnavailable,
                    "iPhone media scan could not verify media access.",
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        await writer.InfoAsync(
                DiagnosticModules.DeviceImport,
                DiagnosticEventCodes.IPhoneMediaScanCompleted,
                $"iPhone media scan {result.ScanStatus}. Backend {result.BackendName}; found {result.TotalFound}; new {result.NewCount}; likely existing {result.LikelyExistingCount}; unknown {result.UnknownCount}; unsupported {result.UnsupportedCount}; inaccessible {result.InaccessibleCount}; errors {result.ErrorCount}; objects visited {result.ObjectsVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}; folders visited {result.FoldersVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}; limit {result.TraversalLimit?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}. "
                // T167: how the photos and videos compared with Settings › General › About are counted (numbers only).
                + $"Counted as the iPhone counts: {IPhoneCountBreakdown.From(result.Candidates, candidate => candidate, candidate => candidate.AccessStatus == IPhoneMediaAccessStatus.Inaccessible).ToLogText()}.",
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        await writer.InfoAsync(
                DiagnosticModules.DeviceImport,
                string.Equals(result.ScanStatus, IPhoneMediaScanStatuses.Partial, StringComparison.Ordinal)
                    ? DiagnosticEventCodes.IPhoneWpdEnumerationPartial
                    : DiagnosticEventCodes.IPhoneWpdEnumerationCompleted,
                $"Windows iPhone media enumeration {result.ScanStatus}. Backend: {result.BackendName}. Candidate count: {result.TotalFound}. Objects visited: {result.ObjectsVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}. Folders visited: {result.FoldersVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}. Limit: {result.TraversalLimit?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}.",
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        foreach (var warningGroup in result.Warnings
                     .Where(warning => warning.Code.StartsWith("IPhoneWpd", StringComparison.Ordinal))
                     .GroupBy(warning => warning.Code))
        {
            await writer.WarningAsync(
                    DiagnosticModules.DeviceImport,
                    warningGroup.Key,
                    warningGroup.First().Message,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        if (result.UnsupportedCount > 0)
        {
            await writer.WarningAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneMediaUnsupported,
                    $"iPhone media scan found {result.UnsupportedCount} unsupported item(s).",
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        if (result.LikelyExistingCount > 0)
        {
            await writer.InfoAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneMediaLikelyExisting,
                    $"iPhone media scan found {result.LikelyExistingCount} likely existing item(s). Exact duplicate checking still requires staged SHA-256.",
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        if (result.UnknownCount > 0)
        {
            await writer.WarningAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneMediaUnknown,
                    $"iPhone media scan found {result.UnknownCount} item(s) that need import-time verification.",
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(result.ImportSessionId))
        {
            await writer.InfoAsync(
                    DiagnosticModules.DeviceImport,
                    DiagnosticEventCodes.IPhoneMediaPlanningCompleted,
                    $"iPhone import planning session created: {result.ImportSessionId}.",
                    operationId: result.ImportSessionId,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public static Task WriteFailureAsync(
        IDiagnosticEventWriter writer,
        string message,
        CancellationToken cancellationToken = default)
        => writer.ErrorAsync(
            DiagnosticModules.DeviceImport,
            DiagnosticEventCodes.IPhoneMediaScanFailed,
            message,
            cancellationToken: cancellationToken);
}
