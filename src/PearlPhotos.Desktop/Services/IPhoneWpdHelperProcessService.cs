using System.Diagnostics;
using System.IO;
using System.Text.Json;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// One step of a scan that saves as it goes (T73b): read for at most <paramref name="ReadForSeconds"/> (0: no step),
/// and whether it is the quiet check of folders already read (<paramref name="RecheckUnchanged"/>; with
/// <paramref name="RecheckReadBeforeUtc"/>, only those last read before it).
/// </summary>
public sealed record IPhoneScanStep(int ReadForSeconds = 0, bool RecheckUnchanged = false, DateTimeOffset? RecheckReadBeforeUtc = null, bool AcceptShortListing = false, DateTimeOffset? FreshSinceUtc = null);

public interface IIPhoneWpdHelperProcessService
{
    Task<IPhoneWpdHelperResult> DumpAsync(
        string libraryPath,
        int maxDepth = 5,
        int limit = 0,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <param name="found">Media files found so far, as the helper reports them (T64). With it, a scan has no fixed
    /// time limit: it ends when the helper stops reporting for a while.</param>
    /// <param name="detail">Where the scan stands (T73b): folders read of all, files known, its phase.</param>
    /// <param name="step">A step of a scan that saves as it goes (T73b).</param>
    Task<IPhoneWpdHelperResult> ScanAsync(
        string libraryPath,
        int limit = 0,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        IProgress<int>? found = null,
        IProgress<IPhoneScanProgress>? detail = null,
        IPhoneScanStep? step = null);

    Task<IPhoneWpdHelperResult> ImportAsync(
        string libraryPath,
        string importSessionId,
        IReadOnlyList<string> selectedItemIds,
        ImportOptions options,
        bool allowPartialScan = false,
        int? limit = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        IPhoneImportRunControl? runControl = null);

    /// <summary>
    /// The thumbnails of some items of a scan session (T34), read by the isolated helper into
    /// <paramref name="outputDirectory"/>; <paramref name="onReady"/> is called (any thread) as each file appears.
    /// Cancelling stops the helper before its next item (a stop file), and ends it if it doesn't stop at once.
    /// Implementations without a helper read nothing.
    /// </summary>
    Task<IPhoneThumbnailBatchResult> ThumbnailsAsync(
        string libraryPath,
        string sessionId,
        IReadOnlyList<string> candidateIds,
        string outputDirectory,
        Action<string>? onReady,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new IPhoneThumbnailBatchResult(false, IPhoneThumbnailBatchStatuses.Failed, [], 0, "HelperNotFound", "No iPhone helper."));
}

public interface IIPhoneWpdHelperProcessRunner
{
    Task<IPhoneWpdHelperRawProcessResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

public sealed record IPhoneWpdHelperRawProcessResult(
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    bool Killed);

public sealed class IPhoneWpdHelperProcessService : IIPhoneWpdHelperProcessService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <summary>
    /// With progress (the desktop's imports) an import has no fixed time limit, only this safety net: a large camera
    /// roll over USB 2 can take many hours. What ends a hung import is <see cref="DefaultImportStallTimeout"/>.
    /// </summary>
    private static readonly TimeSpan LongestImport = TimeSpan.FromHours(48);

    /// <summary>No progress and no heartbeat from the helper for this long: the iPhone stopped answering (T58).</summary>
    public static readonly TimeSpan DefaultImportStallTimeout = TimeSpan.FromMinutes(10);

    /// <summary>A scan that keeps reporting is never cut off by the clock; this is only the far safety net (T64).</summary>
    private static readonly TimeSpan LongestScan = IPhoneScanOptions.LongestScan;

    private readonly string? configuredCliPath;
    private readonly IIPhoneWpdHelperProcessRunner runner;
    private readonly TimeSpan importStallTimeout;

    public IPhoneWpdHelperProcessService(
        string? configuredCliPath = null,
        IIPhoneWpdHelperProcessRunner? runner = null,
        TimeSpan? importStallTimeout = null)
    {
        this.configuredCliPath = configuredCliPath;
        this.runner = runner ?? new IPhoneWpdHelperProcessRunner();
        this.importStallTimeout = importStallTimeout ?? DefaultImportStallTimeout;
    }

    public Task<IPhoneWpdHelperResult> DumpAsync(
        string libraryPath,
        int maxDepth = 5,
        int limit = 0,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var arguments = new List<string>
        {
            "--iphone-wpd-dump-json",
            libraryPath,
            "--max-depth",
            maxDepth.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--timeout-seconds",
            ToSeconds(timeout ?? TimeSpan.FromMinutes(15)).ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        if (limit > 0)
        {
            arguments.Add("--limit");
            arguments.Add(limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return RunJsonCommandAsync(
            libraryPath,
            arguments,
            timeout ?? TimeSpan.FromSeconds(902),
            cancellationToken);
    }

    public async Task<IPhoneWpdHelperResult> ScanAsync(
        string libraryPath,
        int limit = 0,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        IProgress<int>? found = null,
        IProgress<IPhoneScanProgress>? detail = null,
        IPhoneScanStep? step = null)
    {
        var requestDirectory = Path.Combine(Path.GetTempPath(), "PearlPhotos", "IPhoneHelperRequests");
        var requestName = $"iphone-scan-{Guid.NewGuid():N}";
        var requestPath = Path.Combine(requestDirectory, $"{requestName}.json");
        var progressPath = found is null ? null : Path.Combine(requestDirectory, $"{requestName}.progress.json");
        var limitTime = timeout ?? (found is null ? TimeSpan.FromMinutes(15) : LongestScan);
        var options = IPhoneScanOptions.Default with
        {
            TimeoutSeconds = ToSeconds(limitTime),
            ItemLimit = Math.Max(0, limit)
        };
        var request = new IPhoneHelperScanRequest(
            IPhoneHelperScanRequest.CurrentSchemaVersion,
            options,
            "Desktop",
            "DesktopFreshScan",
            "RequestFile",
            progressPath,
            RecheckUnchanged: step?.RecheckUnchanged ?? false,
            ReadForSeconds: step?.ReadForSeconds ?? 0,
            RecheckReadBeforeUtc: step?.RecheckReadBeforeUtc,
            AcceptShortListing: step?.AcceptShortListing ?? false,
            FreshSinceUtc: step?.FreshSinceUtc);
        var arguments = new[] { "--scan-iphone-json", libraryPath, "--request-file", requestPath };
        using var watch = new CancellationTokenSource();
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watcher = Task.CompletedTask;
        try
        {
            await IPhoneHelperScanRequestFile.WriteAsync(requestPath, request, cancellationToken).ConfigureAwait(false);
            if (found is not null)
            {
                watcher = WatchScanAsync(found, detail, progressPath!, importStallTimeout, stalled, watch.Token);
            }

            var result = await RunJsonCommandAsync(
                libraryPath,
                arguments,
                limitTime + TimeSpan.FromSeconds(2),
                stalled.Token).ConfigureAwait(false);
            if (stalled.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                var message = PearlText.Format(Strings.IPhoneHelper_ScanStalled, importStallTimeout.TotalMinutes);
                await WriteDiagnosticAsync(libraryPath, DiagnosticEventCodes.IPhoneWpdHelperTimedOut, message, CancellationToken.None).ConfigureAwait(false);
                return Failure(IPhoneWpdHelperStatuses.TimedOut, message, DiagnosticEventCodes.IPhoneWpdHelperTimedOut, null);
            }

            return result;
        }
        finally
        {
            watch.Cancel();
            await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (progressPath is not null && IPhoneScanProgressFile.TryRead(progressPath) is { } final)
            {
                found!.Report(final.Found);
                detail?.Report(final);
            }

            foreach (var path in new[] { requestPath, progressPath })
            {
                try
                {
                    if (path is not null)
                    {
                        File.Delete(path);
                    }
                }
                catch
                {
                    // Best-effort cleanup. The random request name is never reused.
                }
            }
        }
    }

    /// <summary>
    /// While the helper scans: passes on the count found so far each time its progress file changes. When the file
    /// hasn't changed for <paramref name="stallTimeout"/> (the helper writes it whenever WPD answers), the iPhone stopped
    /// answering: <paramref name="stalled"/> is cancelled, which ends the helper (T64).
    /// </summary>
    private static async Task WatchScanAsync(
        IProgress<int> found,
        IProgress<IPhoneScanProgress>? detail,
        string progressPath,
        TimeSpan stallTimeout,
        CancellationTokenSource stalled,
        CancellationToken cancellationToken)
    {
        var lastSeen = DateTime.MinValue;
        var lastActivity = DateTime.UtcNow;
        var lastCount = -1;
        while (!cancellationToken.IsCancellationRequested)
        {
            var written = File.Exists(progressPath) ? File.GetLastWriteTimeUtc(progressPath) : DateTime.MinValue;
            if (written != lastSeen && IPhoneScanProgressFile.TryRead(progressPath) is { } progress)
            {
                lastSeen = written;
                lastActivity = DateTime.UtcNow;
                detail?.Report(progress);
                if (progress.Found != lastCount)
                {
                    lastCount = progress.Found;
                    found.Report(progress.Found);
                }
            }

            if (DateTime.UtcNow - lastActivity > stallTimeout)
            {
                stalled.Cancel();
                return;
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IPhoneWpdHelperResult> ImportAsync(
        string libraryPath,
        string importSessionId,
        IReadOnlyList<string> selectedItemIds,
        ImportOptions options,
        bool allowPartialScan = false,
        int? limit = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        IPhoneImportRunControl? runControl = null)
    {
        var requestDirectory = Path.Combine(Path.GetTempPath(), "PearlPhotos", "IPhoneHelperRequests");
        var requestName = $"iphone-import-{Guid.NewGuid():N}";
        var requestPath = Path.Combine(requestDirectory, $"{requestName}.json");
        // Stop and progress (T32b): the helper replaces the progress file after each item and stops before the next
        // item once the stop file exists. Both are next to the request and removed with it.
        var progressPath = runControl is null ? null : Path.Combine(requestDirectory, $"{requestName}.progress.json");
        var stopPath = runControl is null ? null : Path.Combine(requestDirectory, $"{requestName}.stop");
        var heartbeatPath = progressPath is null ? null : IPhoneImportProgressFile.HeartbeatPath(progressPath);
        // T58: an import that is still moving is never cut off at a fixed time; one that stopped moving is (the watcher).
        var limitTime = timeout ?? (runControl is null ? TimeSpan.FromHours(2) : LongestImport);
        var request = new IPhoneHelperImportRequest(
            IPhoneHelperImportRequest.CurrentSchemaVersion,
            importSessionId,
            selectedItemIds,
            options,
            allowPartialScan,
            limit,
            ToSeconds(limitTime),
            progressPath,
            stopPath);
        var arguments = new List<string>
        {
            "--import-iphone-json",
            libraryPath,
            "--request-file",
            requestPath
        };

        using var watch = new CancellationTokenSource();
        using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watcher = Task.CompletedTask;
        IPhoneImportProgress? last = null;
        try
        {
            await IPhoneHelperImportRequestFile.WriteAsync(requestPath, request, cancellationToken).ConfigureAwait(false);
            if (runControl is not null)
            {
                watcher = WatchImportAsync(runControl, progressPath!, stopPath!, heartbeatPath!, importStallTimeout, stalled, watch.Token);
            }

            var result = await RunJsonCommandAsync(
                    libraryPath,
                    arguments,
                    limitTime + TimeSpan.FromSeconds(2),
                    stalled.Token)
                .ConfigureAwait(false);
            if (stalled.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                last = progressPath is null ? null : IPhoneImportProgressFile.TryRead(progressPath);
                await WriteDiagnosticAsync(
                        libraryPath,
                        DiagnosticEventCodes.IPhoneWpdHelperTimedOut,
                        $"Nothing came from the iPhone for {importStallTimeout.TotalMinutes:0} min; the import helper was ended after {last?.Processed ?? 0} of {last?.Total ?? selectedItemIds.Count} item(s).",
                        CancellationToken.None)
                    .ConfigureAwait(false);
                return NotRespondingResult(importSessionId, selectedItemIds.Count, last, options);
            }

            return result;
        }
        finally
        {
            watch.Cancel();
            await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (progressPath is not null && (last ?? IPhoneImportProgressFile.TryRead(progressPath)) is { } final)
            {
                runControl!.Progress?.Report(final);
            }

            foreach (var path in new[] { requestPath, progressPath, stopPath, heartbeatPath })
            {
                try
                {
                    if (path is not null)
                    {
                        File.Delete(path);
                    }
                }
                catch
                {
                    // Best-effort cleanup. The random request name is never reused.
                }
            }
        }
    }

    public async Task<IPhoneThumbnailBatchResult> ThumbnailsAsync(
        string libraryPath,
        string sessionId,
        IReadOnlyList<string> candidateIds,
        string outputDirectory,
        Action<string>? onReady,
        CancellationToken cancellationToken = default)
    {
        static IPhoneThumbnailBatchResult Failed(string code, string message)
            => new(false, IPhoneThumbnailBatchStatuses.Failed, [], 0, code, message);

        var cliPath = ResolveCliPath();
        if (cliPath is null)
        {
            return Failed("HelperNotFound", Strings.IPhoneHelper_NotFound);
        }

        if (GetHelperIdentityError(cliPath) is { } identityError)
        {
            return Failed("HelperVersionMismatch", identityError);
        }

        // A thumbnail is read in well under a second; the limit leaves room for a slow phone, and a stuck helper is ended.
        var timeout = TimeSpan.FromSeconds(Math.Min(60, 10 + 2 * candidateIds.Count));
        var requestDirectory = Path.Combine(Path.GetTempPath(), "PearlPhotos", "IPhoneHelperRequests");
        var requestName = $"iphone-thumbnails-{Guid.NewGuid():N}";
        var requestPath = Path.Combine(requestDirectory, $"{requestName}.json");
        var stopPath = Path.Combine(requestDirectory, $"{requestName}.stop");
        var request = new IPhoneHelperThumbnailRequest(
            IPhoneHelperThumbnailRequest.CurrentSchemaVersion,
            sessionId,
            candidateIds,
            outputDirectory,
            stopPath,
            IPhonePreviewThumbnailFetcher.DefaultMaxBytesPerItem,
            ToSeconds(timeout));
        using var kill = new CancellationTokenSource();
        using var watch = new CancellationTokenSource();
        var watcher = Task.CompletedTask;
        try
        {
            await IPhoneHelperThumbnailRequestFile.WriteAsync(requestPath, request, cancellationToken).ConfigureAwait(false);
            watcher = WatchThumbnailsAsync(candidateIds, outputDirectory, onReady, stopPath, cancellationToken, kill, watch.Token);
            IPhoneWpdHelperRawProcessResult raw;
            try
            {
                raw = await runner.RunAsync(cliPath, ["--iphone-thumbnails-json", libraryPath, "--request-file", requestPath], timeout + TimeSpan.FromSeconds(2), kill.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new IPhoneThumbnailBatchResult(true, IPhoneThumbnailBatchStatuses.Stopped, []);
            }

            if (raw.TimedOut)
            {
                return Failed("TimedOut", "The iPhone helper took too long to read thumbnails and was ended.");
            }

            try
            {
                return JsonSerializer.Deserialize<IPhoneThumbnailBatchResult>(raw.StandardOutput, JsonOptions)
                       ?? Failed("InvalidJson", "The iPhone helper returned no thumbnail result.");
            }
            catch (JsonException)
            {
                return Failed("InvalidJson", "The iPhone helper returned an invalid thumbnail result.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Failed(ex.GetType().Name, ex.Message);
        }
        finally
        {
            watch.Cancel();
            await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach (var path in new[] { requestPath, stopPath })
            {
                try
                {
                    File.Delete(path);
                }
                catch
                {
                    // Best-effort cleanup. The random request name is never reused.
                }
            }
        }
    }

    /// <summary>
    /// While the helper reads thumbnails: reports each file as it appears; once cancelled, writes the stop file and ends
    /// the helper if it hasn't stopped two seconds later.
    /// </summary>
    private static async Task WatchThumbnailsAsync(
        IReadOnlyList<string> candidateIds,
        string outputDirectory,
        Action<string>? onReady,
        string stopPath,
        CancellationToken stop,
        CancellationTokenSource kill,
        CancellationToken done)
    {
        var pending = new HashSet<string>(candidateIds, StringComparer.Ordinal);
        DateTime? stopWrittenAt = null;
        while (!done.IsCancellationRequested)
        {
            if (stop.IsCancellationRequested && stopWrittenAt is null)
            {
                try
                {
                    await File.WriteAllTextAsync(stopPath, "stop", CancellationToken.None).ConfigureAwait(false);
                    stopWrittenAt = DateTime.UtcNow;
                }
                catch (IOException)
                {
                    // Tried again on the next pass.
                }
            }

            if (stopWrittenAt is { } written && DateTime.UtcNow - written > TimeSpan.FromSeconds(2))
            {
                kill.Cancel();
            }

            foreach (var id in pending.ToArray())
            {
                if (File.Exists(IPhoneThumbnailCache.FileFor(outputDirectory, id)))
                {
                    pending.Remove(id);
                    onReady?.Invoke(id);
                }
            }

            try
            {
                await Task.Delay(150, done).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        // Files written in the helper's last moments.
        foreach (var id in pending.Where(id => File.Exists(IPhoneThumbnailCache.FileFor(outputDirectory, id))))
        {
            onReady?.Invoke(id);
        }
    }

    /// <summary>
    /// The import stopped because the iPhone stopped answering: what was imported is in the library (the helper records
    /// each item as it finishes), counted from its last progress; the rest stay on the iPhone for another import.
    /// </summary>
    private static IPhoneWpdHelperResult NotRespondingResult(string sessionId, int selectedCount, IPhoneImportProgress? last, ImportOptions options)
    {
        var total = last?.Total > 0 ? last.Total : selectedCount;
        var report = new IPhoneWpdHelperImportReport(
            sessionId,
            total,
            last?.Imported ?? 0,
            last?.SkippedDuplicates ?? 0,
            ImportedDuplicatesCount: 0,
            last?.Failed ?? 0,
            InaccessibleCount: 0,
            UnsupportedCount: 0,
            PossiblyICloudCount: 0,
            DeviceDisconnectedCount: 0,
            AccessDeniedCount: 0,
            options.SkipExactDuplicates,
            Warnings: [],
            ItemResults: [],
            UserMessage: Strings.IPhoneHelper_ImportStoppedNotResponding,
            Stopped: true,
            NotStartedCount: Math.Max(0, total - (last?.Processed ?? 0)),
            StopReason: IPhoneImportStopReasons.DeviceNotResponding);
        return new IPhoneWpdHelperResult(
            Ok: true,
            Backend: "WPD",
            Status: IPhoneWpdHelperStatuses.Cancelled,
            ElapsedMs: 0,
            DeviceCount: 0,
            Devices: [],
            CandidateCount: total,
            Candidates: [],
            Warnings: [],
            ErrorCode: DiagnosticEventCodes.IPhoneWpdHelperTimedOut,
            ErrorMessage: null,
            DiagnosticLogPath: null,
            ImportSessionId: sessionId,
            ImportReport: report);
    }

    /// <summary>
    /// While the helper imports: passes on its progress (when the file changed) and, once Stop is pressed, creates the
    /// stop file. Polled a few times a second; the helper's own result still carries the final counts. When neither the
    /// progress file nor the helper's heartbeat changed for <paramref name="stallTimeout"/>, the iPhone has stopped
    /// answering (a read that never returns): <paramref name="stalled"/> is cancelled, which ends the helper (T58).
    /// </summary>
    private static async Task WatchImportAsync(
        IPhoneImportRunControl runControl,
        string progressPath,
        string stopPath,
        string heartbeatPath,
        TimeSpan stallTimeout,
        CancellationTokenSource stalled,
        CancellationToken cancellationToken)
    {
        var lastSeen = DateTime.MinValue;
        var lastBeat = DateTime.MinValue;
        var lastActivity = DateTime.UtcNow;
        var stopWritten = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!stopWritten && runControl.StopToken.IsCancellationRequested)
            {
                try
                {
                    await File.WriteAllTextAsync(stopPath, "stop", CancellationToken.None).ConfigureAwait(false);
                    stopWritten = true;
                }
                catch (IOException)
                {
                    // Tried again on the next pass.
                }
            }

            var written = File.Exists(progressPath) ? File.GetLastWriteTimeUtc(progressPath) : DateTime.MinValue;
            if (written != lastSeen && IPhoneImportProgressFile.TryRead(progressPath) is { } progress)
            {
                lastSeen = written;
                lastActivity = DateTime.UtcNow;
                runControl.Progress?.Report(progress);
            }

            var beat = File.Exists(heartbeatPath) ? File.GetLastWriteTimeUtc(heartbeatPath) : DateTime.MinValue;
            if (beat != lastBeat)
            {
                lastBeat = beat;
                lastActivity = DateTime.UtcNow;
            }

            if (DateTime.UtcNow - lastActivity > stallTimeout)
            {
                stalled.Cancel();
                return;
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IPhoneWpdHelperResult> RunJsonCommandAsync(
        string libraryPath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var cliPath = ResolveCliPath();
        if (cliPath is null)
        {
            var missing = Failure(
                IPhoneWpdHelperStatuses.Failed,
                Strings.IPhoneHelper_NotFound,
                "HelperNotFound",
                diagnosticLogPath: null);
            await WriteDiagnosticAsync(libraryPath, DiagnosticEventCodes.IPhoneWpdHelperCrashed, missing.ErrorMessage ?? "iPhone helper CLI was not found.", cancellationToken).ConfigureAwait(false);
            return missing;
        }

        var identityError = GetHelperIdentityError(cliPath);
        if (identityError is not null)
        {
            return Failure(IPhoneWpdHelperStatuses.Failed, identityError, "HelperVersionMismatch", null);
        }

        IPhoneWpdHelperRawProcessResult raw;
        try
        {
            raw = await runner.RunAsync(cliPath, arguments, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var logPath = await WriteHelperLogAsync(libraryPath, arguments, "", "Desktop cancelled iPhone helper process.", null, CancellationToken.None).ConfigureAwait(false);
            return Failure(IPhoneWpdHelperStatuses.Cancelled, "iPhone helper process was cancelled. No files were copied by the cancelled Desktop operation.", DiagnosticEventCodes.IPhoneWpdHelperTimedOut, logPath);
        }
        catch (Exception ex)
        {
            var logPath = await WriteHelperLogAsync(libraryPath, arguments, "", ex.ToString(), null, cancellationToken).ConfigureAwait(false);
            await WriteDiagnosticAsync(libraryPath, DiagnosticEventCodes.IPhoneWpdHelperCrashed, PearlText.Format(Strings.IPhoneHelper_CouldNotStart, ex.Message), cancellationToken).ConfigureAwait(false);
            return Failure(IPhoneWpdHelperStatuses.Crashed, PearlText.Format(Strings.IPhoneHelper_CouldNotStart, ex.Message), ex.GetType().Name, logPath);
        }

        if (raw.TimedOut)
        {
            var logPath = await WriteHelperLogAsync(libraryPath, arguments, raw.StandardOutput, raw.StandardError, raw.ExitCode, CancellationToken.None).ConfigureAwait(false);
            await WriteDiagnosticAsync(libraryPath, DiagnosticEventCodes.IPhoneWpdHelperTimedOut, "Isolated iPhone WPD helper timed out and was killed by Desktop.", CancellationToken.None).ConfigureAwait(false);
            return Failure(IPhoneWpdHelperStatuses.TimedOut, "iPhone scan timed out. No files were copied.", DiagnosticEventCodes.IPhoneWpdHelperTimedOut, logPath);
        }

        IPhoneWpdHelperResult? parsed = null;
        try
        {
            parsed = JsonSerializer.Deserialize<IPhoneWpdHelperResult>(raw.StandardOutput, JsonOptions);
        }
        catch (JsonException)
        {
            // Handled below with a diagnostic log containing the raw helper output.
        }

        if (parsed is null)
        {
            var logPath = await WriteHelperLogAsync(libraryPath, arguments, raw.StandardOutput, raw.StandardError, raw.ExitCode, CancellationToken.None).ConfigureAwait(false);
            await WriteDiagnosticAsync(libraryPath, DiagnosticEventCodes.IPhoneWpdHelperCrashed, "Isolated iPhone WPD helper returned invalid JSON.", CancellationToken.None).ConfigureAwait(false);
            return Failure(IPhoneWpdHelperStatuses.InvalidJson, Strings.IPhoneHelper_ScanInvalidOutput, "InvalidJson", logPath);
        }

        if (raw.ExitCode is not 0 && parsed.Ok)
        {
            var logPath = await WriteHelperLogAsync(libraryPath, arguments, raw.StandardOutput, raw.StandardError, raw.ExitCode, CancellationToken.None).ConfigureAwait(false);
            return parsed with
            {
                Ok = false,
                Status = IPhoneWpdHelperStatuses.FailedExitCode,
                ErrorCode = "FailedExitCode",
                ErrorMessage = PearlText.Format(Strings.IPhoneHelper_ExitedWithCode, raw.ExitCode),
                DiagnosticLogPath = logPath
            };
        }

        if (!string.IsNullOrWhiteSpace(raw.StandardError) || raw.ExitCode is not 0)
        {
            var logPath = await WriteHelperLogAsync(libraryPath, arguments, raw.StandardOutput, raw.StandardError, raw.ExitCode, CancellationToken.None).ConfigureAwait(false);
            parsed = parsed with { DiagnosticLogPath = parsed.DiagnosticLogPath ?? logPath };
        }

        return parsed;
    }

    private string? ResolveCliPath()
    {
        if (!string.IsNullOrWhiteSpace(configuredCliPath) && File.Exists(configuredCliPath))
        {
            return configuredCliPath;
        }

        var baseDirectory = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDirectory, "..", "Cli", "PearlPhotos.App.exe"),
            Path.Combine(baseDirectory, "PearlPhotos.App.exe")
        };
#if DEBUG
        // T92 (T85 review, 11): paths from the current folder only in a developer's build. An installed Pearl starts the
        // helper next to itself and never an exe someone left in the folder Pearl was started from.
        candidates.AddRange(
        [
            Path.Combine(Environment.CurrentDirectory, "artifacts", "PearlPhotos-dev-win-x64", "Cli", "PearlPhotos.App.exe"),
            Path.Combine(Environment.CurrentDirectory, "artifacts", "PearlPhotos-mvp-rc-win-x64", "Cli", "PearlPhotos.App.exe"),
            Path.Combine(Environment.CurrentDirectory, "src", "PearlPhotos.App", "bin", "Debug", "net8.0", "PearlPhotos.App.exe"),
            Path.Combine(Environment.CurrentDirectory, "src", "PearlPhotos.App", "bin", "Release", "net8.0", "PearlPhotos.App.exe")
        ]);
#endif

        return candidates
            .Select(Path.GetFullPath)
            .FirstOrDefault(File.Exists);
    }

    internal static string? GetHelperIdentityError(string cliPath)
    {
        try
        {
            var helperVersion = FileVersionInfo.GetVersionInfo(cliPath).ProductVersion;
            var desktopVersion = typeof(IPhoneWpdHelperProcessService).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion;
            return GetVersionIdentityError(helperVersion, desktopVersion);
        }
        catch (Exception ex)
        {
            // T92 (T85 review, 11): a helper whose build cannot be checked is not started.
            return PearlText.Format(Strings.IPhoneHelper_BuildUnchecked, ex.GetType().Name);
        }
    }

    internal static string? GetVersionIdentityError(string? helperVersion, string? desktopVersion)
    {
        var helperCommit = BuildCommit(helperVersion);
        var desktopCommit = BuildCommit(desktopVersion);
        return helperCommit is not null && desktopCommit is not null
               && !string.Equals(helperCommit, desktopCommit, StringComparison.OrdinalIgnoreCase)
            ? PearlText.Format(Strings.IPhoneHelper_BuildMismatch, helperCommit, desktopCommit)
            : null;
    }

    private static string? BuildCommit(string? version)
    {
        var index = version?.IndexOf('+') ?? -1;
        return index >= 0 && index + 1 < version!.Length ? version[(index + 1)..] : null;
    }

    private static int ToSeconds(TimeSpan timeout)
        => Math.Max(1, (int)Math.Ceiling(timeout.TotalSeconds));

    private static IPhoneWpdHelperResult Failure(
        string status,
        string message,
        string errorCode,
        string? diagnosticLogPath)
    {
        // T110: a helper that crashed, said nonsense or timed out goes into the work log with where its own log is.
        var crashed = status is IPhoneWpdHelperStatuses.Crashed or IPhoneWpdHelperStatuses.InvalidJson or IPhoneWpdHelperStatuses.FailedExitCode;
        PearlLog.Write(crashed ? PearlLogLevel.Error : PearlLogLevel.Warning, "iphone-helper", $"{status} ({errorCode}): {message} Helper log: {diagnosticLogPath ?? "-"}", null);
        return new(
            Ok: false,
            Backend: "WPD",
            Status: status,
            ElapsedMs: 0,
            DeviceCount: 0,
            Devices: [],
            CandidateCount: 0,
            Candidates: [],
            Warnings: [],
            ErrorCode: errorCode,
            ErrorMessage: message,
            DiagnosticLogPath: diagnosticLogPath,
            TerminationReason: status switch
            {
                IPhoneWpdHelperStatuses.TimedOut => IPhoneScanTerminationReasons.TimedOut,
                IPhoneWpdHelperStatuses.Cancelled => IPhoneScanTerminationReasons.Cancelled,
                IPhoneWpdHelperStatuses.Crashed or IPhoneWpdHelperStatuses.InvalidJson or IPhoneWpdHelperStatuses.FailedExitCode
                    => IPhoneScanTerminationReasons.HelperCrashed,
                _ => IPhoneScanTerminationReasons.UnknownFailure
            });
    }

    private static async Task<string> WriteHelperLogAsync(
        string libraryPath,
        IReadOnlyList<string> arguments,
        string stdout,
        string stderr,
        int? exitCode,
        CancellationToken cancellationToken)
    {
        var root = string.IsNullOrWhiteSpace(libraryPath) ? null : Path.GetFullPath(libraryPath);
        var logDirectory = root is not null
            ? Path.Combine(root, "Logs", "IPhoneHelper")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PearlPhotos", "Logs", "IPhoneHelper");
        Directory.CreateDirectory(logDirectory);
        var path = Path.Combine(logDirectory, $"iphone-helper-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}.log");
        var text = string.Join(
            Environment.NewLine,
            [
                $"timestamp_utc={DateTimeOffset.UtcNow:O}",
                $"exit_code={exitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}",
                $"arguments={string.Join(' ', arguments.Select(RedactArgument))}",
                "stdout:",
                stdout,
                "stderr:",
                stderr
            ]);
        await File.WriteAllTextAsync(path, text, cancellationToken).ConfigureAwait(false);
        return path;
    }

    private static string RedactArgument(string value)
        => value.Contains("DEVICE", StringComparison.OrdinalIgnoreCase)
            ? "[redacted-device-argument]"
            : value;

    private static async Task WriteDiagnosticAsync(
        string libraryPath,
        string code,
        string message,
        CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(libraryPath))
            {
                return;
            }

            var paths = LibraryPaths.FromRoot(libraryPath);
            await new DiagnosticEventRepository(paths).AddAsync(
                    new DiagnosticEvent(
                        Id: AssetId.New().Value,
                        Severity: DiagnosticSeverity.Warning,
                        Module: DiagnosticModules.DeviceImport,
                        EventCode: code,
                        Message: message,
                        CreatedAtUtc: DateTimeOffset.UtcNow),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // Diagnostics must never make Desktop crash recovery fail.
        }
    }
}

public sealed class IPhoneWpdHelperProcessRunner : IIPhoneWpdHelperProcessRunner
{
    public async Task<IPhoneWpdHelperRawProcessResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // The helper writes UTF-8 when it is read like this (T60): Windows' own messages keep their letters.
            StandardOutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        // The helper's few words for people (not enough space, a folder not writable) in Pearl's language (T86).
        process.StartInfo.Environment[PearlPhotos.Core.Localization.PearlLanguage.HelperLanguageVariable] =
            PearlPhotos.Core.Localization.PearlLanguage.IsRussian ? "Russian" : "English";

        // T92 (T85 review, 13j): a request cancelled before the helper starts never starts it (a Kill would be skipped).
        cancellationToken.ThrowIfCancellationRequested();
        process.Start();
        // T92 (T85 review, 8): the helper lives in Pearl's job: when Pearl's process ends, closed or crashed, Windows
        // ends the helper too, instead of it reading on for hours without a window and holding the library's lock.
        HelperJob.Assign(process);
        using var run = HelperJob.Track();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var waitTask = process.WaitForExitAsync(timeoutSource.Token);
        var completed = await Task.WhenAny(waitTask, Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);
        if (completed != waitTask)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Process may already have exited.
            }

            try
            {
                // T92 (T85 review, 10): a helper stuck in a driver call may not end even when killed; Pearl waits at
                // most 10 s for it and reports the run as ended, instead of an import or scan that never finishes.
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(KillWait).ConfigureAwait(false);
            }
            catch
            {
                // Best effort only after timeout.
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            var stdout = await SafeReadAsync(stdoutTask).ConfigureAwait(false);
            var stderr = await SafeReadAsync(stderrTask).ConfigureAwait(false);
            return new IPhoneWpdHelperRawProcessResult(null, stdout, stderr, TimedOut: true, Killed: true);
        }

        await waitTask.ConfigureAwait(false);
        return new IPhoneWpdHelperRawProcessResult(
            process.ExitCode,
            await stdoutTask.ConfigureAwait(false),
            await stderrTask.ConfigureAwait(false),
            TimedOut: false,
            Killed: false);
    }

    /// <summary>The longest wait for a killed helper to end.</summary>
    internal static TimeSpan KillWait { get; set; } = TimeSpan.FromSeconds(10);

    private static async Task<string> SafeReadAsync(Task<string> task)
    {
        try
        {
            // A helper that could not be ended still holds its output open: what it wrote so far, or nothing.
            return await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            return "";
        }
    }
}
