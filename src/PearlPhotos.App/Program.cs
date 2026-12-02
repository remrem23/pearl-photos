using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;
using System.Text.Json;

namespace PearlPhotos.App;

public static class AssemblyMarker
{
}

public static partial class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    public static async Task<int> Main(string[] args)
    {
        // The command line speaks English; started by Pearl's desktop as its iPhone helper, the language Pearl speaks (T86).
        PearlPhotos.Core.Localization.PearlLanguage.Apply(
            Enum.TryParse<PearlPhotos.Core.Localization.UiLanguage>(
                Environment.GetEnvironmentVariable(PearlPhotos.Core.Localization.PearlLanguage.HelperLanguageVariable), out var language)
                ? language
                : PearlPhotos.Core.Localization.UiLanguage.English);

        // Read by Pearl's desktop (the iPhone helper): text goes out as UTF-8, so a Russian Windows error message arrives
        // as Windows wrote it, not in the console's code page (T60). A console of one's own keeps its code page.
        if (Console.IsOutputRedirected || Console.IsErrorRedirected)
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

        try
        {
            return await MainCore(args).ConfigureAwait(false);
        }
        catch (LibraryLockException ex)
        {
            WriteLockFailure(ex);
            return 1;
        }
        catch (CatalogMissingException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("Run --recovery-status <library-path> to see the catalog backups that can be restored.");
            return 2;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 11 or 26)
        {
            Console.Error.WriteLine("The library catalog is damaged. Nothing was changed.");
            Console.Error.WriteLine("Run --recovery-status <library-path> to see the catalog backups that can be restored.");
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (LibraryInUseException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 5 || ex.SqliteErrorCode == 6)
        {
            Console.Error.WriteLine("Library database is busy or locked by another Pearl Photos process. Close the other process or try again.");
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("migration", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("schema", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("busy", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> MainCore(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Pearl Photos skeleton initialized.");
            return 0;
        }

        if (await TryRunHealthCommandAsync(args).ConfigureAwait(false) is { } healthExitCode)
        {
            return healthExitCode;
        }

        if (args.Length == 1 && string.Equals(args[0], "--version", StringComparison.Ordinal))
        {
            return VersionAsync();
        }

        if (args.Length == 1 && string.Equals(args[0], "--settings-show", StringComparison.Ordinal))
        {
            return await SettingsShowAsync().ConfigureAwait(false);
        }

        if (args.Length == 1 && string.Equals(args[0], "--settings-reset-onboarding", StringComparison.Ordinal))
        {
            return await SettingsResetOnboardingAsync().ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--settings-set-library", StringComparison.Ordinal))
        {
            return await SettingsSetLibraryAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--settings-set-theme", StringComparison.Ordinal))
        {
            return await SettingsSetThemeAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--create-library", StringComparison.Ordinal))
        {
            return await CreateLibraryAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--init-db", StringComparison.Ordinal))
        {
            return await InitializeDatabaseAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--library-lock-status", StringComparison.Ordinal))
        {
            return await LibraryLockStatusAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--plan-asset-path", StringComparison.Ordinal))
        {
            return await PlanAssetPathAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--scan-folder", StringComparison.Ordinal))
        {
            return await ScanFolderAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length >= 3 && args.Length <= 5 && string.Equals(args[0], "--import-folder", StringComparison.Ordinal))
        {
            if (!TryParseImportOptions(args.Skip(3), out var options, out var error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine("Usage: PearlPhotos.App --import-folder <library-path> <folder-path> [--skip-duplicates|--allow-duplicates]");
                return 2;
            }

            return await ImportFolderAsync(args[1], args[2], options).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--list-library-folders", StringComparison.Ordinal))
        {
            return await ListLibraryFoldersAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--add-library-folder", StringComparison.Ordinal))
        {
            return await AddLibraryFolderAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length >= 3 && string.Equals(args[0], "--backup-photos", StringComparison.Ordinal))
        {
            // [--io-priority 0|1|2] [--no-flush]: for measuring (T114).
            var priorityAt = Array.IndexOf(args, "--io-priority");
            var priority = priorityAt > 0 && priorityAt + 1 < args.Length && int.TryParse(args[priorityAt + 1], out var parsed) ? parsed : PhotoBackupDisk.DefaultIoPriority;
            return await BackupPhotosAsync(args[1], args[2], priority, !args.Contains("--no-flush", StringComparer.Ordinal), args.Contains("--write-through", StringComparer.Ordinal)).ConfigureAwait(false);
        }

        if ((args.Length == 3 || args.Length == 4) && string.Equals(args[0], "--remove-library-folder", StringComparison.Ordinal))
        {
            var confirmed = args.Length == 4 && string.Equals(args[3], "--confirm", StringComparison.Ordinal);
            if (!confirmed)
            {
                Console.Error.WriteLine("Usage: PearlPhotos.App --remove-library-folder <library-path> <folder-id-or-path> --confirm");
                return 2;
            }

            return await RemoveLibraryFolderAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--set-default-import-folder", StringComparison.Ordinal))
        {
            return await SetDefaultImportFolderAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--rescan-library-folder", StringComparison.Ordinal))
        {
            return await RescanLibraryFolderAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--detect-iphones", StringComparison.Ordinal))
        {
            return await DetectIPhonesAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--scan-iphone", StringComparison.Ordinal))
        {
            if (!TryParseIPhoneScanOptions(args.Skip(2).ToArray(), out var verbose, out var timeoutSeconds, out var limit, out var error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine("Usage: PearlPhotos.App --scan-iphone <library-path> [--verbose] [--limit N] [--timeout-seconds N]");
                return 2;
            }

            return await ScanIPhoneAsync(args[1], verbose, timeoutSeconds, limit).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--scan-iphone-json", StringComparison.Ordinal))
        {
            if (args.Length == 4 && string.Equals(args[2], "--request-file", StringComparison.Ordinal))
            {
                try
                {
                    var request = await IPhoneHelperScanRequestFile.ReadAsync(args[3]).ConfigureAwait(false);
                    if (!IPhoneImportProgressFile.IsBesideRequest(args[3], request.ProgressFilePath))
                    {
                        throw new InvalidDataException("The iPhone scan progress file must be next to the request file.");
                    }

                    return await ScanIPhoneJsonAsync(args[1], request).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    WriteJsonResult(IPhoneJsonFailure("InvalidArguments", ex.Message));
                    return 2;
                }
            }

            if (!TryParseIPhoneScanOptions(args.Skip(2).ToArray(), out _, out var timeoutSeconds, out var limit, out var error))
            {
                WriteJsonResult(IPhoneJsonFailure("InvalidArguments", error));
                return 2;
            }

            var options = IPhoneScanOptions.Default with { TimeoutSeconds = timeoutSeconds, ItemLimit = limit };
            return await ScanIPhoneJsonAsync(
                args[1],
                new IPhoneHelperScanRequest(
                    IPhoneHelperScanRequest.CurrentSchemaVersion,
                    options,
                    "CLI",
                    "NormalJsonScan",
                    "CommandLine")).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--iphone-wpd-properties", StringComparison.Ordinal))
        {
            // Read only: every WPD property of a few media objects of each kind (T58 diagnostics).
            var perKind = args.Length >= 4 && args[2] == "--per-kind" && int.TryParse(args[3], out var parsed) ? Math.Clamp(parsed, 1, 20) : 3;
            return await IPhoneWpdPropertiesAsync(perKind).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--iphone-folder-record", StringComparison.Ordinal))
        {
            return await IPhoneFolderRecordAsync(args).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--iphone-thumbnails-only", StringComparison.Ordinal))
        {
            var onlyApi = new WpdPortableDeviceApi();
            var onlyDevice = (await onlyApi.ListDevicesAsync().ConfigureAwait(false)).FirstOrDefault(WpdDeviceMatcher.LooksLikeIPhone);
            if (onlyDevice is null)
            {
                Console.WriteLine("No iPhone. Nothing was read.");
                return 1;
            }

            foreach (var line in onlyApi.ProbeThumbnailsOnly(onlyDevice.DeviceId, File.ReadAllLines(args[1])))
            {
                Console.WriteLine(line);
            }

            return 0;
        }

        if (args.Length == 3 && string.Equals(args[0], "--iphone-read-numbers", StringComparison.Ordinal))
        {
            var numbersApi = new WpdPortableDeviceApi();
            var numbersDevice = (await numbersApi.ListDevicesAsync().ConfigureAwait(false)).FirstOrDefault(WpdDeviceMatcher.LooksLikeIPhone);
            if (numbersDevice is null)
            {
                Console.WriteLine("No iPhone. Nothing was read.");
                return 1;
            }

            var reads = await numbersApi.ProbeObjectNumbersAsync(numbersDevice.DeviceId, await File.ReadAllLinesAsync(args[1]).ConfigureAwait(false)).ConfigureAwait(false);
            await File.WriteAllTextAsync(args[2], JsonSerializer.Serialize(reads, JsonOptions)).ConfigureAwait(false);
            Console.WriteLine($"read {reads.Count}; readable {reads.Count(read => read.Readable)}");
            return 0;
        }

        if (args.Length == 1 && string.Equals(args[0], "--iphone-folder-probe", StringComparison.Ordinal))
        {
            var probeApi = new WpdPortableDeviceApi();
            var probeDevice = (await probeApi.ListDevicesAsync().ConfigureAwait(false)).FirstOrDefault(WpdDeviceMatcher.LooksLikeIPhone);
            if (probeDevice is null)
            {
                Console.WriteLine("No iPhone. Nothing was read.");
                return 1;
            }

            foreach (var line in probeApi.ProbePhotoFolders(probeDevice.DeviceId, passes: 3))
            {
                Console.WriteLine(line);
            }

            return 0;
        }

        if (args.Length is 1 or 2 && string.Equals(args[0], "--iphone-thumbnail-probe", StringComparison.Ordinal))
        {
            var thumbApi = new WpdPortableDeviceApi();
            var thumbDevice = (await thumbApi.ListDevicesAsync().ConfigureAwait(false)).FirstOrDefault(WpdDeviceMatcher.LooksLikeIPhone);
            if (thumbDevice is null)
            {
                Console.WriteLine("No iPhone. Nothing was read.");
                return 1;
            }

            foreach (var line in await thumbApi.ProbeThumbnailsAsync(thumbDevice.DeviceId, args.Length == 2 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 40).ConfigureAwait(false))
            {
                Console.WriteLine(line);
            }

            return 0;
        }

        if (args.Length >= 3 && string.Equals(args[0], "--iphone-scan-timing", StringComparison.Ordinal))
        {
            // Read only (T73a): where a first scan spends its time, written to --out as text, JSON and hashed file identities.
            var options = args.Skip(1).Chunk(2).Where(pair => pair.Length == 2).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
            if (!options.TryGetValue("--out", out var outDirectory))
            {
                Console.Error.WriteLine("Usage: PearlPhotos.App --iphone-scan-timing --out <folder> [--label <name>] [--sample <files>] [--first-read all|needed|name-only|bulk]");
                return 2;
            }

            var sample = options.TryGetValue("--sample", out var sampleText) && int.TryParse(sampleText, out var parsedSample) ? parsedSample : 200;
            var firstRead = options.TryGetValue("--first-read", out var firstReadText) && Enum.TryParse<WpdFirstRead>(firstReadText.Replace("-", ""), ignoreCase: true, out var parsedRead) ? parsedRead : WpdFirstRead.All;
            return await IPhoneScanTimingAsync(outDirectory, options.GetValueOrDefault("--label", "timing"), sample, firstRead).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--iphone-scan-timing-compare", StringComparison.Ordinal))
        {
            // No device: two runs' hashed identities, matched by persistent id (T73a).
            var comparison = IPhoneScanTimingSummary.Compare(
                IPhoneScanTimingSummary.ParseIdentityLines(File.ReadLines(args[1])),
                IPhoneScanTimingSummary.ParseIdentityLines(File.ReadLines(args[2])));
            Console.WriteLine($"Files before {comparison.Before}, after {comparison.After}");
            Console.WriteLine($"Same persistent id: {comparison.SamePersistentId}; of them the same object id {comparison.SamePersistentIdSameObjectId}, the same name and size {comparison.SamePersistentIdSameNameAndSize}");
            Console.WriteLine($"Known by name and size under a persistent id not seen before: {comparison.NameAndSizeWithoutTheirPersistentId}");
            return 0;
        }

        if (args.Length >= 2 && string.Equals(args[0], "--iphone-wpd-dump", StringComparison.Ordinal))
        {
            if (!TryParseWpdDiagnosticsOptions(args.Skip(2).ToArray(), out var maxDepth, out var limit, out var timeoutSeconds, out var error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine("Usage: PearlPhotos.App --iphone-wpd-dump <library-path> [--max-depth N] [--limit N] [--timeout-seconds N]");
                return 2;
            }

            return await IPhoneWpdDumpAsync(args[1], maxDepth, limit, timeoutSeconds).ConfigureAwait(false);
        }

        if (args.Length == 4 && string.Equals(args[0], "--iphone-scan-session-diff", StringComparison.Ordinal))
        {
            return await DiffIPhoneScanSessionsAsync(args[1], args[2], args[3]).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--iphone-wpd-dump-json", StringComparison.Ordinal))
        {
            if (!TryParseWpdDiagnosticsOptions(args.Skip(2).ToArray(), out var maxDepth, out var limit, out var timeoutSeconds, out var error))
            {
                WriteJsonResult(IPhoneJsonFailure("InvalidArguments", error));
                return 2;
            }

            return await IPhoneWpdDumpJsonAsync(args[1], maxDepth, limit, timeoutSeconds).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--iphone-wpd-scan", StringComparison.Ordinal))
        {
            if (!TryParseWpdScanOptions(args.Skip(2).ToArray(), out var limit, out var timeoutSeconds, out var error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine("Usage: PearlPhotos.App --iphone-wpd-scan <library-path> [--limit N] [--timeout-seconds N]");
                return 2;
            }

            return await IPhoneWpdScanAsync(args[1], limit, timeoutSeconds).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--iphone-wpd-scan-json", StringComparison.Ordinal))
        {
            if (!TryParseWpdScanOptions(args.Skip(2).ToArray(), out var limit, out var timeoutSeconds, out var error))
            {
                WriteJsonResult(IPhoneJsonFailure("InvalidArguments", error));
                return 2;
            }

            return await IPhoneWpdScanJsonAsync(args[1], limit, timeoutSeconds).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--iphone-count-compare", StringComparison.Ordinal))
        {
            if (!TryParseTimeoutOnlyOptions(args.Skip(2).ToArray(), out var timeoutSeconds, out var error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine("Usage: PearlPhotos.App --iphone-count-compare <library-path> [--timeout-seconds N]");
                return 2;
            }

            return await IPhoneCountCompareAsync(args[1], timeoutSeconds).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--iphone-shell-dcim-count", StringComparison.Ordinal))
        {
            if (!TryParseTimeoutOnlyOptions(args.Skip(2).ToArray(), out var timeoutSeconds, out var error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine("Usage: PearlPhotos.App --iphone-shell-dcim-count <library-path> [--timeout-seconds N]");
                return 2;
            }

            return await IPhoneShellDcimCountAsync(args[1], timeoutSeconds).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--iphone-photoimport-count", StringComparison.Ordinal))
        {
            if (!TryParseTimeoutOnlyOptions(args.Skip(2).ToArray(), out var timeoutSeconds, out var error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine("Usage: PearlPhotos.App --iphone-photoimport-count <library-path> [--timeout-seconds N]");
                return 2;
            }

            return await IPhonePhotoImportCountAsync(args[1], timeoutSeconds).ConfigureAwait(false);
        }

        if (args.Length >= 3 && string.Equals(args[0], "--iphone-scan-items", StringComparison.Ordinal))
        {
            return await ListIPhoneScanItemsAsync(args[1], args[2], args.Skip(3).ToArray()).ConfigureAwait(false);
        }

        if (args.Length >= 3 && string.Equals(args[0], "--iphone-select-items", StringComparison.Ordinal))
        {
            return await SelectIPhoneItemsAsync(args[1], args[2], args.Skip(3).ToArray()).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--iphone-clear-selection", StringComparison.Ordinal))
        {
            return await ClearIPhoneSelectionAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length >= 3 && string.Equals(args[0], "--iphone-select-eligible", StringComparison.Ordinal))
        {
            return await SelectEligibleIPhoneItemsAsync(args[1], args[2], args.Skip(3).ToArray()).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--iphone-selected-count", StringComparison.Ordinal))
        {
            return await CountSelectedIPhoneItemsAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--import-iphone", StringComparison.Ordinal))
        {
            if (!TryParseIPhoneImportOptions(args.Skip(2).ToArray(), out var options, out var sessionId, out var selectedItemIds, out var limit, out var allowPartialScan, out var verbose, out var timeoutSeconds, out var error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine("Usage: PearlPhotos.App --import-iphone <library-path> --destination-folder <folder-path> --session <import-session-id> [--items <id1,id2,...>] [--allow-partial-scan] [--skip-duplicates|--allow-duplicates] [--limit <N>] [--verbose] [--timeout-seconds N]");
                return 2;
            }

            return await ImportIPhoneAsync(args[1], options, sessionId, selectedItemIds, limit, allowPartialScan, verbose, timeoutSeconds).ConfigureAwait(false);
        }

        if (args.Length == 4 && string.Equals(args[0], "--iphone-thumbnails-json", StringComparison.Ordinal)
            && string.Equals(args[2], "--request-file", StringComparison.Ordinal))
        {
            return await IPhoneThumbnailsJsonAsync(args[1], args[3]).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--import-iphone-json", StringComparison.Ordinal))
        {
            if (args.Length == 4 && string.Equals(args[2], "--request-file", StringComparison.Ordinal))
            {
                try
                {
                    var request = await IPhoneHelperImportRequestFile.ReadAsync(args[3]).ConfigureAwait(false);
                    if (!IPhoneImportProgressFile.IsBesideRequest(args[3], request.ProgressFilePath)
                        || !IPhoneImportProgressFile.IsBesideRequest(args[3], request.StopFilePath))
                    {
                        throw new InvalidDataException("iPhone helper progress and stop files must be next to the request file.");
                    }

                    return await ImportIPhoneJsonAsync(
                            args[1],
                            request.Options,
                            request.SessionId,
                            request.SelectedItemIds,
                            request.Limit,
                            request.AllowPartialScan,
                            request.TimeoutSeconds,
                            request.ProgressFilePath,
                            request.StopFilePath)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
                {
                    WriteJsonResult(IPhoneJsonFailure("InvalidRequestFile", ex.Message));
                    return 2;
                }
            }

            if (!TryParseIPhoneImportOptions(args.Skip(2).ToArray(), out var options, out var sessionId, out var selectedItemIds, out var limit, out var allowPartialScan, out _, out var timeoutSeconds, out var error))
            {
                WriteJsonResult(IPhoneJsonFailure("InvalidArguments", error));
                return 2;
            }

            return await ImportIPhoneJsonAsync(args[1], options, sessionId, selectedItemIds, limit, allowPartialScan, timeoutSeconds).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--iphone-import-request-summary-json", StringComparison.Ordinal))
        {
            try
            {
                var request = await IPhoneHelperImportRequestFile.ReadAsync(args[1]).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = true,
                    schema_version = request.SchemaVersion,
                    selected_count = request.SelectedItemIds.Count,
                    skip_exact_duplicates = request.Options.SkipExactDuplicates,
                    has_destination = !string.IsNullOrWhiteSpace(request.Options.DestinationFolderPath)
                        || !string.IsNullOrWhiteSpace(request.Options.DestinationFolderId),
                    allow_partial_scan = request.AllowPartialScan
                }, JsonOptions));
                return 0;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOptions));
                return 2;
            }
        }

        if ((args.Length == 2 || args.Length == 4) && string.Equals(args[0], "--pair-live-photos", StringComparison.Ordinal))
        {
            if (args.Length == 4 && !string.Equals(args[2], "--import-session", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("Usage: PearlPhotos.App --pair-live-photos <library-path> [--import-session <id>]");
                return 2;
            }

            return await PairLivePhotosAsync(args[1], args.Length == 4 ? args[3] : null).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--list-live-photos", StringComparison.Ordinal))
        {
            return await ListLivePhotosAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--list-jobs", StringComparison.Ordinal))
        {
            return await ListJobsAsync(args[1]).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--run-jobs", StringComparison.Ordinal))
        {
            return await RunJobsAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if (args.Length >= 2 && args.Length <= 4 && string.Equals(args[0], "--generate-thumbnails", StringComparison.Ordinal))
        {
            var verifyAll = args.Skip(2).Contains("--all", StringComparer.Ordinal);
            var limitArgument = args.Skip(2).FirstOrDefault(argument => !string.Equals(argument, "--all", StringComparison.Ordinal));
            return await GenerateThumbnailsAsync(args[1], limitArgument, verifyAll).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--live-photo-audit", StringComparison.Ordinal))
        {
            return await LivePhotoAudit.RunAsync(args[1], args.Skip(2).ToArray()).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--benchmark-catalog", StringComparison.Ordinal))
        {
            return await CatalogBenchmark.RunAsync(args[1], args.Skip(2).ToArray()).ConfigureAwait(false);
        }

        if (args.Length >= 3 && string.Equals(args[0], "--benchmark-thumbnails", StringComparison.Ordinal))
        {
            return await ThumbnailBenchmark.RunAsync(args[1], args[2], args.Skip(3).ToArray()).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--list-thumbnails", StringComparison.Ordinal))
        {
            return await ListThumbnailsAsync(args[1]).ConfigureAwait(false);
        }

        if ((args.Length == 3 || args.Length == 5) && string.Equals(args[0], "--extract-metadata", StringComparison.Ordinal))
        {
            if (args.Length == 5 && !string.Equals(args[3], "--exiftool", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("Usage: PearlPhotos.App --extract-metadata <library-path> <asset-id> [--exiftool <path>]");
                return 2;
            }

            return await ExtractMetadataAsync(args[1], args[2], args.Length == 5 ? args[4] : null).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--list-metadata", StringComparison.Ordinal))
        {
            return await ListMetadataAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--asset-details", StringComparison.Ordinal))
        {
            return await AssetDetailsAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--locate-imported-source-files", StringComparison.Ordinal))
        {
            return await LocateImportedSourceFilesAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--viewer-check", StringComparison.Ordinal))
        {
            return await ViewerCheckAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if ((args.Length == 3 || args.Length == 4) && string.Equals(args[0], "--search-assets", StringComparison.Ordinal))
        {
            return await SearchAssetsAsync(args[1], args[2], args.Length == 4 ? args[3] : null).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--filter-assets", StringComparison.Ordinal))
        {
            if (!TryParseFilterAssetsOptions(args.Skip(2).ToArray(), out var query, out var error))
            {
                Console.Error.WriteLine(error);
                Console.Error.WriteLine("Usage: PearlPhotos.App --filter-assets <library-path> [--media photo|video|raw|live] [--favorite] [--has-gps] [--camera <text>] [--date-from yyyy-mm-dd] [--date-to yyyy-mm-dd] [--import-session <id>] [--sort newest|oldest|imported|filename] [--limit N]");
                return 2;
            }

            return await FilterAssetsAsync(args[1], query).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--favorite", StringComparison.Ordinal))
        {
            return await SetFavoriteAsync(args[1], args[2], isFavorite: true).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--unfavorite", StringComparison.Ordinal))
        {
            return await SetFavoriteAsync(args[1], args[2], isFavorite: false).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--list-favorites", StringComparison.Ordinal))
        {
            return await ListFavoritesAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if ((args.Length == 3 || args.Length == 4) && string.Equals(args[0], "--move-to-trash", StringComparison.Ordinal))
        {
            return await MoveToTrashAsync(args[1], args[2], args.Length == 4 ? args[3] : null).ConfigureAwait(false);
        }

        if (args.Length == 3 && string.Equals(args[0], "--restore-from-trash", StringComparison.Ordinal))
        {
            return await RestoreFromTrashAsync(args[1], args[2]).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--list-trash", StringComparison.Ordinal))
        {
            return await ListTrashAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if (args.Length >= 3 && string.Equals(args[0], "--delete-permanently", StringComparison.Ordinal))
        {
            return await DeletePermanentlyAsync(args[1], args[2], args.Length == 4 ? args[3] : null).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--diagnostics-summary", StringComparison.Ordinal))
        {
            return await DiagnosticsSummaryAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--performance-summary", StringComparison.Ordinal))
        {
            return await PerformanceSummaryAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--hash-duplicates", StringComparison.Ordinal))
        {
            return await HashDuplicatesAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--duplicates-report", StringComparison.Ordinal))
        {
            return await DuplicatesReportAsync(args[1], args[2..]).ConfigureAwait(false);
        }

        // T07: a realistic folder of synthetic photos and videos on disk (10k / 50k / 100k), for scripts/qa-library-large.ps1.
        if (args.Length >= 3 && string.Equals(args[0], "--generate-realistic-library", StringComparison.Ordinal))
        {
            return await RealisticLibraryGenerator.RunAsync(args).ConfigureAwait(false);
        }

        if (args.Length >= 4 && string.Equals(args[0], "--link-realistic-subset", StringComparison.Ordinal))
        {
            return RealisticLibraryGenerator.LinkSubset(args);
        }

        if (args.Length == 2 && string.Equals(args[0], "--decorate-realistic-library", StringComparison.Ordinal))
        {
            return await RealisticLibraryGenerator.DecorateAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length >= 3 && args.Length <= 7 && string.Equals(args[0], "--create-synthetic-library", StringComparison.Ordinal))
        {
            return await CreateSyntheticLibraryAsync(args[1], args[2], args[3..]).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--retry-failed-jobs", StringComparison.Ordinal))
        {
            return await RetryFailedJobsAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--list-diagnostics", StringComparison.Ordinal))
        {
            return await ListDiagnosticsAsync(args[1], args.Length == 3 ? args[2] : null, errorsOnly: false).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--list-errors", StringComparison.Ordinal))
        {
            return await ListDiagnosticsAsync(args[1], args.Length == 3 ? args[2] : null, errorsOnly: true).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--export-diagnostics", StringComparison.Ordinal))
        {
            return await ExportDiagnosticsAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--backup-database", StringComparison.Ordinal))
        {
            return await BackupDatabaseAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--list-backups", StringComparison.Ordinal))
        {
            return await ListBackupsAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--backup-status", StringComparison.Ordinal))
        {
            return await BackupStatusAsync(args[1]).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--export-manifest", StringComparison.Ordinal))
        {
            return await ExportManifestAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--library-paths", StringComparison.Ordinal))
        {
            return await LibraryPathsAsync(args[1]).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--library-health", StringComparison.Ordinal))
        {
            // The same quick check as --library-health-report (one Library Health service).
            return await LibraryHealthReportAsync(args[1], deep: false, hashOriginals: false).ConfigureAwait(false);
        }

        if (args.Length == 2 && string.Equals(args[0], "--library-summary", StringComparison.Ordinal))
        {
            return await LibrarySummaryAsync(args[1]).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--list-assets", StringComparison.Ordinal))
        {
            return await ListAssetsAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--timeline", StringComparison.Ordinal))
        {
            return await TimelineAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if ((args.Length == 2 || args.Length == 3) && string.Equals(args[0], "--recent-imports", StringComparison.Ordinal))
        {
            return await RecentImportsAsync(args[1], args.Length == 3 ? args[2] : null).ConfigureAwait(false);
        }

        if ((args.Length == 3 || args.Length == 4) && string.Equals(args[0], "--list-import-assets", StringComparison.Ordinal))
        {
            return await ListImportAssetsAsync(args[1], args[2], args.Length == 4 ? args[3] : null).ConfigureAwait(false);
        }

        Console.Error.WriteLine("Usage: PearlPhotos.App [commands include --iphone-scan-items, --iphone-select-items, --iphone-clear-selection, --iphone-select-eligible, --iphone-selected-count, and --import-iphone <library-path> --destination-folder <folder-path> --session <id> [--items <ids>] [--allow-partial-scan]; run the documented command syntax for details]");
        return 2;
    }

    private static int VersionAsync()
    {
        var assembly = typeof(AssemblyMarker).Assembly;
        var informationalVersion = assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()
            ?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";

        Console.WriteLine("Pearl Photos");
        Console.WriteLine($"Version: {informationalVersion}");
        Console.WriteLine($"Release channel: {PearlPhotos.Core.PearlRelease.Channel}");
        Console.WriteLine("Local-first: no account, no cloud sync, no telemetry upload.");
        return 0;
    }

    private static async Task<int> SettingsShowAsync()
    {
        var service = new AppSettingsService();
        var settings = await service.LoadAsync().ConfigureAwait(false);

        Console.WriteLine($"settings_file: {service.SettingsFilePath}");
        Console.WriteLine($"onboarding_completed: {settings.OnboardingCompleted}");
        Console.WriteLine($"last_library_path: {settings.LastLibraryPath ?? "-"}");
        Console.WriteLine($"theme: {settings.Theme}");
        Console.WriteLine($"diagnostics_enabled: {settings.DiagnosticsEnabled}");
        Console.WriteLine($"local_first_mode: {settings.LocalFirstMode}");
        Console.WriteLine($"allow_cloud_features: {settings.AllowCloudFeatures}");
        Console.WriteLine($"allow_telemetry_upload: {settings.AllowTelemetryUpload}");
        Console.WriteLine($"face_recognition_enabled: {settings.FaceRecognitionEnabled}");
        Console.WriteLine($"ocr_enabled: {settings.OcrEnabled}");
        Console.WriteLine($"semantic_search_enabled: {settings.SemanticSearchEnabled}");
        Console.WriteLine($"default_skip_exact_duplicates: {settings.DefaultSkipExactDuplicates}");
        Console.WriteLine($"thumbnail_corner_style: {settings.ThumbnailCornerStyle}");
        Console.WriteLine($"created_at_utc: {FormatDate(settings.CreatedAtUtc)}");
        Console.WriteLine($"updated_at_utc: {FormatDate(settings.UpdatedAtUtc)}");
        return 0;
    }

    private static async Task<int> SettingsResetOnboardingAsync()
    {
        await new AppSettingsService().ResetOnboardingAsync().ConfigureAwait(false);
        Console.WriteLine("Onboarding reset.");
        return 0;
    }

    private static async Task<int> SettingsSetLibraryAsync(string rootPath)
    {
        try
        {
            LibraryLocationPolicy.EnsureCanCreateOrOpen(rootPath);
            var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
            await new AppSettingsService().SetLastLibraryPathAsync(paths.Root).ConfigureAwait(false);
            Console.WriteLine($"Last library path saved: {paths.Root}");
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> SettingsSetThemeAsync(string themeText)
    {
        if (!Enum.TryParse<AppTheme>(themeText, ignoreCase: true, out var theme) || !Enum.IsDefined(typeof(AppTheme), theme))
        {
            Console.Error.WriteLine("Theme must be Light, Dark, or MatchWindows.");
            return 2;
        }

        var service = new AppSettingsService();
        var settings = await service.LoadAsync().ConfigureAwait(false);
        await service.SaveAsync(settings with { Theme = theme }).ConfigureAwait(false);
        Console.WriteLine($"Theme saved: {theme}");
        return 0;
    }

    private static async Task<int> CreateLibraryAsync(string rootPath)
    {
        var layoutService = new LibraryLayoutService();
        var manifestService = new LibraryManifestService();

        LibraryPaths paths;
        try
        {
            // T109: the same place rules as the Desktop (not inside another library or a folder with other files); inside
            // the program folder only a warning (T117).
            LibraryLocationPolicy.EnsureCanCreateOrOpen(rootPath);
            if (LibraryLocationPolicy.Check(rootPath).IsInsideProgramFolder)
            {
                // T117: allowed, with the same warning as the Desktop.
                Console.Error.WriteLine($"Warning: {PearlPhotos.Core.Localization.Strings.Folders_LocationInsideProgramTitle}. {LibraryLocationPolicy.InsideProgramFolderMessage}");
            }

            paths = await layoutService.CreateLayoutAsync(rootPath).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        var layoutValidation = layoutService.ValidateLayout(paths.Root);
        if (!layoutValidation.IsValid)
        {
            WriteValidationErrors(layoutValidation);
            return 1;
        }

        var manifest = await manifestService.CreateManifestAsync(paths).ConfigureAwait(false);
        var manifestValidation = manifestService.ValidateManifest(paths, manifest);
        if (!manifestValidation.IsValid)
        {
            WriteValidationErrors(manifestValidation);
            return 1;
        }

        Console.WriteLine($"Pearl Photos library initialized: {paths.Root}");
        return 0;
    }

    private static async Task<int> InitializeDatabaseAsync(string rootPath)
    {
        var layoutService = new LibraryLayoutService();
        var manifestService = new LibraryManifestService();
        var databaseService = new LibraryDatabaseService();

        var paths = await layoutService.CreateLayoutAsync(rootPath).ConfigureAwait(false);
        var manifest = await manifestService.CreateManifestAsync(paths).ConfigureAwait(false);
        await databaseService.InitializeAsync(paths).ConfigureAwait(false);

        var layoutValidation = layoutService.ValidateLayout(paths.Root);
        if (!layoutValidation.IsValid)
        {
            WriteValidationErrors(layoutValidation);
            return 1;
        }

        var manifestValidation = manifestService.ValidateManifest(paths, manifest);
        if (!manifestValidation.IsValid)
        {
            WriteValidationErrors(manifestValidation);
            return 1;
        }

        var databaseValidation = await databaseService.ValidateAsync(paths).ConfigureAwait(false);
        if (!databaseValidation.IsValid)
        {
            WriteValidationErrors(databaseValidation);
            return 1;
        }

        Console.WriteLine($"Pearl Photos database initialized: {paths.Root}");
        return 0;
    }

    private static async Task<int> LibraryLockStatusAsync(string rootPath)
    {
        var paths = LibraryPaths.FromRoot(rootPath);
        var status = await new LibraryLockService().GetStatusAsync(paths).ConfigureAwait(false);

        Console.WriteLine($"Lock file: {status.LockFilePath}");
        Console.WriteLine($"Metadata file: {status.MetadataFilePath}");
        Console.WriteLine($"Locked: {status.IsLocked}");
        Console.WriteLine($"Metadata exists: {status.MetadataExists}");
        Console.WriteLine($"Metadata stale: {status.MetadataIsStale}");
        Console.WriteLine($"Message: {status.Message ?? "-"}");
        if (status.Metadata is not null)
        {
            Console.WriteLine($"Owner: {status.Metadata.Owner}");
            Console.WriteLine($"Process id: {status.Metadata.ProcessId}");
            Console.WriteLine($"Mode: {status.Metadata.Mode}");
            Console.WriteLine($"Acquired at UTC: {FormatDate(status.Metadata.AcquiredAtUtc)}");
            Console.WriteLine($"App version: {status.Metadata.AppVersion ?? "-"}");
        }

        return 0;
    }

    private static async Task<int> PlanAssetPathAsync(string rootPath, string filename)
    {
        var layoutService = new LibraryLayoutService();
        var assetFileLayoutService = new AssetFileLayoutService();

        var paths = await layoutService.CreateLayoutAsync(rootPath).ConfigureAwait(false);
        var validation = layoutService.ValidateLayout(paths.Root);
        if (!validation.IsValid)
        {
            WriteValidationErrors(validation);
            return 1;
        }

        var assetId = AssetId.New();
        var layout = assetFileLayoutService.PlanOriginalPath(
            paths,
            assetId,
            filename,
            takenAtUtc: null,
            importedAtUtc: DateTimeOffset.UtcNow);

        Console.WriteLine($"Asset id: {layout.AssetId}");
        Console.WriteLine($"Library filename: {layout.LibraryFilename}");
        Console.WriteLine($"Relative Originals path: {layout.RelativeOriginalsPath}");
        Console.WriteLine($"Sidecar path: {layout.SidecarRelativePath}");
        return 0;
    }

    private static async Task<int> ScanFolderAsync(string rootPath, string folderPath)
    {
        var layoutService = new LibraryLayoutService();
        var manifestService = new LibraryManifestService();
        var databaseService = new LibraryDatabaseService();
        var planner = new FolderImportPlanner();

        var paths = await layoutService.CreateLayoutAsync(rootPath).ConfigureAwait(false);
        await manifestService.CreateManifestAsync(paths).ConfigureAwait(false);
        await databaseService.InitializeAsync(paths).ConfigureAwait(false);

        var plan = await WithLibraryWriteLockAsync(
                paths,
                "CLI folder import planning",
                () => planner.PlanAsync(paths, folderPath))
            .ConfigureAwait(false);

        Console.WriteLine($"Import session id: {plan.ImportSession.Id}");
        Console.WriteLine($"Source folder: {plan.ImportSession.SourcePath}");
        Console.WriteLine($"Total supported candidates: {plan.TotalFound}");
        Console.WriteLine($"Photo count: {plan.PhotoCount}");
        Console.WriteLine($"Video count: {plan.VideoCount}");
        Console.WriteLine($"Raw count: {plan.RawCount}");
        Console.WriteLine($"Unknown count: {plan.UnknownCount}");
        Console.WriteLine($"Unsupported/skipped count: {plan.SkippedByExtensionCount}");
        Console.WriteLine($"Folder import planned: {plan.ImportSession.Id}");
        return 0;
    }

    private static async Task<int> ImportFolderAsync(string rootPath, string folderPath, ImportOptions options)
    {
        var layoutService = new LibraryLayoutService();
        var manifestService = new LibraryManifestService();
        var databaseService = new LibraryDatabaseService();
        var planner = new FolderImportPlanner();
        var executor = new FolderImportExecutor(planner: planner);

        var paths = await layoutService.CreateLayoutAsync(rootPath).ConfigureAwait(false);
        await manifestService.CreateManifestAsync(paths).ConfigureAwait(false);
        await databaseService.InitializeAsync(paths).ConfigureAwait(false);

        var result = await WithLibraryWriteLockAsync(
                paths,
                "CLI folder import",
                () => executor.PlanAndExecuteAsync(paths, folderPath, options))
            .ConfigureAwait(false);

        Console.WriteLine($"Folder import completed: {result.SessionId}");
        Console.WriteLine($"Total items: {result.TotalItems}");
        Console.WriteLine($"Imported count: {result.ImportedCount}");
        Console.WriteLine($"Skip exact duplicates: {result.SkipExactDuplicates}");
        Console.WriteLine($"Skipped duplicates: {result.SkippedDuplicates}");
        Console.WriteLine($"Imported duplicate copies: {result.ImportedDuplicatesCount}");
        Console.WriteLine(result.SkipExactDuplicates
            ? $"Exact duplicates skipped: {result.SkippedDuplicates}"
            : $"Exact duplicates allowed: {result.ImportedDuplicatesCount} duplicate files imported as separate assets");
        Console.WriteLine("Exact duplicate check uses staged SHA-256.");
        Console.WriteLine($"Failed count: {result.FailedCount}");
        Console.WriteLine($"Final Originals count: {CountFiles(paths.Originals)}");
        Console.WriteLine($"Sidecar count: {CountFiles(paths.Sidecars)}");
        return 0;
    }

    private static async Task<int> ListLibraryFoldersAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var folders = await new LibraryFolderService().ListAsync(paths).ConfigureAwait(false);
        Console.WriteLine($"Library folders: {folders.Count}");
        foreach (var folder in folders)
        {
            Console.WriteLine($"Folder id: {folder.Id}");
            Console.WriteLine($"  Name: {folder.DisplayName}");
            Console.WriteLine($"  Root: {folder.RootPath}");
            Console.WriteLine($"  Kind: {folder.Kind}");
            Console.WriteLine($"  Active: {folder.IsActive}");
            Console.WriteLine($"  Default import destination: {folder.IsDefaultImportDestination}");
            if (folder.Kind != LibraryFolderKind.InternalOriginals)
            {
                Console.WriteLine($"  Availability: {(folder.Availability == LibraryFolderAvailability.Unavailable ? "Library folder unavailable" : folder.Availability.ToString())}");
                Console.WriteLine($"  Indexed files: {folder.FileCount}");
                Console.WriteLine($"  Last reconciled: {(folder.LastReconciledAtUtc is { } reconciled ? FormatDate(reconciled) : "-")}");
            }
        }

        return 0;
    }

    private static async Task<int> AddLibraryFolderAsync(string rootPath, string folderPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var folder = await WithLibraryWriteLockAsync(
                paths,
                "CLI add library folder",
                () => new LibraryFolderService().AddOrReactivateAsync(
                    paths,
                    folderPath,
                    LibraryFolderKind.UserMedia,
                    makeDefaultImportDestination: false))
            .ConfigureAwait(false);

        Console.WriteLine("Library folder added.");
        Console.WriteLine($"Folder id: {folder.Id}");
        Console.WriteLine($"Root: {folder.RootPath}");
        Console.WriteLine("No files were deleted or moved.");
        return 0;
    }

    /// <summary>
    /// T114: one pass of the photo backups to <paramref name="placePath"/> (added as a place first when it is not one yet,
    /// with the same checks as the Desktop): what was copied, how fast, and the state after.
    /// </summary>
    private static async Task<int> BackupPhotosAsync(string rootPath, string placePath, int ioPriority, bool flushEachFile, bool writeThrough = false)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var service = new PhotoBackupService(paths, (write, _) => WithLibraryWriteLockAsync(paths, "CLI photo backup", write));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(placePath));
        var destination = (await service.ListDestinationsAsync().ConfigureAwait(false))
            .FirstOrDefault(place => string.Equals(Path.TrimEndingDirectorySeparator(place.RootPath), full, StringComparison.OrdinalIgnoreCase));
        if (destination is null)
        {
            var check = await service.CheckPlaceAsync(full).ConfigureAwait(false);
            if (check.IsRefused)
            {
                Console.Error.WriteLine(check.Problem);
                return 1;
            }

            if (check.SharesDriveWithPhotos)
            {
                Console.Error.WriteLine("Warning: " + PearlPhotos.Core.Localization.Strings.Backup_SameDriveWarning);
            }

            destination = await service.AddDestinationAsync(full).ConfigureAwait(false);
            Console.WriteLine($"Backup place added: {destination.RootPath}");
        }

        var lastLine = DateTime.MinValue;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var status = await new PhotoBackupPass(service, new PhotoBackupPassOptions
        {
            IoPriority = ioPriority,
            FlushEachFile = flushEachFile,
            WriteThrough = writeThrough,
            Progress = new Progress<PhotoBackupStatus>(progress =>
            {
                if (DateTime.UtcNow - lastLine > TimeSpan.FromSeconds(5))
                {
                    lastLine = DateTime.UtcNow;
                    Console.WriteLine($"  {progress.FilesDone:N0} of {progress.FilesToCopy:N0} files, {progress.BytesDone / (1024.0 * 1024):N0} MB, {clock.Elapsed.TotalSeconds:N0} s");
                }
            })
        }).RunAsync(destination).ConfigureAwait(false);
        var seconds = Math.Max(0.001, clock.Elapsed.TotalSeconds);
        Console.WriteLine($"State: {status.State}{(status.Error is null ? "" : $" ({status.Error})")}");
        Console.WriteLine($"Copied and checked: {status.FilesDone:N0} file(s), {status.BytesDone / (1024.0 * 1024):N1} MB in {seconds:N1} s ({status.BytesDone / (1024.0 * 1024) / seconds:N1} MB/s, {status.FilesDone / seconds:N1} files/s)");
        Console.WriteLine($"In the place: {status.FilesCopied:N0} file(s); waiting: {status.FilesWaiting:N0}; deleted in the original (kept): {status.FilesDeletedInOriginal:N0}");
        return status.State is PhotoBackupState.AllCopied ? 0 : 2;
    }

    private static async Task<int> RemoveLibraryFolderAsync(string rootPath, string folderIdOrPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var folder = await ResolveLibraryFolderAsync(paths, folderIdOrPath).ConfigureAwait(false);
        await WithLibraryWriteLockAsync(
                paths,
                "CLI remove library folder",
                () => new LibraryFolderService().RemoveAsync(paths, folder.Id))
            .ConfigureAwait(false);

        Console.WriteLine("Library folder removed from catalog.");
        Console.WriteLine($"Folder id: {folder.Id}");
        Console.WriteLine($"Root: {folder.RootPath}");
        Console.WriteLine("Files on disk were not deleted.");
        return 0;
    }

    private static async Task<int> SetDefaultImportFolderAsync(string rootPath, string folderIdOrPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var folder = await ResolveLibraryFolderAsync(paths, folderIdOrPath).ConfigureAwait(false);
        await WithLibraryWriteLockAsync(
                paths,
                "CLI set default import folder",
                () => new LibraryFolderService().SetDefaultImportDestinationAsync(paths, folder.Id))
            .ConfigureAwait(false);

        Console.WriteLine("Default import destination updated.");
        Console.WriteLine($"Folder id: {folder.Id}");
        Console.WriteLine($"Root: {folder.RootPath}");
        return 0;
    }

    private static async Task<int> RescanLibraryFolderAsync(string rootPath, string folderIdOrPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var folder = await ResolveLibraryFolderAsync(paths, folderIdOrPath).ConfigureAwait(false);
        if (!Directory.Exists(AssetOriginalPathResolver.ResolveStorageRoot(paths, folder.RootPath)))
        {
            // Records the unavailable state; catalog records are kept until the folder is back.
            await WithLibraryWriteLockAsync(
                    paths,
                    "CLI rescan library folder",
                    () => new LibraryRootReconciler().ReconcileAsync(paths, folder.Id))
                .ConfigureAwait(false);
            Console.WriteLine("Library folder unavailable.");
            Console.WriteLine($"Folder id: {folder.Id}");
            Console.WriteLine($"Folder root: {folder.RootPath}");
            Console.WriteLine($"Catalog records kept: {folder.FileCount}");
            Console.WriteLine("Nothing was removed. The folder is reconciled again when it is reachable.");
            return 0;
        }

        LibraryFolderIndexingResult result;
        try
        {
            result = await WithLibraryWriteLockAsync(
                    paths,
                    "CLI rescan library folder",
                    () => new LibraryFolderIndexer().RescanAsync(paths, folder.Id, ImportOptions.Default))
                .ConfigureAwait(false);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Library folder unavailable", StringComparison.Ordinal))
        {
            // The folder exists but is empty while the catalog knows files (disconnected drive, re-created folder).
            Console.WriteLine("Library folder unavailable.");
            Console.WriteLine($"Folder id: {folder.Id}");
            Console.WriteLine($"Folder root: {folder.RootPath}");
            Console.WriteLine(LibraryRootReconciler.EmptyFolderError);
            Console.WriteLine("Nothing was removed. The folder is reconciled again when its files are back.");
            return 0;
        }

        Console.WriteLine("Library folder rescan completed.");
        Console.WriteLine($"Folder id: {result.FolderId}");
        Console.WriteLine($"Folder root: {result.FolderRoot}");
        Console.WriteLine($"Scanned files: {result.ScannedCount}");
        Console.WriteLine($"Indexed new assets: {result.ImportedCount}");
        Console.WriteLine($"Changed assets: {result.ChangedCount}");
        Console.WriteLine($"Renamed or moved assets: {result.RenamedCount}");
        Console.WriteLine($"Missing source files: {result.MissingCount}");
        Console.WriteLine($"Restored source files: {result.RestoredCount}");
        Console.WriteLine($"Skipped existing paths: {result.SkippedExistingPathCount}");
        Console.WriteLine($"Skipped exact duplicates: {result.SkippedDuplicateCount}");
        Console.WriteLine($"Unsupported files: {result.UnsupportedCount}");
        Console.WriteLine($"Failed files: {result.FailedCount}");
        Console.WriteLine("Originals were indexed in place. No files were copied, moved, renamed, or deleted.");
        return 0;
    }

    private static async Task<LibraryFolder> ResolveLibraryFolderAsync(LibraryPaths paths, string folderIdOrPath)
    {
        var service = new LibraryFolderService();
        var folders = await service.ListAsync(paths, includeInactive: true).ConfigureAwait(false);
        var normalizedPath = Path.GetFullPath(folderIdOrPath);
        var folder = folders.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, folderIdOrPath, StringComparison.Ordinal)
            || (Path.IsPathRooted(candidate.RootPath)
                && string.Equals(Path.GetFullPath(candidate.RootPath), normalizedPath, StringComparison.OrdinalIgnoreCase)));

        return folder ?? throw new InvalidOperationException($"Library folder was not found: {folderIdOrPath}");
    }

    private static bool TryParseImportOptions(IEnumerable<string> flags, out ImportOptions options, out string error)
    {
        var skipDuplicates = ImportOptions.Default.SkipExactDuplicates;
        var sawSkip = false;
        var sawAllow = false;

        foreach (var flag in flags)
        {
            if (string.Equals(flag, "--skip-duplicates", StringComparison.Ordinal))
            {
                sawSkip = true;
                skipDuplicates = true;
            }
            else if (string.Equals(flag, "--allow-duplicates", StringComparison.Ordinal))
            {
                sawAllow = true;
                skipDuplicates = false;
            }
            else
            {
                options = ImportOptions.Default;
                error = $"Unknown import option: {flag}";
                return false;
            }
        }

        if (sawSkip && sawAllow)
        {
            options = ImportOptions.Default;
            error = "Use either --skip-duplicates or --allow-duplicates, not both.";
            return false;
        }

        options = ImportOptions.Default with { SkipExactDuplicates = skipDuplicates };
        error = "";
        return true;
    }

    private static async Task<int> DetectIPhonesAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
        await IPhoneDetectionDiagnosticReporter.WriteStartedAsync(writer).ConfigureAwait(false);

        try
        {
            var result = await new WindowsIPhoneDeviceDetector().DetectAsync().ConfigureAwait(false);
            await IPhoneDetectionDiagnosticReporter.WriteResultAsync(writer, result).ConfigureAwait(false);

            Console.WriteLine($"iPhone detection completed: {FormatDate(result.DetectedAtUtc)}");
            Console.WriteLine($"Device count: {result.DeviceCount}");
            Console.WriteLine($"Accessible count: {result.AccessibleCount}");
            Console.WriteLine($"Warning count: {result.WarningCount}");
            Console.WriteLine($"Error count: {result.ErrorCount}");

            if (result.DeviceCount == 0)
            {
                Console.WriteLine(IPhoneDeviceStatusMessages.NoDeviceMessage);
                Console.WriteLine($"Recommended action: {IPhoneDeviceStatusMessages.NoDeviceAction}");
                return 0;
            }

            foreach (var device in result.Devices)
            {
                Console.WriteLine($"Device: {device.DisplayName}");
                Console.WriteLine($"  Model: {device.Model ?? "-"}");
                Console.WriteLine($"  Manufacturer: {device.Manufacturer ?? "-"}");
                Console.WriteLine($"  Backend: {device.BackendKind}");
                Console.WriteLine($"  Status: {device.AccessStatus}");
                Console.WriteLine($"  Accessible: {device.IsAccessible}");
                Console.WriteLine($"  Message: {device.UserMessage}");
                Console.WriteLine($"  Recommended action: {device.RecommendedAction}");
                Console.WriteLine($"  Stable hash: {ShortId(device.StableDeviceHash)}");
            }

            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await IPhoneDetectionDiagnosticReporter.WriteFailureAsync(
                    writer,
                    $"iPhone detection failed: {ex.Message}")
                .ConfigureAwait(false);
            Console.Error.WriteLine($"iPhone detection failed: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> ScanIPhoneAsync(string rootPath, bool verbose, int timeoutSeconds, int limit)
    {
        var progress = new WpdOperationProgress();
        return await RunTimedCliOperationAsync(
            "iPhone media scan",
            timeoutSeconds,
            progress,
            async cancellationToken =>
            {
                var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                using var scanLease = await IPhoneScanSingleFlight.AcquireAsync(cancellationToken).ConfigureAwait(false);
                await new ImportSessionRepository(paths).InvalidateActionableIPhoneSessionsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
                await IPhoneMediaScanDiagnosticReporter.WriteStartedAsync(writer, cancellationToken).ConfigureAwait(false);

                try
                {
                    var api = new WpdPortableDeviceApi(progress);
                    var detector = new WindowsIPhoneDeviceDetector(new CompositeWindowsPortableDeviceEnumerator(
                        new WpdPortableDeviceEnumerator(api),
                        new WindowsPnpPortableDeviceEnumerator()));
                    var scanner = new WindowsIPhoneMediaScanner(
                        deviceDetector: detector,
                        mediaEnumerator: new WindowsIPhoneMediaEnumerator(
                            maxDepth: IPhoneScanOptions.Default.MaxDepth,
                            maxItems: limit,
                            wpdEnumerator: new WpdIPhoneMediaEnumerator(api, maxDepth: IPhoneScanOptions.Default.MaxDepth, maxItems: limit)));
                    var result = await scanner.ScanFirstAvailableAsync(paths, cancellationToken).ConfigureAwait(false);
                    result = await ApplyScanProvenanceAsync(
                        paths,
                        result,
                        new IPhoneHelperScanRequest(
                            IPhoneHelperScanRequest.CurrentSchemaVersion,
                            IPhoneScanOptions.Default with { TimeoutSeconds = timeoutSeconds, ItemLimit = limit },
                            "CLI",
                            "NormalTextScan",
                            "CommandLine"),
                        cancellationToken).ConfigureAwait(false);
                    await IPhoneMediaScanDiagnosticReporter.WriteResultAsync(writer, result, cancellationToken).ConfigureAwait(false);
                    WriteIPhoneScanResult(result, verbose);
                    return 0;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await IPhoneMediaScanDiagnosticReporter.WriteFailureAsync(
                            writer,
                            $"iPhone media scan failed: {ex.Message}",
                            cancellationToken)
                        .ConfigureAwait(false);
                    Console.Error.WriteLine($"iPhone media scan failed: {ex.Message}");
                    return 1;
                }
            }).ConfigureAwait(false);
    }

    private static async Task<int> DiffIPhoneScanSessionsAsync(string rootPath, string sessionAId, string sessionBId)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var sessionRepository = new ImportSessionRepository(paths);
        var itemRepository = new ImportSessionItemRepository(paths);
        var sessionA = await sessionRepository.GetByIdAsync(sessionAId).ConfigureAwait(false);
        var sessionB = await sessionRepository.GetByIdAsync(sessionBId).ConfigureAwait(false);
        if (sessionA is null || sessionB is null)
        {
            Console.Error.WriteLine("Both iPhone scan sessions must exist in this library.");
            return 2;
        }

        var itemsA = await itemRepository.ListBySessionIdAsync(sessionAId).ConfigureAwait(false);
        var itemsB = await itemRepository.ListBySessionIdAsync(sessionBId).ConfigureAwait(false);
        var hashesA = itemsA.Select(SafeCandidateSignature).ToHashSet(StringComparer.Ordinal);
        var hashesB = itemsB.Select(SafeCandidateSignature).ToHashSet(StringComparer.Ordinal);
        var provenanceA = DeserializeProvenance(sessionA.ScanProvenanceJson);
        var provenanceB = DeserializeProvenance(sessionB.ScanProvenanceJson);
        var foldersA = provenanceA?.ContainerSummaries?.Select(summary => summary.ObjectIdHash).ToHashSet(StringComparer.Ordinal) ?? [];
        var foldersB = provenanceB?.ContainerSummaries?.Select(summary => summary.ObjectIdHash).ToHashSet(StringComparer.Ordinal) ?? [];

        Console.WriteLine("iPhone scan session diff (redacted)");
        WriteSessionDiffSummary("A", sessionA, itemsA.Count, provenanceA);
        WriteSessionDiffSummary("B", sessionB, itemsB.Count, provenanceB);
        Console.WriteLine($"Candidate hashes only in A: {hashesA.Except(hashesB).Count()}");
        Console.WriteLine($"Candidate hashes only in B: {hashesB.Except(hashesA).Count()}");
        Console.WriteLine($"Container hashes only in A: {foldersA.Except(foldersB).Count()}");
        Console.WriteLine($"Container hashes only in B: {foldersB.Except(foldersA).Count()}");
        Console.WriteLine("Extension deltas (A - B):");
        var extA = ExtensionCounts(itemsA);
        var extB = ExtensionCounts(itemsB);
        foreach (var extension in extA.Keys.Concat(extB.Keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value))
        {
            Console.WriteLine($"  {extension}: {extA.GetValueOrDefault(extension)} - {extB.GetValueOrDefault(extension)} = {extA.GetValueOrDefault(extension) - extB.GetValueOrDefault(extension)}");
        }

        Console.WriteLine("Sample candidate hashes only in A: " + string.Join(", ", hashesA.Except(hashesB).Take(10)));
        Console.WriteLine("Sample candidate hashes only in B: " + string.Join(", ", hashesB.Except(hashesA).Take(10)));
        return 0;
    }

    private static string SafeCandidateSignature(ImportSessionItem item)
        => WpdDeviceMatcher.StableHashShort(
            $"{item.SourceName.ToUpperInvariant()}|{item.FileSize?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}|{item.ModifiedAtUtc?.ToUniversalTime().ToString("O") ?? item.CapturedAtUtc?.ToUniversalTime().ToString("O") ?? "-"}");

    private static IReadOnlyDictionary<string, int> ExtensionCounts(IReadOnlyList<ImportSessionItem> items)
        => items.GroupBy(item => Path.GetExtension(item.SourceName).ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => string.IsNullOrWhiteSpace(group.Key) ? "(none)" : group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

    private static IPhoneScanProvenance? DeserializeProvenance(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<IPhoneScanProvenance>(json); }
        catch (JsonException) { return null; }
    }

    private static void WriteSessionDiffSummary(string label, ImportSession session, int dbCount, IPhoneScanProvenance? provenance)
    {
        Console.WriteLine($"{label}: session={session.Id}; status={session.ScanStatus}; termination={session.ScanTerminationReason}; backend={session.ScanBackend}; session_total={session.TotalFound}; db_rows={dbCount}; objects={provenance?.ObjectsVisited.ToString() ?? "-"}; folders={provenance?.FoldersVisited.ToString() ?? "-"}; helper={Path.GetFileName(provenance?.HelperExecutablePath ?? "-")}; build={provenance?.BuildVersion ?? "legacy"}");
    }

    private static async Task<int> ScanIPhoneJsonAsync(string rootPath, IPhoneHelperScanRequest request)
    {
        var progress = new WpdOperationProgress();

        // "Found N…" for the desktop (T64): a file next to the request that moves while WPD answers.
        using var reporting = new CancellationTokenSource();
        var reporter = request.ProgressFilePath is { } progressPath
            ? IPhoneScanProgressFile.ReportAsync(progressPath, progress, reporting.Token)
            : Task.CompletedTask;
        try
        {
            return await ScanIPhoneJsonCoreAsync(rootPath, request, progress).ConfigureAwait(false);
        }
        finally
        {
            reporting.Cancel();
            await reporter.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task<int> ScanIPhoneJsonCoreAsync(string rootPath, IPhoneHelperScanRequest request, WpdOperationProgress progress)
    {
        return await RunTimedJsonOperationAsync(
            "iPhone media scan",
            request.Options.TimeoutSeconds,
            progress,
            async cancellationToken =>
            {
                var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                using var scanLease = await IPhoneScanSingleFlight.AcquireAsync(cancellationToken).ConfigureAwait(false);
                var sessions = new ImportSessionRepository(paths);
                // A scan that saves as it goes keeps the list on screen importable while it reads (T73b); the new list
                // replaces it when the scan returns. A limited scan (tests, the CLI) replaces it at once, as before.
                if (request.Options.ItemLimit > 0)
                {
                    await sessions.InvalidateActionableIPhoneSessionsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                }

                var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
                await IPhoneMediaScanDiagnosticReporter.WriteStartedAsync(writer, cancellationToken).ConfigureAwait(false);

                var api = new WpdPortableDeviceApi(progress);
                var detector = new WindowsIPhoneDeviceDetector(new CompositeWindowsPortableDeviceEnumerator(
                    new WpdPortableDeviceEnumerator(api),
                    new WindowsPnpPortableDeviceEnumerator()));
                // Folder by folder, saved as it goes, read again only where something changed (T73b). It stops starting
                // folders a minute before the time limit (or after the step asked for), so it ends with what it saved.
                var readFor = Math.Max(30, request.Options.TimeoutSeconds - 60);
                if (request.ReadForSeconds > 0)
                {
                    readFor = Math.Min(readFor, request.ReadForSeconds);
                }

                var remembering = request.Options.ItemLimit > 0
                    ? null
                    : new IPhoneRememberingScanner(api, progress)
                    {
                        Options = new IPhoneRememberOptions(request.RecheckUnchanged, DateTimeOffset.UtcNow.AddSeconds(readFor), request.RecheckReadBeforeUtc, AcceptShortListing: request.AcceptShortListing, FreshSinceUtc: request.FreshSinceUtc)
                    };
                var scanner = new WindowsIPhoneMediaScanner(
                    deviceDetector: detector,
                    mediaEnumerator: new WindowsIPhoneMediaEnumerator(
                            maxDepth: request.Options.MaxDepth,
                            maxItems: request.Options.ItemLimit,
                            wpdEnumerator: new WpdIPhoneMediaEnumerator(api, maxDepth: request.Options.MaxDepth, maxItems: request.Options.ItemLimit)),
                    rememberingScanner: remembering);
                var result = await scanner.ScanFirstAvailableAsync(paths, cancellationToken).ConfigureAwait(false);
                if (request.Options.ItemLimit == 0 && !string.IsNullOrWhiteSpace(result.ImportSessionId))
                {
                    await sessions.InvalidateActionableIPhoneSessionsAsync(result.ImportSessionId, CancellationToken.None).ConfigureAwait(false);
                }

                result = await ApplyScanProvenanceAsync(paths, result, request, cancellationToken).ConfigureAwait(false);
                await IPhoneMediaScanDiagnosticReporter.WriteResultAsync(writer, result, cancellationToken).ConfigureAwait(false);
                return ToJsonResult(result, elapsedMs: 0);
            }).ConfigureAwait(false);
    }

    /// <summary>
    /// The isolated helper's thumbnail command (T34): reads the WPD thumbnails of the requested items of a scan session
    /// into Pearl's temporary thumbnail folder and prints one JSON result. Read only on the device and the library; it
    /// gives way to a running scan (Busy), stops at the stop file, and stops itself at the request's time limit.
    /// </summary>
    private static async Task<int> IPhoneThumbnailsJsonAsync(string rootPath, string requestPath)
    {
        static int Write(IPhoneThumbnailBatchResult result)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
            return result.Ok ? 0 : 1;
        }

        IPhoneHelperThumbnailRequest request;
        try
        {
            request = await IPhoneHelperThumbnailRequestFile.ReadAsync(requestPath).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return Write(new IPhoneThumbnailBatchResult(false, IPhoneThumbnailBatchStatuses.Failed, [], 0, "InvalidArguments", ex.Message));
        }

        var paths = LibraryPaths.FromRoot(Path.GetFullPath(rootPath));
        if (!File.Exists(paths.DatabaseFile))
        {
            return Write(new IPhoneThumbnailBatchResult(false, IPhoneThumbnailBatchStatuses.Failed, [], 0, "LibraryNotFound", "The library was not found."));
        }

        using var lease = IPhoneScanSingleFlight.TryAcquire();
        if (lease is null)
        {
            return Write(new IPhoneThumbnailBatchResult(true, IPhoneThumbnailBatchStatuses.Busy, [], 0, "ScanRunning", "An iPhone scan is running."));
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, request.TimeoutSeconds)));
        try
        {
            var result = await new IPhonePreviewThumbnailFetcher(new WpdIPhoneThumbnailReader())
                .FetchAsync(paths, request, onReady: null, timeout.Token)
                .ConfigureAwait(false);
            return Write(result);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or WpdPortableDeviceException or Microsoft.Data.Sqlite.SqliteException)
        {
            return Write(new IPhoneThumbnailBatchResult(false, IPhoneThumbnailBatchStatuses.Failed, [], 0, ex.GetType().Name, ex.Message));
        }
    }

    private static async Task<IPhoneMediaScanResult> ApplyScanProvenanceAsync(
        LibraryPaths paths,
        IPhoneMediaScanResult result,
        IPhoneHelperScanRequest request,
        CancellationToken cancellationToken)
    {
        var candidateCount = result.Candidates.Count;
        var provenance = (result.Provenance ?? IPhoneScanProvenance.Create(
            request.Options,
            paths.Root,
            request.ParentProcessType,
            request.InvocationMode,
            request.RequestSource,
            Environment.ProcessPath ?? "unknown",
            result.StartedAtUtc)) with
        {
            AppVersion = typeof(Program).Assembly.GetName().Version?.ToString() ?? "unknown",
            BuildVersion = typeof(Program).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion ?? "unknown",
            HelperExecutablePath = Environment.ProcessPath ?? "unknown",
            ParentProcessType = request.ParentProcessType,
            ScanInvocationMode = request.InvocationMode,
            RequestSource = request.RequestSource,
            LibraryPath = paths.Root,
            ScanSessionId = result.ImportSessionId,
            Backend = result.BackendName,
            TimeoutSeconds = request.Options.TimeoutSeconds,
            MaxDepth = request.Options.MaxDepth,
            ItemLimit = request.Options.ItemLimit,
            CandidateLimit = request.Options.CandidateLimit,
            IsFreshScan = request.Options.FreshScan,
            FinishedAtUtc = result.FinishedAtUtc,
            TerminationReason = result.TerminationReason,
            ObjectsVisited = result.ObjectsVisited ?? 0,
            FoldersVisited = result.FoldersVisited ?? 0,
            CandidatesEnumerated = candidateCount,
            CandidatesPersisted = candidateCount,
            DbCandidateRowCount = candidateCount,
            CandidatesReturnedInJson = string.IsNullOrWhiteSpace(result.ImportSessionId) ? candidateCount : 0
        };

        if (!string.IsNullOrWhiteSpace(result.ImportSessionId))
        {
            var repository = new ImportSessionRepository(paths);
            var session = await repository.GetByIdAsync(result.ImportSessionId, cancellationToken).ConfigureAwait(false);
            if (session is not null)
            {
                await repository.UpdateAsync(
                    session with { ScanProvenanceJson = JsonSerializer.Serialize(provenance) },
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return result with { Provenance = provenance };
    }

    private static bool TryParseIPhoneScanOptions(
        IReadOnlyList<string> flags,
        out bool verbose,
        out int timeoutSeconds,
        out int limit,
        out string error)
    {
        verbose = false;
        // A scan, unlike the diagnostics, isn't cut at 15 min: a large iPhone needs about that long the first time (T75).
        timeoutSeconds = (int)IPhoneScanOptions.LongestScan.TotalSeconds;
        limit = 0;
        error = "";

        for (var index = 0; index < flags.Count; index++)
        {
            var flag = flags[index];
            if (string.Equals(flag, "--verbose", StringComparison.Ordinal))
            {
                verbose = true;
                continue;
            }

            if (string.Equals(flag, "--limit", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out limit) || limit < 1)
                {
                    error = "--limit requires a positive integer.";
                    return false;
                }

                index++;
                continue;
            }

            if (string.Equals(flag, "--timeout-seconds", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out timeoutSeconds) || timeoutSeconds < 1)
                {
                    error = "--timeout-seconds requires a positive integer.";
                    return false;
                }

                index++;
                continue;
            }

            error = $"Unknown option for --scan-iphone: {flag}";
            return false;
        }

        return true;
    }

    private static void WriteIPhoneScanResult(IPhoneMediaScanResult result, bool verbose)
    {
        Console.WriteLine($"iPhone media scan completed: {FormatDate(result.FinishedAtUtc ?? result.StartedAtUtc)}");
        Console.WriteLine($"Scan id: {result.ScanId}");
        Console.WriteLine($"Device: {result.Device?.DisplayName ?? "-"}");
        Console.WriteLine($"Backend: {result.BackendName}");
        Console.WriteLine($"Scan status: {result.ScanStatus}");
        Console.WriteLine($"Termination reason: {result.TerminationReason}");
        Console.WriteLine($"Fresh scan: {result.IsFreshScan}");
        Console.WriteLine($"Traversal limit: {(result.TraversalLimit is null ? "none" : result.TraversalLimit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        Console.WriteLine($"Depth limit: {(result.DepthLimit is null ? "none" : result.DepthLimit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        Console.WriteLine($"Depth limit reached: {result.DepthLimitReached}");
        Console.WriteLine($"Objects visited: {(result.ObjectsVisited is null ? "-" : result.ObjectsVisited.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        Console.WriteLine($"Folders visited: {(result.FoldersVisited is null ? "-" : result.FoldersVisited.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        Console.WriteLine($"Total found: {result.TotalFound}");
        Console.WriteLine($"New count: {result.NewCount}");
        Console.WriteLine($"Likely existing count: {result.LikelyExistingCount}");
        Console.WriteLine($"Unknown count: {result.UnknownCount}");
        Console.WriteLine($"Unsupported count: {result.UnsupportedCount}");
        Console.WriteLine($"Inaccessible count: {result.InaccessibleCount}");
        Console.WriteLine($"Error count: {result.ErrorCount}");
        Console.WriteLine($"Import session id: {result.ImportSessionId ?? "-"}");
        Console.WriteLine($"Message: {result.UserMessage}");

        if (result.Warnings.Count > 0)
        {
            Console.WriteLine("Warnings:");
            foreach (var warning in result.Warnings)
            {
                Console.WriteLine($"  {warning.Code}: {warning.Message} Recommended action: {warning.RecommendedAction}");
            }
        }

        foreach (var candidate in result.Candidates.Take(verbose ? 100 : 10))
        {
            Console.WriteLine($"Candidate: {candidate.OriginalFilename} | {candidate.MediaTypeGuess} | {FormatNullableSize(candidate.FileSize)} | {candidate.PlanningStatus}");
            if (verbose)
            {
                var candidateDate = candidate.ModifiedAtUtc ?? candidate.CreatedAtUtc;
                Console.WriteLine($"  date={(candidateDate is null ? "-" : FormatDate(candidateDate.Value))} object={RedactIdentifier(candidate.SourceObjectId)} path={RedactVirtualPath(candidate.SourcePath)}");
            }
        }

        Console.WriteLine("No files were copied. Exact duplicates are checked during import after staged SHA-256.");
    }

    private static bool TryParseWpdDiagnosticsOptions(
        IReadOnlyList<string> flags,
        out int maxDepth,
        out int limit,
        out int timeoutSeconds,
        out string error)
    {
        maxDepth = 5;
        limit = 0;
        timeoutSeconds = 900;
        error = "";

        for (var index = 0; index < flags.Count; index++)
        {
            var flag = flags[index];
            if (string.Equals(flag, "--max-depth", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out maxDepth) || maxDepth < 1)
                {
                    error = "--max-depth requires a positive integer.";
                    return false;
                }

                index++;
                continue;
            }

            if (string.Equals(flag, "--limit", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out limit) || limit < 1)
                {
                    error = "--limit requires a positive integer.";
                    return false;
                }

                index++;
                continue;
            }

            if (string.Equals(flag, "--timeout-seconds", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out timeoutSeconds) || timeoutSeconds < 1)
                {
                    error = "--timeout-seconds requires a positive integer.";
                    return false;
                }

                index++;
                continue;
            }

            error = $"Unknown option for --iphone-wpd-dump: {flag}";
            return false;
        }

        return true;
    }

    private static bool TryParseWpdScanOptions(
        IReadOnlyList<string> flags,
        out int limit,
        out int timeoutSeconds,
        out string error)
    {
        limit = 0;
        timeoutSeconds = 900;
        error = "";

        for (var index = 0; index < flags.Count; index++)
        {
            var flag = flags[index];
            if (string.Equals(flag, "--limit", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out limit) || limit < 1)
                {
                    error = "--limit requires a positive integer.";
                    return false;
                }

                index++;
                continue;
            }

            if (string.Equals(flag, "--timeout-seconds", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out timeoutSeconds) || timeoutSeconds < 1)
                {
                    error = "--timeout-seconds requires a positive integer.";
                    return false;
                }

                index++;
                continue;
            }

            if (!string.Equals(flag, "--limit", StringComparison.Ordinal))
            {
                error = $"Unknown option for --iphone-wpd-scan: {flag}";
                return false;
            }
        }

        return true;
    }

    private static bool TryParseTimeoutOnlyOptions(
        IReadOnlyList<string> flags,
        out int timeoutSeconds,
        out string error)
    {
        timeoutSeconds = 900;
        error = "";

        for (var index = 0; index < flags.Count; index++)
        {
            var flag = flags[index];
            if (string.Equals(flag, "--timeout-seconds", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out timeoutSeconds) || timeoutSeconds < 1)
                {
                    error = "--timeout-seconds requires a positive integer.";
                    return false;
                }

                index++;
                continue;
            }

            error = $"Unknown option: {flag}";
            return false;
        }

        return true;
    }

    private static async Task<int> IPhoneCountCompareAsync(string rootPath, int timeoutSeconds)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds));
        Console.WriteLine("iPhone count comparison");
        Console.WriteLine($"Captured: {FormatDate(DateTimeOffset.UtcNow)}");
        Console.WriteLine("No files were copied. Raw device identifiers are redacted.");
        Console.WriteLine();

        var pnpDevices = await new WindowsPnpPortableDeviceEnumerator()
            .ListPortableDevicesAsync()
            .ConfigureAwait(false);
        var pnpProgress = new WpdOperationProgress();
        var compositeDevices = await new CompositeWindowsPortableDeviceEnumerator(
                new WpdPortableDeviceEnumerator(new WpdPortableDeviceApi(pnpProgress)),
                new WindowsPnpPortableDeviceEnumerator())
            .ListPortableDevicesAsync()
            .ConfigureAwait(false);
        Console.WriteLine("PnP/WMI detection");
        Console.WriteLine($"  Logical iPhone count: {compositeDevices.Count}");
        Console.WriteLine($"  Support component count: {Math.Max(0, pnpDevices.Count - compositeDevices.Count)}");
        Console.WriteLine($"  Raw iPhone-like PnP rows: {pnpDevices.Count}");
        Console.WriteLine();

        var wpdProgress = new WpdOperationProgress();
        using (var wpdCancellation = new CancellationTokenSource())
        {
            var wpdTask = new WpdDiagnostics(new WpdPortableDeviceApi(wpdProgress))
                .DumpAsync(maxDepth: 20, limit: 0, wpdCancellation.Token);
            var completed = await Task.WhenAny(wpdTask, Task.Delay(timeout)).ConfigureAwait(false);
            if (completed == wpdTask)
            {
                WriteWpdCountSection(await wpdTask.ConfigureAwait(false));
            }
            else
            {
                wpdCancellation.Cancel();
                ObserveBackgroundFault(wpdTask);
                var snapshot = wpdProgress.Snapshot();
                Console.WriteLine("WPD direct count");
                Console.WriteLine("  Status: TimedOut");
                Console.WriteLine($"  Timeout seconds: {timeoutSeconds}");
                Console.WriteLine($"  Last WPD stage: {snapshot.LastStage}");
                Console.WriteLine($"  Last WPD object hash: {snapshot.ObjectHash ?? "-"}");
                Console.WriteLine($"  Objects visited before timeout: {snapshot.ObjectCount}");
            }
        }

        Console.WriteLine();

        var detector = new WindowsIPhoneDeviceDetector(new CompositeWindowsPortableDeviceEnumerator(
            new WpdPortableDeviceEnumerator(new WpdPortableDeviceApi(new WpdOperationProgress())),
            new WindowsPnpPortableDeviceEnumerator()));
        var detection = await detector.DetectAsync().ConfigureAwait(false);
        var device = detection.Devices.FirstOrDefault(device =>
            device.AccessStatus is IPhoneDeviceAccessStatus.Accessible
                or IPhoneDeviceAccessStatus.Connected
                or IPhoneDeviceAccessStatus.Unknown);
        Console.WriteLine("Shell/Explorer namespace count");
        if (device is null)
        {
            Console.WriteLine("  Status: NoDevice");
            Console.WriteLine("  Media candidates: 0");
        }
        else
        {
            using var shellCancellation = new CancellationTokenSource();
            var shellTask = new WindowsIPhoneMediaEnumerator(
                    maxDepth: 20,
                    maxItems: 0,
                    wpdEnumerator: new UnavailableMediaEnumerator("WPD bypassed for Shell count comparison."),
                    useShellFallback: true)
                .ListMediaObjectsAsync(device, shellCancellation.Token);
            var completed = await Task.WhenAny(shellTask, Task.Delay(timeout)).ConfigureAwait(false);
            if (completed == shellTask)
            {
                WriteEnumerationCountSection(await shellTask.ConfigureAwait(false));
            }
            else
            {
                shellCancellation.Cancel();
                ObserveBackgroundFault(shellTask);
                Console.WriteLine("  Backend: Shell");
                Console.WriteLine("  Status: TimedOut");
                Console.WriteLine($"  Timeout seconds: {timeoutSeconds}");
            }
        }

        Console.WriteLine();
        Console.WriteLine("Windows.Media.Import / PhotoImport API count");
        WritePhotoImportAvailability();
        Console.WriteLine();

        Console.WriteLine("Current normal scan");
        var normalProgress = new WpdOperationProgress();
        using (var scanCancellation = new CancellationTokenSource())
        {
            var scanner = new WindowsIPhoneMediaScanner(
                deviceDetector: detector,
                mediaEnumerator: new WindowsIPhoneMediaEnumerator(
                    maxDepth: 20,
                    maxItems: 0,
                    wpdEnumerator: new WpdIPhoneMediaEnumerator(new WpdPortableDeviceApi(normalProgress), maxDepth: 20, maxItems: 0)));
            var scanTask = scanner.ScanFirstAvailableAsync(paths, scanCancellation.Token);
            var completed = await Task.WhenAny(scanTask, Task.Delay(timeout)).ConfigureAwait(false);
            if (completed == scanTask)
            {
                WriteNormalScanCountSection(await scanTask.ConfigureAwait(false));
            }
            else
            {
                scanCancellation.Cancel();
                ObserveBackgroundFault(scanTask);
                var snapshot = normalProgress.Snapshot();
                Console.WriteLine("  Status: TimedOut");
                Console.WriteLine($"  Timeout seconds: {timeoutSeconds}");
                Console.WriteLine($"  Last WPD stage: {snapshot.LastStage}");
                Console.WriteLine($"  Last WPD object hash: {snapshot.ObjectHash ?? "-"}");
                Console.WriteLine($"  Objects visited before timeout: {snapshot.ObjectCount}");
            }
        }

        return 0;
    }

    private static async Task<int> IPhoneShellDcimCountAsync(string rootPath, int timeoutSeconds)
    {
        var progress = new WpdOperationProgress();
        return await RunTimedCliOperationAsync(
            "iPhone Shell DCIM count",
            timeoutSeconds,
            progress,
            async cancellationToken =>
            {
                await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                var detection = await new WindowsIPhoneDeviceDetector(new CompositeWindowsPortableDeviceEnumerator(
                        new WpdPortableDeviceEnumerator(new WpdPortableDeviceApi(progress)),
                        new WindowsPnpPortableDeviceEnumerator()))
                    .DetectAsync(cancellationToken)
                    .ConfigureAwait(false);
                var device = detection.Devices.FirstOrDefault(device =>
                    device.AccessStatus is IPhoneDeviceAccessStatus.Accessible
                        or IPhoneDeviceAccessStatus.Connected
                        or IPhoneDeviceAccessStatus.Unknown);
                Console.WriteLine("iPhone Shell/Explorer DCIM count");
                Console.WriteLine("No files were copied. Raw device identifiers are redacted.");
                if (device is null)
                {
                    Console.WriteLine("Status: NoDevice");
                    Console.WriteLine(IPhoneDeviceStatusMessages.NoDeviceMessage);
                    Console.WriteLine($"Recommended action: {IPhoneDeviceStatusMessages.NoDeviceAction}");
                    return 0;
                }

                var shell = await new WindowsIPhoneMediaEnumerator(
                        maxDepth: 20,
                        maxItems: 0,
                        wpdEnumerator: new UnavailableMediaEnumerator("WPD bypassed for Shell DCIM count."),
                        useShellFallback: true)
                    .ListMediaObjectsAsync(device, cancellationToken)
                    .ConfigureAwait(false);
                WriteEnumerationCountSection(shell);
                WriteExtensionCounts(shell.Objects);
                return 0;
            }).ConfigureAwait(false);
    }

    private static async Task<int> IPhonePhotoImportCountAsync(string rootPath, int timeoutSeconds)
    {
        var progress = new WpdOperationProgress();
        return await RunTimedCliOperationAsync(
            "iPhone PhotoImport count",
            timeoutSeconds,
            progress,
            async cancellationToken =>
            {
                await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                Console.WriteLine("Windows.Media.Import / PhotoImport API count");
                Console.WriteLine("No files were copied. Raw device identifiers are redacted.");
                WritePhotoImportAvailability();
                return 0;
            }).ConfigureAwait(false);
    }

    private static void WriteWpdCountSection(WpdDiagnosticDumpResult dump)
    {
        Console.WriteLine("WPD direct count");
        Console.WriteLine($"  Device count: {dump.Devices.Count}");
        if (!string.IsNullOrWhiteSpace(dump.WarningCode))
        {
            Console.WriteLine($"  Status: Failed");
            Console.WriteLine($"  Warning: {dump.WarningCode} - {dump.WarningMessage}");
            return;
        }

        if (dump.Devices.Count == 0)
        {
            Console.WriteLine("  Status: NoDevice");
            Console.WriteLine("  Total media candidates: 0");
            return;
        }

        foreach (var device in dump.Devices)
        {
            Console.WriteLine($"  Device: {device.DisplayName}");
            Console.WriteLine($"    Status: {device.ScanStatus}");
            Console.WriteLine($"    Stable hash: {device.StableHashShort}");
            Console.WriteLine($"    Root child count: {device.RootChildCount}");
            Console.WriteLine($"    Storage object count: {device.ObjectCount}");
            Console.WriteLine($"    Objects in a {IPhonePhotoFolders.Label}: {device.DcimObjectCount}");
            Console.WriteLine($"    Total folders visited: {device.FolderCount}");
            Console.WriteLine($"    Total objects visited: {device.ObjectCount}");
            Console.WriteLine($"    Media candidates: {device.MediaObjectCount}");
            Console.WriteLine($"    Traversal limit: {(device.TraversalLimit is null ? "none" : device.TraversalLimit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
            if (!string.IsNullOrWhiteSpace(device.WarningCode))
            {
                Console.WriteLine($"    Warning: {device.WarningCode} - {device.WarningMessage}");
            }

            if (device.ExtensionCounts.Count > 0)
            {
                Console.WriteLine("    Media candidates by extension:");
                foreach (var pair in device.ExtensionCounts.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    Console.WriteLine($"      .{pair.Key}: {pair.Value}");
                }
            }
        }
    }

    private static readonly SupportedMediaTypePolicy ShellCountPolicy = new();

    private static void WriteEnumerationCountSection(WindowsIPhoneMediaEnumerationResult result)
    {
        Console.WriteLine($"  Backend: {result.BackendName}");
        Console.WriteLine($"  Status: {(result.IsAvailable ? result.ScanStatus : "Failed")}");
        Console.WriteLine($"  Total folders visited: {result.FoldersVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}");
        Console.WriteLine($"  Total objects visited: {result.ObjectsVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? result.Objects.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        // T74: photos and videos by the WPD count's rule; every file the backend listed on its own line.
        Console.WriteLine($"  Files listed: {result.Objects.Count}");
        Console.WriteLine($"  Media candidates: {result.Objects.Count(item => WindowsIPhoneMediaEnumerator.IsMediaCandidate(item, ShellCountPolicy))}");
        Console.WriteLine($"  Traversal limit: {(result.TraversalLimit is null ? "none" : result.TraversalLimit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        if (!string.IsNullOrWhiteSpace(result.WarningCode))
        {
            Console.WriteLine($"  Warning: {result.WarningCode} - {result.WarningMessage}");
            Console.WriteLine($"  Recommended action: {result.RecommendedAction}");
        }
    }

    private static void WriteNormalScanCountSection(IPhoneMediaScanResult scan)
    {
        Console.WriteLine($"  Scan id: {scan.ScanId}");
        Console.WriteLine($"  Fresh scan: {scan.IsFreshScan}");
        Console.WriteLine($"  Backend: {scan.BackendName}");
        Console.WriteLine($"  Status: {scan.ScanStatus}");
        Console.WriteLine($"  Total media candidates: {scan.TotalFound}");
        Console.WriteLine($"  New: {scan.NewCount}; likely existing: {scan.LikelyExistingCount}; unknown: {scan.UnknownCount}; unsupported: {scan.UnsupportedCount}; inaccessible: {scan.InaccessibleCount}; errors: {scan.ErrorCount}");
        Console.WriteLine($"  Objects visited: {scan.ObjectsVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}");
        Console.WriteLine($"  Folders visited: {scan.FoldersVisited?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}");
        Console.WriteLine($"  Traversal limit: {(scan.TraversalLimit is null ? "none" : scan.TraversalLimit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        Console.WriteLine($"  Import session id: {scan.ImportSessionId ?? "-"}");
        Console.WriteLine($"  Message: {scan.UserMessage}");
    }

    private static void WriteExtensionCounts(IReadOnlyList<WindowsIPhoneMediaObject> objects)
    {
        var extensionCounts = objects
            .Select(item => Path.GetExtension(item.Name).TrimStart('.').ToLowerInvariant())
            .Where(extension => !string.IsNullOrWhiteSpace(extension))
            .GroupBy(extension => extension, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (extensionCounts.Length == 0)
        {
            return;
        }

        Console.WriteLine("Media candidates by extension:");
        foreach (var group in extensionCounts)
        {
            Console.WriteLine($"  .{group.Key}: {group.Count()}");
        }
    }

    private static void WritePhotoImportAvailability()
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("  Supported: false");
            Console.WriteLine("  Status: API unavailable");
            Console.WriteLine("  Reason: Windows.Media.Import is only available on Windows.");
            return;
        }

        var managerType = Type.GetType("Windows.Media.Import.PhotoImportManager, Windows", throwOnError: false)
                          ?? Type.GetType("Windows.Media.Import.PhotoImportManager, Windows.Foundation.UniversalApiContract", throwOnError: false);
        if (managerType is null)
        {
            Console.WriteLine("  Supported: false");
            Console.WriteLine("  Status: API projection unavailable");
            Console.WriteLine("  Reason: Windows.Media.Import PhotoImportManager is not available to this unpackaged CLI/WPF runtime. WPD/Shell remain the active local scan backends.");
            return;
        }

        Console.WriteLine("  Supported: unknown");
        Console.WriteLine("  Status: API type found, but enumeration is not enabled in this unpackaged helper yet.");
        Console.WriteLine($"  Type: {managerType.FullName}");
        Console.WriteLine("  Reason: PhotoImport requires an async WinRT projection path; this command records availability without importing or copying files.");
    }

    /// <summary>
    /// Diagnostics (T58, read only): the first media objects of each extension on the connected iPhone, with every
    /// property WPD returns for them (dates, sizes, the persistent id as a hash). Nothing is copied or written.
    /// </summary>
    /// <summary>
    /// The hidden-folders experiment (T73c): waits for the iPhone to appear (asking Windows' device list, no device opened),
    /// optionally a delay more, lists its folders once and writes everything to the out file: when it appeared, how long
    /// after the listing started, the raw order, the numbers. Read only. Prints one line: the count.
    /// --iphone-folder-record out.json [--label text] [--wait-device] [--delay seconds] [--children]
    /// </summary>
    private static async Task<int> IPhoneFolderRecordAsync(string[] args)
    {
        var outFile = args[1];
        string Option(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : "";
        var wait = args.Contains("--wait-device");
        var children = args.Contains("--children");
        var delay = double.TryParse(Option("--delay"), System.Globalization.CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;
        var api = new WpdPortableDeviceApi();
        if (args.Contains("--wait-gone"))
        {
            // Gone means gone for a few seconds: the device list flickers while an iPhone connects.
            var goneSince = DateTimeOffset.UtcNow;
            while (DateTimeOffset.UtcNow - goneSince < TimeSpan.FromSeconds(4))
            {
                if ((await api.ListDevicesAsync().ConfigureAwait(false)).Any(WpdDeviceMatcher.LooksLikeIPhone))
                {
                    goneSince = DateTimeOffset.UtcNow;
                }

                await Task.Delay(200).ConfigureAwait(false);
            }
        }

        var started = DateTimeOffset.UtcNow;
        WpdDeviceInfo? device = null;
        while (device is null)
        {
            device = (await api.ListDevicesAsync().ConfigureAwait(false)).FirstOrDefault(WpdDeviceMatcher.LooksLikeIPhone);
            if (device is null)
            {
                if (!wait || DateTimeOffset.UtcNow - started > TimeSpan.FromMinutes(5))
                {
                    Console.WriteLine("No iPhone. Nothing was read.");
                    return 1;
                }

                await Task.Delay(200).ConfigureAwait(false);
            }
        }

        var appeared = DateTimeOffset.UtcNow;
        await Task.Delay(TimeSpan.FromSeconds(delay)).ConfigureAwait(false);
        var listing = DateTimeOffset.UtcNow;
        var probe = api.ProbeFolderListing(device.DeviceId, children);
        await File.WriteAllTextAsync(outFile, JsonSerializer.Serialize(new { Label = Option("--label"), WaitedForDevice = wait, Appeared = appeared, ListingStarted = listing, SecondsFromAppearing = (listing - appeared).TotalSeconds, Probe = probe }, JsonOptions)).ConfigureAwait(false);
        Console.WriteLine($"{Option("--label")}: folders {probe.Folders.Count} of 118; {(listing - appeared).TotalSeconds:0.0} s after appearing{(wait ? "" : " (it was there already)")}; objects {probe.Folders.Sum(folder => folder.Children)}; {probe.ElapsedMs:0} ms");
        return 0;
    }

    private static async Task<int> IPhoneScanTimingAsync(string outDirectory, string label, int sample, WpdFirstRead firstRead)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromHours(3));
        var api = new WpdPortableDeviceApi();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var devices = await api.ListDevicesAsync(cancellation.Token).ConfigureAwait(false);
        var lookupMs = clock.Elapsed.TotalMilliseconds;
        var device = devices.FirstOrDefault(WpdDeviceMatcher.LooksLikeIPhone);
        if (device is null)
        {
            Console.WriteLine($"WPD devices: {devices.Count}; no iPhone. Nothing was read.");
            return 1;
        }

        WpdScanTimingReport report;
        try
        {
            report = await api.MeasureScanTimingAsync(device.DeviceId, sample, batchSize: 256, firstRead, cancellation.Token).ConfigureAwait(false);
        }
        catch (WpdPortableDeviceException ex)
        {
            Console.WriteLine($"The timing stopped: {ex.ErrorCode} - {ex.Message}");
            return 1;
        }

        Directory.CreateDirectory(outDirectory);
        var summary = $"iPhone scan timing '{label}', {DateTimeOffset.UtcNow:O}{Environment.NewLine}Device hash: {WpdDeviceMatcher.StableHashShort(device.DeviceId)}{Environment.NewLine}{IPhoneScanTimingSummary.Format(report, lookupMs)}";
        Console.Write(summary);
        await File.WriteAllTextAsync(Path.Combine(outDirectory, $"{label}-timing.txt"), summary).ConfigureAwait(false);
        await File.WriteAllTextAsync(
            Path.Combine(outDirectory, $"{label}-timing.json"),
            System.Text.Json.JsonSerializer.Serialize(new { LookupMs = lookupMs, Report = report with { Files = [] } }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true })).ConfigureAwait(false);
        await File.WriteAllLinesAsync(Path.Combine(outDirectory, $"{label}-ids.tsv"), IPhoneScanTimingSummary.IdentityLines(report.Files)).ConfigureAwait(false);
        Console.WriteLine($"Written to {outDirectory}: {label}-timing.txt, {label}-timing.json, {label}-ids.tsv. Nothing was copied.");
        return 0;
    }

    private static async Task<int> IPhoneWpdPropertiesAsync(int perKind)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var api = new WpdPortableDeviceApi();
        var started = System.Diagnostics.Stopwatch.StartNew();
        var devices = await api.ListDevicesAsync(cancellation.Token).ConfigureAwait(false);
        var device = devices.FirstOrDefault(WpdDeviceMatcher.LooksLikeIPhone);
        Console.WriteLine($"WPD devices: {devices.Count}; iPhone: {(device is null ? "none" : device.FriendlyName)}");
        if (device is null)
        {
            return 1;
        }

        var traversal = await api.ListObjectsAsync(device.DeviceId, maxDepth: 12, maxItems: 0, cancellation.Token).ConfigureAwait(false);
        Console.WriteLine($"Objects: {traversal.Objects.Count}; termination {traversal.TerminationReason}; listed in {started.Elapsed.TotalSeconds:0.0} s");
        var media = traversal.Objects
            .Where(item => !string.IsNullOrWhiteSpace(Path.GetExtension(item.OriginalFilename ?? item.Name)))
            .ToList();
        var withCreated = media.Count(item => item.CreatedAtUtc is not null);
        var withModified = media.Count(item => item.ModifiedAtUtc is not null);
        var withId = media.Count(item => !string.IsNullOrWhiteSpace(item.PersistentUniqueId));
        Console.WriteLine($"Files: {media.Count}; with created date {withCreated}; with modified date {withModified}; with persistent id {withId}; with size {media.Count(item => item.Size is not null)}");
        Console.WriteLine($"Distinct persistent ids: {media.Select(item => item.PersistentUniqueId).Where(id => id is not null).Distinct(StringComparer.Ordinal).Count()}");
        foreach (var folder in media.GroupBy(item => Path.GetDirectoryName((item.VirtualPath ?? "").Replace('/', '\\')) ?? "").OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            Console.WriteLine($"Folder {folder.Key}: {folder.Count()} files ({string.Join(", ", folder.GroupBy(item => Path.GetExtension(item.OriginalFilename ?? item.Name).ToUpperInvariant()).Select(group => $"{group.Key} {group.Count()}"))})");
        }

        var sample = media
            .GroupBy(item => Path.GetExtension(item.OriginalFilename ?? item.Name).ToUpperInvariant())
            .SelectMany(group => group.Take(perKind))
            .ToList();
        var dumps = await api.DumpObjectPropertiesAsync(device.DeviceId, sample.Select(item => item.ObjectId).ToList(), cancellation.Token).ConfigureAwait(false);
        foreach (var (name, properties) in dumps)
        {
            Console.WriteLine($"Object {name}:");
            foreach (var property in properties)
            {
                Console.WriteLine($"  {property.Name} [{property.VariantType}] = {property.Value ?? "-"}");
            }
        }

        Console.WriteLine("Read only: nothing was copied or written to the iPhone.");
        return 0;
    }

    private static async Task<int> IPhoneWpdDumpAsync(string rootPath, int maxDepth, int limit, int timeoutSeconds)
    {
        var progress = new WpdOperationProgress();
        return await RunTimedCliOperationAsync(
            "iPhone WPD dump",
            timeoutSeconds,
            progress,
            async cancellationToken =>
            {
                await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                var dump = await new WpdDiagnostics(new WpdPortableDeviceApi(progress))
                    .DumpAsync(maxDepth, limit, cancellationToken)
                    .ConfigureAwait(false);

                Console.WriteLine($"WPD dump captured: {FormatDate(dump.CapturedAtUtc)}");
                Console.WriteLine($"Device count: {dump.Devices.Count}");
                if (!string.IsNullOrWhiteSpace(dump.WarningCode))
                {
                    Console.WriteLine($"Warning: {dump.WarningCode} - {dump.WarningMessage}");
                }

                foreach (var device in dump.Devices)
                {
                    Console.WriteLine($"Device: {device.DisplayName}");
                    Console.WriteLine($"  Manufacturer: {device.Manufacturer ?? "-"}");
                    Console.WriteLine($"  Description: {device.Description ?? "-"}");
                    Console.WriteLine($"  Stable hash: {device.StableHashShort}");
                    Console.WriteLine("  Open: " + (device.Opened ? "read-only, succeeded" : $"failed ({device.WarningCode})"));
                    Console.WriteLine($"  Status: {device.ScanStatus}");
                    Console.WriteLine($"  Traversal limit: {(device.TraversalLimit is null ? "none" : device.TraversalLimit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
                    Console.WriteLine($"  Objects: {device.ObjectCount}");
                    Console.WriteLine($"  Folders: {device.FolderCount}");
                    Console.WriteLine($"  Root children: {device.RootChildCount}");
                    Console.WriteLine($"  Objects in a {IPhonePhotoFolders.Label}: {device.DcimObjectCount}");
                    Console.WriteLine($"  Media objects: {device.MediaObjectCount}");
                    if (!string.IsNullOrWhiteSpace(device.WarningCode))
                    {
                        Console.WriteLine($"  Warning: {device.WarningCode} - {device.WarningMessage}");
                    }

                    var sampleObjects = device.SampleObjects ?? [];
                    if (sampleObjects.Count > 0)
                    {
                        Console.WriteLine("  Object tree sample:");
                        foreach (var item in sampleObjects.Take(20))
                        {
                            Console.WriteLine($"    {item.Name} | parent={RedactIdentifier(item.ParentObjectId)} | object={RedactIdentifier(item.ObjectId)} | content={FormatGuid(item.ContentType)} | format={FormatGuid(item.Format)} | size={FormatNullableSize(item.Size)} | path={RedactVirtualPath(item.VirtualPath)}");
                        }
                    }

                    if (device.ExtensionCounts.Count > 0)
                    {
                        Console.WriteLine("  Extensions:");
                        foreach (var pair in device.ExtensionCounts.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                        {
                            Console.WriteLine($"    .{pair.Key}: {pair.Value}");
                        }
                    }

                    foreach (var media in device.SampleMedia.Take(20))
                    {
                        Console.WriteLine($"  Media: {media.OriginalFilename ?? media.Name} | {FormatNullableSize(media.Size)} | object={RedactIdentifier(media.ObjectId)} | path={RedactVirtualPath(media.VirtualPath)}");
                    }
                }

                if (dump.Devices.Count == 0)
                {
                    Console.WriteLine("No iPhone-like WPD devices were exposed to Pearl Photos.");
                }

                Console.WriteLine("No files were copied. Raw device identifiers are redacted.");
                return 0;
            }).ConfigureAwait(false);
    }

    private static async Task<int> IPhoneWpdDumpJsonAsync(string rootPath, int maxDepth, int limit, int timeoutSeconds)
    {
        var progress = new WpdOperationProgress();
        return await RunTimedJsonOperationAsync(
            "iPhone WPD dump",
            timeoutSeconds,
            progress,
            async cancellationToken =>
            {
                await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                var dump = await new WpdDiagnostics(new WpdPortableDeviceApi(progress))
                    .DumpAsync(maxDepth, limit, cancellationToken)
                    .ConfigureAwait(false);
                return ToJsonResult(dump, elapsedMs: 0);
            }).ConfigureAwait(false);
    }

    private static async Task<int> IPhoneWpdScanAsync(string rootPath, int limit, int timeoutSeconds)
    {
        var progress = new WpdOperationProgress();
        return await RunTimedCliOperationAsync(
            "iPhone WPD scan",
            timeoutSeconds,
            progress,
            async cancellationToken =>
            {
                var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                var api = new WpdPortableDeviceApi(progress);
                var detector = new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(api));
                var scanner = new WindowsIPhoneMediaScanner(
                    deviceDetector: detector,
                    mediaEnumerator: new WpdIPhoneMediaEnumerator(api, maxItems: limit));
                var result = await scanner.ScanFirstAvailableAsync(paths, cancellationToken).ConfigureAwait(false);

                WriteIPhoneScanResult(result, verbose: true);
                Console.WriteLine("Backend: WPD direct scan");
                return 0;
            }).ConfigureAwait(false);
    }

    private static async Task<int> IPhoneWpdScanJsonAsync(string rootPath, int limit, int timeoutSeconds)
    {
        var progress = new WpdOperationProgress();
        return await RunTimedJsonOperationAsync(
            "iPhone WPD scan",
            timeoutSeconds,
            progress,
            async cancellationToken =>
            {
                var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                var api = new WpdPortableDeviceApi(progress);
                var detector = new WindowsIPhoneDeviceDetector(new WpdPortableDeviceEnumerator(api));
                var scanner = new WindowsIPhoneMediaScanner(
                    deviceDetector: detector,
                    mediaEnumerator: new WpdIPhoneMediaEnumerator(api, maxItems: limit));
                var result = await scanner.ScanFirstAvailableAsync(paths, cancellationToken).ConfigureAwait(false);
                return ToJsonResult(result, elapsedMs: 0);
            }).ConfigureAwait(false);
    }

    private static async Task<int> ListIPhoneScanItemsAsync(string rootPath, string sessionId, IReadOnlyList<string> flags)
    {
        string? status = null;
        var limit = 200;
        for (var index = 0; index < flags.Count; index++)
        {
            if (string.Equals(flags[index], "--status", StringComparison.Ordinal))
            {
                if (++index >= flags.Count || string.IsNullOrWhiteSpace(flags[index]))
                {
                    Console.Error.WriteLine("--status requires a planning status.");
                    return 2;
                }

                status = flags[index];
                continue;
            }

            if (string.Equals(flags[index], "--limit", StringComparison.Ordinal))
            {
                if (++index >= flags.Count || !int.TryParse(flags[index], out limit) || limit < 1)
                {
                    Console.Error.WriteLine("--limit requires a positive integer.");
                    return 2;
                }

                continue;
            }

            Console.Error.WriteLine($"Unknown option: {flags[index]}");
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var session = await RequireIPhoneSessionAsync(paths, sessionId).ConfigureAwait(false);
        var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId).ConfigureAwait(false);
        var filtered = items
            .Where(item => string.IsNullOrWhiteSpace(status)
                || string.Equals(item.PlanningStatus, status, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .ToArray();
        Console.WriteLine($"Session: {session.Id}");
        Console.WriteLine($"Scan: {session.ScanStatus ?? "Unknown"}/{session.ScanTerminationReason ?? "UnknownFailure"}");
        Console.WriteLine($"Backend: {session.ScanBackend ?? "Unknown"}");
        Console.WriteLine($"Items shown: {filtered.Length} of {items.Count}");
        foreach (var item in filtered)
        {
            Console.WriteLine($"{item.Id}\tselected={item.IsSelected}\t{item.PlanningStatus ?? item.Status.ToString()}\t{item.MediaType ?? "Unknown"}\t{item.FileSize?.ToString() ?? "-"}\t{item.SourceName}");
        }

        return 0;
    }

    private static async Task<int> SelectIPhoneItemsAsync(string rootPath, string sessionId, IReadOnlyList<string> flags)
    {
        if (flags.Count != 2 || !string.Equals(flags[0], "--items", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Usage: PearlPhotos.App --iphone-select-items <library> <session-id> --items <id1,id2,...>");
            return 2;
        }

        var itemIds = flags[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (itemIds.Length == 0 || itemIds.Distinct(StringComparer.Ordinal).Count() != itemIds.Length)
        {
            Console.Error.WriteLine("--items requires one or more unique item ids.");
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        await RequireIPhoneSessionAsync(paths, sessionId).ConfigureAwait(false);
        var repository = new ImportSessionItemRepository(paths);
        await repository.SetSelectionAsync(sessionId, itemIds, selected: true).ConfigureAwait(false);
        Console.WriteLine($"Selected eligible iPhone items: {await repository.CountSelectedEligibleAsync(sessionId).ConfigureAwait(false)}");
        return 0;
    }

    private static async Task<int> ClearIPhoneSelectionAsync(string rootPath, string sessionId)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        await RequireIPhoneSessionAsync(paths, sessionId).ConfigureAwait(false);
        await new ImportSessionItemRepository(paths).ClearSelectionAsync(sessionId).ConfigureAwait(false);
        Console.WriteLine("Selected eligible iPhone items: 0");
        return 0;
    }

    private static async Task<int> SelectEligibleIPhoneItemsAsync(string rootPath, string sessionId, IReadOnlyList<string> flags)
    {
        if (flags.Count != 2 || !string.Equals(flags[0], "--status", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Usage: PearlPhotos.App --iphone-select-eligible <library> <session-id> --status <new|unknown|new-unknown>");
            return 2;
        }

        var statuses = flags[1].ToLowerInvariant() switch
        {
            "new" => new[] { IPhoneMediaPlanningStatus.New },
            "unknown" => new[] { IPhoneMediaPlanningStatus.Unknown },
            "new-unknown" or "new,unknown" => new[] { IPhoneMediaPlanningStatus.New, IPhoneMediaPlanningStatus.Unknown },
            _ => []
        };
        if (statuses.Length == 0)
        {
            Console.Error.WriteLine("Only new, unknown, or new-unknown can be bulk-selected.");
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        await RequireIPhoneSessionAsync(paths, sessionId).ConfigureAwait(false);
        var repository = new ImportSessionItemRepository(paths);
        var changed = await repository.SelectEligibleAsync(sessionId, statuses).ConfigureAwait(false);
        Console.WriteLine($"Items selected by this command: {changed}");
        Console.WriteLine($"Selected eligible iPhone items: {await repository.CountSelectedEligibleAsync(sessionId).ConfigureAwait(false)}");
        return 0;
    }

    private static async Task<int> CountSelectedIPhoneItemsAsync(string rootPath, string sessionId)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        await RequireIPhoneSessionAsync(paths, sessionId).ConfigureAwait(false);
        var count = await new ImportSessionItemRepository(paths).CountSelectedEligibleAsync(sessionId).ConfigureAwait(false);
        Console.WriteLine($"Selected eligible iPhone items: {count}");
        return 0;
    }

    private static async Task<ImportSession> RequireIPhoneSessionAsync(LibraryPaths paths, string sessionId)
    {
        var session = await new ImportSessionRepository(paths).GetByIdAsync(sessionId).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The iPhone scan session was not found.");
        if (!string.Equals(session.SourceType, ImportSourceType.IPhone.ToString(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The requested session is not an iPhone scan session.");
        }

        return session;
    }

    private static bool TryParseIPhoneImportOptions(
        IReadOnlyList<string> flags,
        out ImportOptions options,
        out string? sessionId,
        out IReadOnlyList<string> selectedItemIds,
        out int? limit,
        out bool allowPartialScan,
        out bool verbose,
        out int timeoutSeconds,
        out string error)
    {
        options = ImportOptions.Default;
        sessionId = null;
        selectedItemIds = [];
        limit = null;
        allowPartialScan = false;
        verbose = false;
        timeoutSeconds = 7200;
        error = "";

        var optionFlags = new List<string>();
        string? destinationFolderPath = null;
        string? destinationFolderId = null;
        for (var index = 0; index < flags.Count; index++)
        {
            var flag = flags[index];
            if (string.Equals(flag, "--verbose", StringComparison.Ordinal))
            {
                verbose = true;
                continue;
            }

            if (string.Equals(flag, "--allow-partial-scan", StringComparison.Ordinal))
            {
                allowPartialScan = true;
                continue;
            }

            if (string.Equals(flag, "--items", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || string.IsNullOrWhiteSpace(flags[index + 1]))
                {
                    error = "--items requires a comma-separated list of import session item ids.";
                    return false;
                }

                selectedItemIds = flags[++index]
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (selectedItemIds.Count == 0 || selectedItemIds.Distinct(StringComparer.Ordinal).Count() != selectedItemIds.Count)
                {
                    error = "--items must contain one or more unique import session item ids.";
                    return false;
                }

                continue;
            }

            if (string.Equals(flag, "--timeout-seconds", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out timeoutSeconds) || timeoutSeconds < 1)
                {
                    error = "--timeout-seconds requires a positive integer.";
                    return false;
                }

                index++;
                continue;
            }

            if (string.Equals(flag, "--destination-folder", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || string.IsNullOrWhiteSpace(flags[index + 1]))
                {
                    error = "--destination-folder requires a folder path.";
                    return false;
                }

                destinationFolderPath = flags[++index];
                continue;
            }

            if (string.Equals(flag, "--destination-folder-id", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || string.IsNullOrWhiteSpace(flags[index + 1]))
                {
                    error = "--destination-folder-id requires a library folder id.";
                    return false;
                }

                destinationFolderId = flags[++index];
                continue;
            }

            if (string.Equals(flag, "--session", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || string.IsNullOrWhiteSpace(flags[index + 1]))
                {
                    error = "--session requires an import session id.";
                    return false;
                }

                sessionId = flags[++index];
                continue;
            }

            if (string.Equals(flag, "--limit", StringComparison.Ordinal))
            {
                if (index + 1 >= flags.Count || !int.TryParse(flags[index + 1], out var parsedLimit) || parsedLimit < 1)
                {
                    error = "--limit requires a positive integer.";
                    return false;
                }

                limit = parsedLimit;
                index++;
                continue;
            }

            optionFlags.Add(flag);
        }

        if (!string.IsNullOrWhiteSpace(destinationFolderPath) && !string.IsNullOrWhiteSpace(destinationFolderId))
        {
            error = "Use either --destination-folder or --destination-folder-id, not both.";
            return false;
        }

        if (!TryParseImportOptions(optionFlags, out options, out error))
        {
            return false;
        }

        options = options with
        {
            DestinationFolderPath = destinationFolderPath,
            DestinationFolderId = destinationFolderId
        };

        if (string.IsNullOrWhiteSpace(sessionId))
        {
            error = "--session is required. Scan first, explicitly select saved session items, then import that session.";
            return false;
        }

        return true;
    }

    private static async Task<int> ImportIPhoneAsync(
        string rootPath,
        ImportOptions options,
        string? sessionId,
        IReadOnlyList<string> explicitItemIds,
        int? limit,
        bool allowPartialScan,
        bool verbose,
        int timeoutSeconds)
    {
        var progress = new WpdOperationProgress();
        return await RunTimedCliOperationAsync(
            "iPhone import",
            timeoutSeconds,
            progress,
            async cancellationToken =>
            {
                var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);

                try
                {
                    var api = new WpdPortableDeviceApi(progress);
                    var scannerLimit = limit is > 0 ? limit.Value : 0;
                    var detector = new WindowsIPhoneDeviceDetector(new CompositeWindowsPortableDeviceEnumerator(
                        new WpdPortableDeviceEnumerator(api),
                        new WindowsPnpPortableDeviceEnumerator()));
                    var scanner = new WindowsIPhoneMediaScanner(
                        deviceDetector: detector,
                        mediaEnumerator: new WindowsIPhoneMediaEnumerator(
                            maxItems: scannerLimit,
                            wpdEnumerator: new WpdIPhoneMediaEnumerator(api, maxItems: scannerLimit)));
                    var executor = new IPhoneImportExecutor(
                        scanner: scanner,
                        transferService: new WindowsIPhoneMediaTransferService(
                            wpdTransferService: new WpdIPhoneMediaTransferService(api)));
                    var selectedItemIds = await ResolveSelectedIPhoneItemIdsAsync(
                        paths,
                        sessionId!,
                        explicitItemIds,
                        limit,
                        cancellationToken).ConfigureAwait(false);
                    var request = CreateConfirmedIPhoneImportRequest(sessionId!, selectedItemIds, options, allowPartialScan);
                    var result = await WithLibraryWriteLockAsync(
                            paths,
                            "CLI iPhone import",
                            () => executor.ExecuteAsync(paths, request, cancellationToken))
                        .ConfigureAwait(false);

                    WriteIPhoneImportResult(result, verbose);
                    return 0;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await writer.ErrorAsync(
                            DiagnosticModules.DeviceImport,
                            DiagnosticEventCodes.IPhoneImportFailed,
                            $"iPhone import failed: {ex.Message}",
                            cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                    Console.Error.WriteLine($"iPhone import failed: {ex.Message}");
                    return 1;
                }
            }).ConfigureAwait(false);
    }

    private static async Task<int> ImportIPhoneJsonAsync(
        string rootPath,
        ImportOptions options,
        string? sessionId,
        IReadOnlyList<string> explicitItemIds,
        int? limit,
        bool allowPartialScan,
        int timeoutSeconds,
        string? progressFilePath = null,
        string? stopFilePath = null)
    {
        var progress = new WpdOperationProgress();
        // The desktop's Stop and progress (T32b): a stop file it creates, a progress file this helper replaces.
        using var stop = new CancellationTokenSource();
        using var stopWatch = new CancellationTokenSource();
        var stopWatcher = stopFilePath is null ? Task.CompletedTask : WatchIPhoneStopFileAsync(stopFilePath, stop, stopWatch.Token);
        var heartbeat = progressFilePath is null ? Task.CompletedTask : BeatWhileReadingAsync(IPhoneImportProgressFile.HeartbeatPath(progressFilePath), progress, stopWatch.Token);
        var runControl = progressFilePath is null && stopFilePath is null
            ? null
            : new IPhoneImportRunControl
            {
                Progress = progressFilePath is null ? null : new IPhoneImportProgressFileWriter(progressFilePath),
                StopToken = stop.Token
            };
        try
        {
            return await ImportIPhoneJsonCoreAsync(rootPath, options, sessionId, explicitItemIds, limit, allowPartialScan, timeoutSeconds, progress, runControl)
                .ConfigureAwait(false);
        }
        finally
        {
            stopWatch.Cancel();
            await stopWatcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await heartbeat.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>
    /// Touches the heartbeat file whenever the WPD layer did something since the last beat (a chunk read, an object
    /// listed), so the desktop ends this helper only when the iPhone has really stopped answering (T58).
    /// </summary>
    private static async Task BeatWhileReadingAsync(string heartbeatPath, WpdOperationProgress progress, CancellationToken cancellationToken)
    {
        var last = DateTimeOffset.MinValue;
        while (!cancellationToken.IsCancellationRequested)
        {
            var activity = progress.Snapshot().UpdatedAtUtc;
            if (activity != last)
            {
                last = activity;
                try
                {
                    File.WriteAllText(heartbeatPath, activity.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The next beat tries again.
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task WatchIPhoneStopFileAsync(string stopFilePath, CancellationTokenSource stop, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (File.Exists(stopFilePath))
            {
                stop.Cancel();
                return;
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Writes the import's progress for the desktop, at most a few times a second (always the first and the last).</summary>
    private sealed class IPhoneImportProgressFileWriter(string path) : IProgress<IPhoneImportProgress>
    {
        private long lastWriteTicks;

        public void Report(IPhoneImportProgress value)
        {
            var now = Environment.TickCount64;
            if (value.Processed != 0 && value.Processed != value.Total && now - lastWriteTicks < 150)
            {
                return;
            }

            lastWriteTicks = now;
            try
            {
                IPhoneImportProgressFile.Write(path, value);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Progress is a courtesy; the import goes on and its result is complete.
            }
        }
    }

    private static async Task<int> ImportIPhoneJsonCoreAsync(
        string rootPath,
        ImportOptions options,
        string? sessionId,
        IReadOnlyList<string> explicitItemIds,
        int? limit,
        bool allowPartialScan,
        int timeoutSeconds,
        WpdOperationProgress progress,
        IPhoneImportRunControl? runControl)
    {
        return await RunTimedJsonOperationAsync(
            "iPhone import",
            timeoutSeconds,
            progress,
            async cancellationToken =>
            {
                var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
                var api = new WpdPortableDeviceApi(progress);
                var scannerLimit = limit is > 0 ? limit.Value : 0;
                var detector = new WindowsIPhoneDeviceDetector(new CompositeWindowsPortableDeviceEnumerator(
                    new WpdPortableDeviceEnumerator(api),
                    new WindowsPnpPortableDeviceEnumerator()));
                var scanner = new WindowsIPhoneMediaScanner(
                    deviceDetector: detector,
                    mediaEnumerator: new WindowsIPhoneMediaEnumerator(
                        maxItems: scannerLimit,
                        wpdEnumerator: new WpdIPhoneMediaEnumerator(api, maxItems: scannerLimit)));
                var executor = new IPhoneImportExecutor(
                    scanner: scanner,
                    transferService: new WindowsIPhoneMediaTransferService(
                        wpdTransferService: new WpdIPhoneMediaTransferService(api)));
                var selectedItemIds = await ResolveSelectedIPhoneItemIdsAsync(
                    paths,
                    sessionId!,
                    explicitItemIds,
                    limit,
                    cancellationToken).ConfigureAwait(false);
                var request = CreateConfirmedIPhoneImportRequest(sessionId!, selectedItemIds, options, allowPartialScan) with
                {
                    RunControl = runControl
                };
                var result = await WithLibraryWriteLockAsync(
                        paths,
                        "CLI iPhone import helper",
                        () => executor.ExecuteAsync(paths, request, cancellationToken))
                    .ConfigureAwait(false);
                return ToJsonResult(result, elapsedMs: 0);
            }).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<string>> ResolveSelectedIPhoneItemIdsAsync(
        LibraryPaths paths,
        string sessionId,
        IReadOnlyList<string> explicitItemIds,
        int? limit,
        CancellationToken cancellationToken)
    {
        var repository = new ImportSessionItemRepository(paths);
        if (explicitItemIds.Count > 0)
        {
            var sessionItems = await repository.ListBySessionIdAsync(sessionId, cancellationToken).ConfigureAwait(false);
            var requested = explicitItemIds.ToHashSet(StringComparer.Ordinal);
            var matching = sessionItems.Where(item => requested.Contains(item.Id)).ToArray();
            if (matching.Length != requested.Count
                || matching.Any(item => !IPhoneImportSelectionPolicy.IsEligible(item.PlanningStatus, item.AccessStatus)))
            {
                throw new IPhoneImportGateException("One or more explicit item ids are foreign, unknown, or ineligible.");
            }

            await repository.ClearSelectionAsync(sessionId, cancellationToken).ConfigureAwait(false);
            await repository.SetSelectionAsync(sessionId, explicitItemIds, selected: true, cancellationToken).ConfigureAwait(false);
        }

        var selected = await repository.ListSelectedEligibleBySessionIdAsync(sessionId, cancellationToken).ConfigureAwait(false);
        return selected
            .Take(limit is > 0 ? limit.Value : int.MaxValue)
            .Select(item => item.Id)
            .ToArray();
    }

    private static IPhoneImportRequest CreateConfirmedIPhoneImportRequest(
        string sessionId,
        IReadOnlyList<string> selectedItemIds,
        ImportOptions options,
        bool allowPartialScan)
        => new(
            SessionId: sessionId,
            SelectedItemIds: selectedItemIds,
            Options: options,
            AllowPartialScan: allowPartialScan,
            ConfirmedDestinationFolderId: options.DestinationFolderId,
            ConfirmedDestinationFolderPath: options.DestinationFolderPath,
            ConfirmedSkipExactDuplicates: options.SkipExactDuplicates);

    private static async Task<int> RunTimedCliOperationAsync(
        string operationName,
        int timeoutSeconds,
        WpdOperationProgress progress,
        Func<CancellationToken, Task<int>> operation)
    {
        using var cancellation = new CancellationTokenSource();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var operationTask = operation(cancellation.Token);
        var timeoutTask = Task.Delay(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));
        var completed = await Task.WhenAny(operationTask, timeoutTask).ConfigureAwait(false);
        if (completed == operationTask)
        {
            try
            {
                return await operationTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                stopwatch.Stop();
                Console.WriteLine($"{operationName} cancelled after {stopwatch.ElapsedMilliseconds} ms.");
                Console.WriteLine("No files were copied by this cancelled operation unless an earlier completed import item already reported success.");
                return 1;
            }
        }

        stopwatch.Stop();
        cancellation.Cancel();
        ObserveBackgroundFault(operationTask);
        var snapshot = progress.Snapshot();
        Console.WriteLine($"{operationName} timed out after {timeoutSeconds} second(s).");
        Console.WriteLine("iPhone scan timed out while Windows/WPD was enumerating the device.");
        Console.WriteLine($"Elapsed ms: {stopwatch.ElapsedMilliseconds}");
        Console.WriteLine($"Last WPD stage: {snapshot.LastStage}");
        Console.WriteLine($"Last WPD object hash: {snapshot.ObjectHash ?? "-"}");
        Console.WriteLine($"Objects scanned before timeout: {snapshot.ObjectCount}");
        Console.WriteLine(operationName.Contains("import", StringComparison.OrdinalIgnoreCase)
            ? "The import timeout returned control to the CLI. Completed items, if any, are reported before timeout; interrupted items must not create Assets."
            : "No files were copied by this timed-out diagnostic or scan step.");
        return 1;
    }

    private static async Task<int> RunTimedJsonOperationAsync(
        string operationName,
        int timeoutSeconds,
        WpdOperationProgress progress,
        Func<CancellationToken, Task<IPhoneWpdHelperResult>> operation)
    {
        using var cancellation = new CancellationTokenSource();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var operationTask = operation(cancellation.Token);
        var timeoutTask = Task.Delay(TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));
        var completed = await Task.WhenAny(operationTask, timeoutTask).ConfigureAwait(false);
        if (completed == operationTask)
        {
            try
            {
                var result = await operationTask.ConfigureAwait(false);
                stopwatch.Stop();
                WriteJsonResult(result with { ElapsedMs = stopwatch.ElapsedMilliseconds });
                return result.Ok ? 0 : 1;
            }
            catch (OperationCanceledException)
            {
                stopwatch.Stop();
                WriteJsonResult(IPhoneJsonFailure(
                    IPhoneWpdHelperStatuses.Cancelled,
                    $"{operationName} cancelled.",
                    elapsedMs: stopwatch.ElapsedMilliseconds));
                return 1;
            }
            catch (IPhoneImportGateException ex)
            {
                // A refusal before anything was copied (not enough space, a stale scan): its own words reach the page.
                stopwatch.Stop();
                WriteJsonResult(IPhoneJsonFailure(
                    IPhoneWpdHelperStatuses.Failed,
                    ex.Message,
                    errorCode: "ImportRefused",
                    elapsedMs: stopwatch.ElapsedMilliseconds));
                return 1;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                WriteJsonResult(IPhoneJsonFailure(
                    IPhoneWpdHelperStatuses.Failed,
                    $"{operationName} failed: {ex.Message}",
                    errorCode: ex.GetType().Name,
                    elapsedMs: stopwatch.ElapsedMilliseconds));
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        stopwatch.Stop();
        cancellation.Cancel();
        ObserveBackgroundFault(operationTask);
        var snapshot = progress.Snapshot();
        WriteJsonResult(new IPhoneWpdHelperResult(
            Ok: false,
            Backend: "WPD",
            Status: IPhoneWpdHelperStatuses.TimedOut,
            ElapsedMs: stopwatch.ElapsedMilliseconds,
            DeviceCount: 0,
            Devices: [],
            CandidateCount: 0,
            Candidates: [],
            Warnings:
            [
                $"{operationName} timed out after {timeoutSeconds} second(s).",
                $"Last WPD stage: {snapshot.LastStage}.",
                $"Last WPD object hash: {snapshot.ObjectHash ?? "-"}."
            ],
            ErrorCode: DiagnosticEventCodes.IPhoneWpdHelperTimedOut,
            ErrorMessage: operationName.Contains("import", StringComparison.OrdinalIgnoreCase)
                ? "The isolated iPhone import helper timed out. Completed items, if any, were reported before timeout; interrupted items must not create Assets."
                : operationName == "iPhone media scan"
                    ? $"The iPhone scan stopped after {FormatScanLimit(timeoutSeconds)}, the limit it was given. No files were copied. A large iPhone needs about 20 minutes the first time after it is plugged in; scan again with a larger --timeout-seconds, or none (up to {FormatScanLimit((int)IPhoneScanOptions.LongestScan.TotalSeconds)})."
                    : "The isolated iPhone scan helper timed out. No files were copied by this scan.",
            DiagnosticLogPath: null,
            ObjectCount: snapshot.ObjectCount,
            TerminationReason: IPhoneScanTerminationReasons.TimedOut));
        return 1;
    }

    private static string FormatScanLimit(int seconds)
        => seconds >= 3600 && seconds % 3600 == 0 ? $"{seconds / 3600} h"
            : seconds >= 60 ? $"{seconds / 60.0:0.#} min"
            : $"{seconds} s";

    private static IPhoneWpdHelperResult ToJsonResult(IPhoneMediaScanResult result, long elapsedMs)
    {
        var status = result.Device is null
            ? IPhoneWpdHelperStatuses.NoDevice
            : result.ScanStatus switch
            {
                IPhoneMediaScanStatuses.Completed when result.TerminationReason == IPhoneScanTerminationReasons.Exhausted
                    => IPhoneWpdHelperStatuses.Completed,
                IPhoneMediaScanStatuses.Partial => IPhoneWpdHelperStatuses.Partial,
                IPhoneMediaScanStatuses.TimedOut => IPhoneWpdHelperStatuses.TimedOut,
                IPhoneMediaScanStatuses.Cancelled => IPhoneWpdHelperStatuses.Cancelled,
                _ => IPhoneWpdHelperStatuses.Failed
            };

        return new IPhoneWpdHelperResult(
            Ok: status is IPhoneWpdHelperStatuses.Completed or IPhoneWpdHelperStatuses.Partial or IPhoneWpdHelperStatuses.NoDevice or IPhoneWpdHelperStatuses.MediaNotAccessible,
            Backend: result.BackendName,
            Status: status,
            ElapsedMs: elapsedMs,
            DeviceCount: result.Device is null ? 0 : 1,
            Devices: result.Device is null ? [] : [ToJsonDevice(result.Device)],
            CandidateCount: result.TotalFound,
            // Persisted scan sessions are the authoritative candidate transport. Avoid
            // serializing tens of thousands of candidates through the helper stdout pipe.
            Candidates: string.IsNullOrWhiteSpace(result.ImportSessionId)
                ? result.Candidates.Select(ToJsonCandidate).ToArray()
                : [],
            Warnings: result.Warnings.Select(warning => $"{warning.Code}: {warning.Message} Recommended action: {warning.RecommendedAction}").ToArray(),
            ErrorCode: null,
            ErrorMessage: result.UserMessage,
            DiagnosticLogPath: null,
            ImportSessionId: result.ImportSessionId,
            NewCount: result.NewCount,
            LikelyExistingCount: result.LikelyExistingCount,
            UnknownCount: result.UnknownCount,
            UnsupportedCount: result.UnsupportedCount,
            InaccessibleCount: result.InaccessibleCount,
            ErrorCount: result.ErrorCount,
            ObjectCount: result.ObjectsVisited,
            MediaObjectCount: result.TotalFound,
            DcimObjectCount: null,
            ImportReport: null,
            FolderCount: result.FoldersVisited,
            TraversalLimit: result.TraversalLimit,
            IsFreshScan: result.IsFreshScan,
            TerminationReason: result.TerminationReason,
            DepthLimit: result.DepthLimit,
            DepthLimitReached: result.DepthLimitReached,
            Provenance: result.Provenance);
    }

    private static IPhoneWpdHelperResult ToJsonResult(WpdDiagnosticDumpResult dump, long elapsedMs)
    {
        var devices = dump.Devices
            .Select(device => new IPhoneWpdHelperDevice(
                DisplayName: device.DisplayName,
                Manufacturer: device.Manufacturer,
                Model: device.Description,
                DeviceIdHash: device.StableHashShort,
                AccessStatus: string.IsNullOrWhiteSpace(device.WarningCode)
                    ? IPhoneDeviceAccessStatus.Connected.ToString()
                    : IPhoneDeviceAccessStatus.MediaNotAccessible.ToString()))
            .ToArray();
        var sampleCandidates = dump.Devices
            .SelectMany(device => device.SampleMedia)
            .Select(media => new IPhoneWpdHelperCandidate(
                CandidateId: WpdDeviceMatcher.StableHashShort($"{media.ObjectId}|{media.OriginalFilename ?? media.Name}"),
                Filename: media.OriginalFilename ?? media.Name,
                Extension: Path.GetExtension(media.OriginalFilename ?? media.Name),
                MediaType: GuessMediaTypeName(media.OriginalFilename ?? media.Name),
                PlanningStatus: IPhoneMediaPlanningStatus.Unknown.ToString(),
                SizeBytes: media.Size,
                TakenAtUtc: media.ModifiedAtUtc ?? media.CreatedAtUtc,
                ObjectIdHash: WpdDeviceMatcher.StableHashShort(media.ObjectId)))
            .ToArray();
        var warnings = dump.Devices
            .Where(device => !string.IsNullOrWhiteSpace(device.WarningCode))
            .Select(device => $"{device.WarningCode}: {device.WarningMessage}")
            .Concat(string.IsNullOrWhiteSpace(dump.WarningCode) ? [] : [$"{dump.WarningCode}: {dump.WarningMessage}"])
            .ToArray();

        var failed = dump.Devices.Any(device => string.Equals(device.ScanStatus, IPhoneMediaScanStatuses.Failed, StringComparison.Ordinal));
        var partial = dump.Devices.Any(device => string.Equals(device.ScanStatus, IPhoneMediaScanStatuses.Partial, StringComparison.Ordinal));
        var terminationReason = dump.Devices
            .Select(device => device.TerminationReason)
            .FirstOrDefault(reason => !string.Equals(reason, IPhoneScanTerminationReasons.Exhausted, StringComparison.Ordinal))
            ?? (dump.Devices.Count > 0 ? IPhoneScanTerminationReasons.Exhausted : IPhoneScanTerminationReasons.BackendUnavailable);
        return new IPhoneWpdHelperResult(
            Ok: !failed && string.IsNullOrWhiteSpace(dump.WarningCode),
            Backend: "WPD",
            Status: dump.Devices.Count == 0
                ? IPhoneWpdHelperStatuses.NoDevice
                : failed
                    ? IPhoneWpdHelperStatuses.Failed
                : partial
                    ? IPhoneWpdHelperStatuses.Partial
                    : IPhoneWpdHelperStatuses.Completed,
            ElapsedMs: elapsedMs,
            DeviceCount: devices.Length,
            Devices: devices,
            CandidateCount: sampleCandidates.Length,
            Candidates: sampleCandidates,
            Warnings: warnings,
            ErrorCode: dump.WarningCode,
            ErrorMessage: dump.WarningMessage,
            DiagnosticLogPath: null,
            ObjectCount: dump.Devices.Sum(device => device.ObjectCount),
            MediaObjectCount: dump.Devices.Sum(device => device.MediaObjectCount),
            DcimObjectCount: dump.Devices.Sum(device => device.DcimObjectCount),
            FolderCount: dump.Devices.Sum(device => device.FolderCount),
            TraversalLimit: dump.Devices.Select(device => device.TraversalLimit).FirstOrDefault(value => value is not null),
            TerminationReason: terminationReason,
            DepthLimit: dump.Devices.Select(device => device.DepthLimit).FirstOrDefault(value => value is not null),
            DepthLimitReached: dump.Devices.Any(device => device.DepthLimitReached));
    }

    private static IPhoneWpdHelperResult ToJsonResult(IPhoneImportExecutionResult result, long elapsedMs)
    {
        var report = new IPhoneWpdHelperImportReport(
            SessionId: result.SessionId,
            TotalItems: result.TotalItems,
            ImportedCount: result.ImportedCount,
            SkippedDuplicates: result.SkippedDuplicates,
            ImportedDuplicatesCount: result.ImportedDuplicatesCount,
            FailedCount: result.FailedCount,
            InaccessibleCount: result.InaccessibleCount,
            UnsupportedCount: result.UnsupportedCount,
            PossiblyICloudCount: result.PossiblyICloudCount,
            DeviceDisconnectedCount: result.DeviceDisconnectedCount,
            AccessDeniedCount: result.AccessDeniedCount,
            SkipExactDuplicates: result.SkipExactDuplicates,
            Warnings: result.Warnings ?? [],
            ItemResults: result.ItemResults?
                .Select(item => new IPhoneWpdHelperImportItem(
                    CandidateId: item.CandidateId,
                    Filename: item.OriginalFilename,
                    Status: item.Status.ToString(),
                    ErrorCode: item.ErrorCode,
                    ErrorMessage: item.ErrorMessage))
                .ToArray() ?? [],
            UserMessage: result.UserMessage,
            Stopped: result.Stopped,
            NotStartedCount: result.NotStartedCount,
            StopReason: result.StopReason);

        var status = result.TotalItems == 0 && string.IsNullOrWhiteSpace(result.DeviceDisplayName)
            ? IPhoneWpdHelperStatuses.NoDevice
            : result.FailedCount > 0 && result.ImportedCount == 0 && result.SkippedDuplicates == 0
                ? IPhoneWpdHelperStatuses.Failed
                : IPhoneWpdHelperStatuses.Completed;

        return new IPhoneWpdHelperResult(
            Ok: status != IPhoneWpdHelperStatuses.Failed,
            Backend: "WPD",
            Status: status,
            ElapsedMs: elapsedMs,
            DeviceCount: string.IsNullOrWhiteSpace(result.DeviceDisplayName) ? 0 : 1,
            Devices: string.IsNullOrWhiteSpace(result.DeviceDisplayName)
                ? []
                :
                [
                    new IPhoneWpdHelperDevice(
                        DisplayName: result.DeviceDisplayName,
                        Manufacturer: null,
                        Model: null,
                        DeviceIdHash: null,
                        AccessStatus: IPhoneDeviceAccessStatus.Connected.ToString())
                ],
            CandidateCount: result.TotalItems,
            Candidates: [],
            Warnings: result.Warnings ?? [],
            ErrorCode: result.Errors.FirstOrDefault()?.ErrorCode,
            ErrorMessage: result.UserMessage,
            DiagnosticLogPath: null,
            ImportSessionId: result.SessionId,
            UnsupportedCount: result.UnsupportedCount,
            InaccessibleCount: result.InaccessibleCount,
            ErrorCount: result.FailedCount,
            ImportReport: report);
    }

    private static IPhoneWpdHelperDevice ToJsonDevice(IPhoneDeviceView device)
        => new(
            DisplayName: device.DisplayName,
            Manufacturer: device.Manufacturer,
            Model: device.Model,
            DeviceIdHash: ShortId(device.StableDeviceHash),
            AccessStatus: device.AccessStatus.ToString());

    private static IPhoneWpdHelperCandidate ToJsonCandidate(IPhoneMediaCandidate candidate)
        => new(
            CandidateId: candidate.CandidateId,
            Filename: candidate.OriginalFilename,
            Extension: candidate.Extension.StartsWith(".", StringComparison.Ordinal) ? candidate.Extension : $".{candidate.Extension}",
            MediaType: candidate.MediaTypeGuess.ToString(),
            PlanningStatus: candidate.PlanningStatus.ToString(),
            SizeBytes: candidate.FileSize,
            TakenAtUtc: candidate.ModifiedAtUtc ?? candidate.CreatedAtUtc,
            ObjectIdHash: string.IsNullOrWhiteSpace(candidate.SourceObjectId)
                ? null
                : WpdDeviceMatcher.StableHashShort(candidate.SourceObjectId));

    private static string GuessMediaTypeName(string filename)
    {
        var extension = Path.GetExtension(filename).TrimStart('.').ToLowerInvariant();
        return extension switch
        {
            "mov" or "mp4" => MediaType.Video.ToString(),
            "dng" => MediaType.Raw.ToString(),
            _ => MediaType.Photo.ToString()
        };
    }

    private static IPhoneWpdHelperResult IPhoneJsonFailure(
        string status,
        string message,
        string? errorCode = null,
        long elapsedMs = 0)
        => new(
            Ok: false,
            Backend: "WPD",
            Status: status,
            ElapsedMs: elapsedMs,
            DeviceCount: 0,
            Devices: [],
            CandidateCount: 0,
            Candidates: [],
            Warnings: [],
            ErrorCode: errorCode ?? status,
            ErrorMessage: message,
            DiagnosticLogPath: null,
            TerminationReason: status switch
            {
                IPhoneWpdHelperStatuses.TimedOut => IPhoneScanTerminationReasons.TimedOut,
                IPhoneWpdHelperStatuses.Cancelled => IPhoneScanTerminationReasons.Cancelled,
                IPhoneWpdHelperStatuses.Crashed or IPhoneWpdHelperStatuses.FailedExitCode => IPhoneScanTerminationReasons.HelperCrashed,
                IPhoneWpdHelperStatuses.NoDevice => IPhoneScanTerminationReasons.BackendUnavailable,
                _ => IPhoneScanTerminationReasons.UnknownFailure
            });

    private static void WriteJsonResult(IPhoneWpdHelperResult result)
        => Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));

    private static void ObserveBackgroundFault(Task task)
    {
        _ = task.ContinueWith(
            completedTask =>
            {
                _ = completedTask.Exception;
            },
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private static void WriteIPhoneImportResult(IPhoneImportExecutionResult result, bool verbose = false)
    {
        Console.WriteLine($"iPhone import completed: {FormatDate(result.FinishedAtUtc ?? result.StartedAtUtc)}");
        Console.WriteLine($"Import session id: {result.SessionId}");
        Console.WriteLine("Device:");
        Console.WriteLine($"  Name: {result.DeviceDisplayName ?? "-"}");
        Console.WriteLine("Duplicate policy:");
        Console.WriteLine($"  Skip exact duplicates: {result.SkipExactDuplicates}");
        Console.WriteLine("Report:");
        Console.WriteLine($"  Planned: {result.TotalItems}");
        Console.WriteLine($"  Imported: {result.ImportedCount}");
        Console.WriteLine($"  Skipped duplicates: {result.SkippedDuplicates}");
        Console.WriteLine($"  Imported duplicate copies: {result.ImportedDuplicatesCount}");
        Console.WriteLine($"  Failed: {result.FailedCount}");
        Console.WriteLine($"  Possibly in iCloud / unavailable: {result.PossiblyICloudCount}");
        Console.WriteLine($"  Unsupported: {result.UnsupportedCount}");
        Console.WriteLine($"  Inaccessible: {result.InaccessibleCount}");
        Console.WriteLine($"  Device disconnected: {result.DeviceDisconnectedCount}");
        Console.WriteLine($"  Access denied/not trusted: {result.AccessDeniedCount}");
        Console.WriteLine(result.SkipExactDuplicates
            ? $"Exact duplicates skipped: {result.SkippedDuplicates}"
            : $"Exact duplicates allowed: {result.ImportedDuplicatesCount} duplicate files imported as separate assets");

        if (!string.IsNullOrWhiteSpace(result.UserMessage))
        {
            Console.WriteLine($"Message: {result.UserMessage}");
        }

        if (result.Warnings is { Count: > 0 })
        {
            Console.WriteLine("Warnings:");
            foreach (var warning in result.Warnings)
            {
                Console.WriteLine($"  {warning}");
            }
        }

        var recoveryActions = result.ItemResults?
            .SelectMany(item => item.RecoveryActions ?? [])
            .GroupBy(action => action.Code)
            .Select(group => group.First())
            .OrderBy(action => action.Priority)
            .ToArray()
            ?? [];
        if (recoveryActions.Length == 0 && result.TotalItems == 0)
        {
            recoveryActions =
            [
                ..IPhoneImportErrorAdvisor.GetRecoveryActions(IPhoneImportErrorCodes.DeviceNotConnected)
            ];
        }

        if (recoveryActions.Length > 0)
        {
            Console.WriteLine("Recommended actions:");
            foreach (var action in recoveryActions)
            {
                Console.WriteLine($"  - {action.Title}: {action.Message}");
            }
        }

        if (result.Errors.Count > 0)
        {
            Console.WriteLine("Errors:");
            foreach (var importError in result.Errors.Take(10))
            {
                Console.WriteLine($"  {importError.ItemId}: {importError.ErrorCode} - {importError.Message}");
            }
        }

        if (result.ItemResults is { Count: > 0 } itemResults && (verbose || itemResults.Any(item => item.Status != IPhoneImportItemStatus.Imported)))
        {
            Console.WriteLine("Item results:");
            foreach (var item in itemResults.Take(verbose ? 50 : 10))
            {
                Console.WriteLine($"  {item.OriginalFilename} | {item.Status} | {item.ErrorCode ?? "-"} | {item.ErrorMessage ?? "-"}");
            }
        }

        if (result.ItemResults?.Any(item => item.ErrorCode == IPhoneImportErrorCodes.UnsupportedBackend) == true)
        {
            Console.WriteLine("Windows exposed the device, but this backend could not open a readable media stream.");
            Console.WriteLine("No files were copied for unsupported backend items.");
        }

        if (result.PossiblyICloudCount > 0)
        {
            Console.WriteLine("Some originals may not be locally available on the iPhone. On iPhone, check Settings > Photos > Download and Keep Originals.");
        }

        Console.WriteLine("Exact duplicate check uses staged SHA-256.");
        Console.WriteLine("Source iPhone media was not modified.");
    }

    private static async Task<int> PairLivePhotosAsync(string rootPath, string? importSessionId)
    {
        _ = importSessionId;
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var linker = new LivePhotoLinker(writeGate: (write, _) => WithLibraryWriteLockAsync(paths, "CLI Live Photo pairing", write));
        var result = await linker.LinkAsync(paths).ConfigureAwait(false);

        Console.WriteLine("Live Photo pairing completed.");
        Console.WriteLine($"Files read for Apple Live Photo metadata: {result.EvidenceRead}");
        Console.WriteLine($"Matched by Apple content identifier: {result.StrongMatches}");
        Console.WriteLine($"Matched by name, folder and capture time: {result.FallbackMatches}");
        Console.WriteLine($"Created pairs: {result.PairsCompleted}");
        Console.WriteLine($"Updated pairs: {result.PairsDemoted}");
        Console.WriteLine($"Ambiguous (kept separate): {result.Ambiguous}");
        Console.WriteLine($"Videos that are images, now photos: {result.MediaTypesCorrected}");
        Console.WriteLine($"Favorites moved to the photo: {result.FavoritesMoved}; album entries moved: {result.AlbumMembershipsMoved}");
        foreach (var reason in result.AmbiguousReasons.Take(20))
        {
            Console.WriteLine($"  {reason}");
        }

        Console.WriteLine("Originals were only read. No files were copied, moved, renamed, or deleted.");
        return 0;
    }

    private static async Task<int> ListLivePhotosAsync(string rootPath, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 20, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var repository = new LivePhotoRepository(paths);
        var assetRepository = new AssetRepository(paths);
        var rows = await repository.ListAsync(limit).ConfigureAwait(false);

        Console.WriteLine($"Live Photos listed: {rows.Count}");
        foreach (var row in rows)
        {
            var still = string.IsNullOrWhiteSpace(row.StillAssetId)
                ? null
                : await assetRepository.GetByIdAsync(row.StillAssetId).ConfigureAwait(false);
            var motion = string.IsNullOrWhiteSpace(row.MotionAssetId)
                ? null
                : await assetRepository.GetByIdAsync(row.MotionAssetId).ConfigureAwait(false);

            Console.WriteLine(
                $"{row.Id} | {row.Status} | still={row.StillAssetId ?? "-"}:{still?.OriginalFilename ?? "-"} | motion={row.MotionAssetId ?? "-"}:{motion?.OriginalFilename ?? "-"} | method={row.PairingMethod} | confidence={row.PairingConfidenceScore} | warning={row.WarningCode ?? "-"}");
        }

        return 0;
    }

    private static async Task<int> ListJobsAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var repository = new JobRepository(paths);
        var recentJobs = await repository.ListRecentAsync(limit: 100).ConfigureAwait(false);

        await PrintJobCountsAsync(repository).ConfigureAwait(false);
        Console.WriteLine($"Total recent jobs: {recentJobs.Count}");
        Console.WriteLine("Recent jobs:");
        foreach (var job in recentJobs)
        {
            Console.WriteLine($"{job.Id} | {job.JobType} | {job.AssetId ?? "-"} | {job.Status}");
        }

        return 0;
    }

    private static async Task<int> RunJobsAsync(string rootPath, string? limitText)
    {
        var limit = 100;
        if (!string.IsNullOrWhiteSpace(limitText) && (!int.TryParse(limitText, out limit) || limit < 1))
        {
            Console.Error.WriteLine("Job run limit must be a positive integer.");
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var handlers = CreateRunnableJobHandlers(paths);
        var runner = new JobRunner(paths, handlers, skipUnhandledJobs: true);
        var processed = await WithLibraryWriteLockAsync(
                paths,
                "CLI job runner",
                () => runner.RunPendingAsync(limit))
            .ConfigureAwait(false);
        var repository = new JobRepository(paths);

        // Thumbnails are not jobs: they are made by the same thumbnail service the desktop uses.
        var thumbnails = await ThumbnailDrain.RunAsync(paths).ConfigureAwait(false);

        Console.WriteLine($"Jobs processed: {processed}");
        Console.WriteLine($"Thumbnails requested: {thumbnails.Requested}; generated: {thumbnails.Generated}; cache hits: {thumbnails.CacheHits}; unsupported: {thumbnails.Unsupported}; failed: {thumbnails.Failed}; retry later: {thumbnails.RetryLater}");
        await PrintJobCountsAsync(repository).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Drains pending small thumbnails with the same service the desktop app uses. With --all every catalog
    /// item is requested, which shows how many are served from the persistent cache.
    /// </summary>
    private static async Task<int> GenerateThumbnailsAsync(string rootPath, string? limitText, bool verifyAll)
    {
        if (!TryParseLimit(limitText, int.MaxValue, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var store = new ThumbnailStateStore(paths);
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await using var service = new ThumbnailService(paths, options: new ThumbnailServiceOptions { EnableBacklog = false });
        await service.StartAsync().ConfigureAwait(false);
        var requested = 0;
        if (verifyAll)
        {
            var catalogService = new LibraryCatalogService();
            for (var offset = 0; requested < limit; offset += 5000)
            {
                var page = await catalogService.ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 5000, Offset: offset)).ConfigureAwait(false);
                foreach (var batch in page.Select(asset => asset.AssetId).Take(limit - requested).Chunk(500))
                {
                    requested += batch.Length;
                    await Task.WhenAll(batch.Select(id => service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Page))).ConfigureAwait(false);
                }

                if (page.Count < 5000)
                {
                    break;
                }
            }
        }

        while (!verifyAll && requested < limit)
        {
            // Only rows not attempted during this run, so transient failures cannot loop.
            var batch = await store.ListBacklogAsync(Math.Min(500, limit - requested), startedAt, CancellationToken.None, ThumbnailRenderer.CacheVersion).ConfigureAwait(false);
            if (batch.Count == 0)
            {
                break;
            }

            requested += batch.Count;
            await Task.WhenAll(batch.Select(id => service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Page))).ConfigureAwait(false);
        }

        var stats = service.GetStats();
        var counts = await store.CountSmallAsync().ConfigureAwait(false);
        Console.WriteLine($"Thumbnails requested: {requested}");
        Console.WriteLine($"Generated: {stats.Generated}; cache hits: {stats.CacheHits}; unsupported: {stats.Unsupported}; failed: {stats.Failed}; retry later: {stats.Requeued}");
        Console.WriteLine($"Elapsed: {stopwatch.Elapsed.TotalSeconds:0.0} s");
        Console.WriteLine($"Small thumbnail states: ready {counts.Ready}, pending {counts.Pending}, processing {counts.Processing}, unsupported {counts.Unsupported}, failed {counts.Failed}");
        Console.WriteLine($"Thumbnail cache: {Path.Combine(paths.Root, LibraryPaths.ThumbnailCacheRelativePath.Replace('/', Path.DirectorySeparatorChar))}");
        return 0;
    }

    private static async Task<int> ExtractMetadataAsync(string rootPath, string assetId, string? exifToolPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var assetRepository = new AssetRepository(paths);
        var metadataRepository = new AssetMetadataRepository(paths);
        var asset = await assetRepository.GetByIdAsync(assetId).ConfigureAwait(false);
        if (asset is null)
        {
            Console.Error.WriteLine($"Asset was not found: {assetId}");
            return 1;
        }

        var options = new ExifToolOptions(ExecutablePath: exifToolPath);
        var result = await MetadataExtractorFactory.CreateDefault(options).ExtractAsync(paths, asset).ConfigureAwait(false);
        if (!result.Success || result.Metadata is null)
        {
            Console.WriteLine($"Metadata extraction failed: {asset.Id}");
            Console.WriteLine($"Error: {result.ErrorCode ?? "MetadataExtractionFailed"}: {result.ErrorMessage ?? "Metadata extraction failed."}");
            return 1;
        }

        await WithLibraryWriteLockAsync(
                paths,
                "CLI metadata extraction",
                async () =>
                {
                    await metadataRepository.UpsertAsync(result.Metadata).ConfigureAwait(false);
                    await assetRepository.UpdateMetadataFieldsAsync(
                            asset.Id,
                            result.Metadata.TakenAtUtc,
                            result.Metadata.Width,
                            result.Metadata.Height,
                            result.Metadata.DurationMs)
                        .ConfigureAwait(false);
                })
            .ConfigureAwait(false);

        Console.WriteLine($"Metadata extracted: {asset.Id}");
        Console.WriteLine(MetadataExtractorFactory.DescribeAvailability(options));
        Console.WriteLine($"Source: {result.Metadata.MetadataSource}");
        Console.WriteLine($"Confidence: {result.Metadata.MetadataConfidence}");
        Console.WriteLine($"Taken date: {(result.Metadata.TakenAtUtc is null ? "-" : FormatDate(result.Metadata.TakenAtUtc.Value))}");
        Console.WriteLine($"Dimensions: {FormatDimensions(result.Metadata.Width, result.Metadata.Height)}");
        Console.WriteLine($"Camera: {FormatCamera(result.Metadata)}");
        Console.WriteLine($"GPS: {FormatGps(result.Metadata)}");
        return 0;
    }

    private static async Task<int> ListMetadataAsync(string rootPath, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 100, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var rows = await new AssetMetadataRepository(paths).ListRecentAsync(limit).ConfigureAwait(false);

        Console.WriteLine($"Total metadata rows: {rows.Count}");
        foreach (var row in rows)
        {
            Console.WriteLine(
                $"{row.AssetId} | {row.MetadataSource} | {row.MetadataConfidence} | taken={(row.TakenAtUtc is null ? "-" : FormatDate(row.TakenAtUtc.Value))} | dimensions={FormatDimensions(row.Width, row.Height)} | camera={FormatCamera(row)} | gps={(row.GpsLat is null || row.GpsLon is null ? "-" : "present")}");
        }

        return 0;
    }

    private static async Task<int> AssetDetailsAsync(string rootPath, string assetId)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var details = await new LibraryCatalogService().GetAssetDetailsAsync(paths, assetId).ConfigureAwait(false);
        if (details is null)
        {
            Console.Error.WriteLine($"Asset details were not found: {assetId}");
            return 1;
        }

        Console.WriteLine($"Asset id: {details.AssetId}");
        Console.WriteLine($"Original filename: {details.OriginalFilename}");
        Console.WriteLine($"Media type: {details.MediaType}");
        Console.WriteLine($"File size: {FormatFileSize(details.FileSize)}");
        Console.WriteLine($"Imported date: {FormatDate(details.ImportedAtUtc)}");
        Console.WriteLine($"Taken date: {FormatOptionalDate(details.TakenAtUtc)}");
        Console.WriteLine($"Modified date: {FormatOptionalDate(details.ModifiedAtUtc)}");
        Console.WriteLine($"Dimensions: {FormatDimensions(details.Width, details.Height)}");
        Console.WriteLine($"Duration: {FormatDuration(details.DurationMs)}");
        Console.WriteLine($"Camera: {FormatCamera(details.CameraMake, details.CameraModel)}");
        Console.WriteLine($"Lens: {details.LensModel ?? "-"}");
        Console.WriteLine($"GPS: {FormatGps(details.GpsLat, details.GpsLon)}");
        Console.WriteLine($"Orientation: {details.Orientation ?? "-"}");
        Console.WriteLine($"Format: {details.Format ?? "-"}");
        Console.WriteLine($"SHA256: {details.Sha256 ?? "-"}");
        Console.WriteLine($"Small thumbnail: {details.SmallThumbnailStatus}:{details.SmallThumbnailPath ?? "-"}");
        Console.WriteLine($"Medium thumbnail: {details.MediumThumbnailStatus}:{details.MediumThumbnailPath ?? "-"}");
        Console.WriteLine($"Metadata: {FormatMetadataStatus(details.MetadataSource, details.MetadataConfidence)}");
        Console.WriteLine($"Import session: {details.ImportSessionId ?? "-"}");
        Console.WriteLine($"Import source: {details.ImportSessionSource ?? "-"}");
        Console.WriteLine($"Library path: {details.RelativeLibraryPath}");
        Console.WriteLine($"Sidecar path: {details.SidecarPath ?? "-"}");
        Console.WriteLine($"Live Photo: {(details.IsLivePhoto ? details.LivePhotoStatus?.ToString() ?? "Yes" : "-")}");
        if (details.IsLivePhoto)
        {
            Console.WriteLine($"Live Photo id: {details.LivePhotoId ?? "-"}");
            Console.WriteLine($"Live Photo method: {details.LivePhotoPairingMethod?.ToString() ?? "-"}");
            Console.WriteLine($"Live Photo confidence: {details.LivePhotoConfidenceScore?.ToString() ?? "-"}");
            Console.WriteLine($"Live still asset: {details.LivePhotoStillAssetId ?? "-"}");
            Console.WriteLine($"Live motion asset: {details.LivePhotoMotionAssetId ?? "-"}");
        }
        return 0;
    }

    private static async Task<int> LocateImportedSourceFilesAsync(string rootPath, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            Console.Error.WriteLine("Usage: PearlPhotos.App --locate-imported-source-files <library-path> <filename-or-pattern>");
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var catalog = new LibraryCatalogService();
        var assets = await catalog.ListAssetsAsync(
                paths,
                new LibraryCatalogQuery(
                    IncludeDeleted: true,
                    IncludeHidden: true,
                    SearchText: pattern,
                    Limit: 200))
            .ConfigureAwait(false);
        var matches = assets
            .Where(asset => MatchesLocatePattern(asset.OriginalFilename, pattern)
                || MatchesLocatePattern(asset.LibraryFilename, pattern))
            .ToArray();

        Console.WriteLine($"Locate imported source files: {matches.Length} match(es)");
        Console.WriteLine("This command is read-only. It does not copy, move, delete, or overwrite files.");
        foreach (var asset in matches)
        {
            var details = await catalog.GetAssetDetailsAsync(paths, asset.AssetId).ConfigureAwait(false);
            if (details is null)
            {
                continue;
            }

            Console.WriteLine($"Asset: {details.AssetId}");
            Console.WriteLine($"  Original filename: {details.OriginalFilename}");
            Console.WriteLine($"  Imported at: {FormatDate(details.ImportedAtUtc)}");
            Console.WriteLine($"  Import session: {details.ImportSessionId ?? "-"}");
            Console.WriteLine($"  SHA256: {ShortId(details.Sha256)}");
            Console.WriteLine($"  Library original: {details.AbsoluteLibraryPath ?? "-"}");
            Console.WriteLine($"  Relative path: {details.RelativeLibraryPath}");
        }

        if (matches.Length == 0)
        {
            Console.WriteLine("No imported library copies matched that filename or pattern.");
        }

        return 0;
    }

    private static bool MatchesLocatePattern(string value, string pattern)
    {
        if (pattern.Contains('*') || pattern.Contains('?'))
        {
            var regexPattern = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
                .Replace("\\*", ".*", StringComparison.Ordinal)
                .Replace("\\?", ".", StringComparison.Ordinal) + "$";
            return System.Text.RegularExpressions.Regex.IsMatch(value, regexPattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        return value.Contains(pattern, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<int> ViewerCheckAsync(string rootPath, string assetId)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var service = new LibraryCatalogService();
        var viewerAsset = await service.GetViewerAssetAsync(paths, assetId).ConfigureAwait(false);
        if (viewerAsset is null)
        {
            Console.Error.WriteLine($"Viewer asset was not found: {assetId}");
            return 1;
        }

        var navigation = await service.GetNavigationContextAsync(
                paths,
                new LibraryCatalogQuery(Limit: 5000),
                viewerAsset.AssetId)
            .ConfigureAwait(false);

        Console.WriteLine($"Viewer asset: {viewerAsset.AssetId}");
        Console.WriteLine($"Original filename: {viewerAsset.OriginalFilename}");
        Console.WriteLine($"Mode: {viewerAsset.ViewerMode}");
        Console.WriteLine($"Media type: {viewerAsset.MediaType}");
        var originalExists = !string.IsNullOrWhiteSpace(viewerAsset.AbsoluteLibraryPath) && File.Exists(viewerAsset.AbsoluteLibraryPath);
        Console.WriteLine($"Original exists: {originalExists}");
        Console.WriteLine($"Missing original: {viewerAsset.MissingOriginal}");
        Console.WriteLine($"Absolute path: {viewerAsset.AbsoluteLibraryPath ?? "-"}");
        Console.WriteLine($"Thumbnail fallback exists: {(!string.IsNullOrWhiteSpace(viewerAsset.MediumThumbnailPath) || !string.IsNullOrWhiteSpace(viewerAsset.SmallThumbnailPath))}");
        Console.WriteLine($"Medium thumbnail: {viewerAsset.MediumThumbnailPath ?? "-"}");
        Console.WriteLine($"Small thumbnail: {viewerAsset.SmallThumbnailPath ?? "-"}");
        Console.WriteLine($"Dimensions: {FormatDimensions(viewerAsset.Width, viewerAsset.Height)}");
        Console.WriteLine($"Duration: {FormatDuration(viewerAsset.DurationMs)}");
        Console.WriteLine($"Live Photo: {(viewerAsset.IsLivePhoto ? viewerAsset.LivePhotoStatus?.ToString() ?? "Yes" : "-")}");
        Console.WriteLine($"Live Photo id: {viewerAsset.LivePhotoId ?? "-"}");
        Console.WriteLine($"Live still asset: {viewerAsset.LivePhotoStillAssetId ?? "-"}");
        Console.WriteLine($"Live motion asset: {viewerAsset.LivePhotoMotionAssetId ?? "-"}");
        Console.WriteLine($"Unsupported reason: {viewerAsset.UnsupportedReason ?? "-"}");
        Console.WriteLine($"Navigation: {navigation.CurrentIndex}/{navigation.TotalCount} previous={navigation.PreviousAssetId ?? "-"} next={navigation.NextAssetId ?? "-"}");
        return 0;
    }

    private static async Task<int> SearchAssetsAsync(string rootPath, string searchText, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 100, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var query = new LibraryCatalogQuery(SearchText: searchText, Limit: limit);
        var assets = await new LibraryCatalogService().ListAssetsAsync(paths, query).ConfigureAwait(false);

        Console.WriteLine($"Search query: {searchText}");
        Console.WriteLine($"Matched assets: {assets.Count}");
        PrintCatalogAssets(assets);
        return 0;
    }

    private static async Task<int> FilterAssetsAsync(string rootPath, LibraryCatalogQuery query)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var assets = await new LibraryCatalogService().ListAssetsAsync(paths, query).ConfigureAwait(false);

        Console.WriteLine($"Filtered assets: {assets.Count}");
        Console.WriteLine($"Filters: {FormatCatalogQuery(query)}");
        PrintCatalogAssets(assets);
        return 0;
    }

    private static async Task<int> SetFavoriteAsync(string rootPath, string assetId, bool isFavorite)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var repository = new AssetRepository(paths);
        var asset = await repository.GetByIdAsync(assetId).ConfigureAwait(false);
        if (asset is null)
        {
            Console.Error.WriteLine($"Asset was not found: {assetId}");
            return 1;
        }

        await WithLibraryWriteLockAsync(
                paths,
                "CLI favorite update",
                async () =>
                {
                    await repository.SetFavoriteAsync(assetId, isFavorite).ConfigureAwait(false);
                    await new DiagnosticEventRepository(paths).AddAsync(new DiagnosticEvent(
                            Id: Guid.NewGuid().ToString("n"),
                            Severity: DiagnosticSeverity.Info,
                            Module: DiagnosticModules.Library,
                            EventCode: DiagnosticEventCodes.FavoriteChanged,
                            Message: isFavorite ? "Asset marked as favorite." : "Asset removed from favorites.",
                            CreatedAtUtc: DateTimeOffset.UtcNow,
                            AssetId: assetId))
                        .ConfigureAwait(false);
                })
            .ConfigureAwait(false);

        Console.WriteLine(isFavorite ? $"Favorite set: {assetId}" : $"Favorite cleared: {assetId}");
        return 0;
    }

    private static async Task<int> ListFavoritesAsync(string rootPath, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 100, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var assets = await new LibraryCatalogService()
            .ListAssetsAsync(paths, new LibraryCatalogQuery(IsFavorite: true, Limit: limit))
            .ConfigureAwait(false);

        Console.WriteLine($"Favorite assets: {assets.Count}");
        PrintCatalogAssets(assets);
        return 0;
    }

    private static bool TryParseFilterAssetsOptions(
        IReadOnlyList<string> args,
        out LibraryCatalogQuery query,
        out string error)
    {
        MediaType? mediaType = null;
        var isLivePhoto = (bool?)null;
        DateTimeOffset? dateFromUtc = null;
        DateTimeOffset? dateToUtc = null;
        string? importSessionId = null;
        string? camera = null;
        var hasGps = (bool?)null;
        var isFavorite = (bool?)null;
        var sortMode = LibraryCatalogSortMode.NewestFirst;
        var limit = 100;

        for (var index = 0; index < args.Count; index++)
        {
            var flag = args[index];
            if (string.Equals(flag, "--media", StringComparison.Ordinal))
            {
                if (!TryReadValue(args, ref index, flag, out var value, out error)
                    || !TryParseMediaFilter(value, out mediaType, out isLivePhoto))
                {
                    error = string.IsNullOrWhiteSpace(error) ? $"Unsupported media filter: {value}" : error;
                    query = new LibraryCatalogQuery();
                    return false;
                }

                continue;
            }

            if (string.Equals(flag, "--favorite", StringComparison.Ordinal))
            {
                isFavorite = true;
                continue;
            }

            if (string.Equals(flag, "--has-gps", StringComparison.Ordinal))
            {
                hasGps = true;
                continue;
            }

            if (string.Equals(flag, "--camera", StringComparison.Ordinal))
            {
                if (!TryReadValue(args, ref index, flag, out camera, out error))
                {
                    query = new LibraryCatalogQuery();
                    return false;
                }

                continue;
            }

            if (string.Equals(flag, "--date-from", StringComparison.Ordinal))
            {
                if (!TryReadValue(args, ref index, flag, out var value, out error)
                    || !TryParseCliDate(value, endOfDay: false, out dateFromUtc))
                {
                    error = string.IsNullOrWhiteSpace(error) ? $"Invalid --date-from value: {value}" : error;
                    query = new LibraryCatalogQuery();
                    return false;
                }

                continue;
            }

            if (string.Equals(flag, "--date-to", StringComparison.Ordinal))
            {
                if (!TryReadValue(args, ref index, flag, out var value, out error)
                    || !TryParseCliDate(value, endOfDay: true, out dateToUtc))
                {
                    error = string.IsNullOrWhiteSpace(error) ? $"Invalid --date-to value: {value}" : error;
                    query = new LibraryCatalogQuery();
                    return false;
                }

                continue;
            }

            if (string.Equals(flag, "--import-session", StringComparison.Ordinal))
            {
                if (!TryReadValue(args, ref index, flag, out importSessionId, out error))
                {
                    query = new LibraryCatalogQuery();
                    return false;
                }

                continue;
            }

            if (string.Equals(flag, "--sort", StringComparison.Ordinal))
            {
                if (!TryReadValue(args, ref index, flag, out var value, out error)
                    || !TryParseCatalogSort(value, out sortMode))
                {
                    error = string.IsNullOrWhiteSpace(error) ? $"Unsupported sort mode: {value}" : error;
                    query = new LibraryCatalogQuery();
                    return false;
                }

                continue;
            }

            if (string.Equals(flag, "--limit", StringComparison.Ordinal))
            {
                if (!TryReadValue(args, ref index, flag, out var value, out error)
                    || !int.TryParse(value, out limit)
                    || limit <= 0)
                {
                    error = string.IsNullOrWhiteSpace(error) ? "--limit requires a positive integer." : error;
                    query = new LibraryCatalogQuery();
                    return false;
                }

                continue;
            }

            error = $"Unknown filter option: {flag}";
            query = new LibraryCatalogQuery();
            return false;
        }

        if (dateFromUtc is not null && dateToUtc is not null && dateFromUtc > dateToUtc)
        {
            error = "--date-from must be on or before --date-to.";
            query = new LibraryCatalogQuery();
            return false;
        }

        query = new LibraryCatalogQuery(
            MediaType: mediaType,
            ImportSessionId: string.IsNullOrWhiteSpace(importSessionId) ? null : importSessionId,
            Limit: limit,
            DateFromUtc: dateFromUtc,
            DateToUtc: dateToUtc,
            CameraMake: string.IsNullOrWhiteSpace(camera) ? null : camera,
            HasGps: hasGps,
            IsFavorite: isFavorite,
            IsLivePhoto: isLivePhoto,
            SortMode: sortMode);
        error = "";
        return true;
    }

    private static bool TryReadValue(
        IReadOnlyList<string> args,
        ref int index,
        string flag,
        out string value,
        out string error)
    {
        if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
        {
            value = "";
            error = $"{flag} requires a value.";
            return false;
        }

        value = args[++index];
        error = "";
        return true;
    }

    private static bool TryParseMediaFilter(string value, out MediaType? mediaType, out bool? isLivePhoto)
    {
        mediaType = null;
        isLivePhoto = null;
        if (string.Equals(value, "photo", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "photos", StringComparison.OrdinalIgnoreCase))
        {
            mediaType = MediaType.Photo;
            return true;
        }

        if (string.Equals(value, "video", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "videos", StringComparison.OrdinalIgnoreCase))
        {
            mediaType = MediaType.Video;
            return true;
        }

        if (string.Equals(value, "raw", StringComparison.OrdinalIgnoreCase))
        {
            mediaType = MediaType.Raw;
            return true;
        }

        if (string.Equals(value, "live", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "livephoto", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "live-photo", StringComparison.OrdinalIgnoreCase))
        {
            isLivePhoto = true;
            return true;
        }

        return false;
    }

    private static bool TryParseCatalogSort(string value, out LibraryCatalogSortMode sortMode)
    {
        if (string.Equals(value, "newest", StringComparison.OrdinalIgnoreCase))
        {
            sortMode = LibraryCatalogSortMode.NewestFirst;
            return true;
        }

        if (string.Equals(value, "oldest", StringComparison.OrdinalIgnoreCase))
        {
            sortMode = LibraryCatalogSortMode.OldestFirst;
            return true;
        }

        if (string.Equals(value, "imported", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "recently-imported", StringComparison.OrdinalIgnoreCase))
        {
            sortMode = LibraryCatalogSortMode.ImportedNewestFirst;
            return true;
        }

        if (string.Equals(value, "filename", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "filename-az", StringComparison.OrdinalIgnoreCase))
        {
            sortMode = LibraryCatalogSortMode.FilenameAscending;
            return true;
        }

        sortMode = LibraryCatalogSortMode.NewestFirst;
        return false;
    }

    private static bool TryParseCliDate(string value, bool endOfDay, out DateTimeOffset? date)
    {
        date = null;
        if (!DateOnly.TryParseExact(
                value,
                "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,
                out var parsed))
        {
            return false;
        }

        var time = endOfDay
            ? new TimeOnly(23, 59, 59, 999)
            : TimeOnly.MinValue;
        date = new DateTimeOffset(parsed.ToDateTime(time), TimeSpan.Zero);
        return true;
    }

    private static void PrintCatalogAssets(IReadOnlyList<LibraryAssetView> assets)
    {
        foreach (var asset in assets)
        {
            var camera = FormatCamera(asset.CameraMake, asset.CameraModel);
            Console.WriteLine(
                $"{asset.AssetId} | {asset.MediaType} | {asset.OriginalFilename} | date={FormatDate(asset.DisplayDateUtc)} | camera={camera} | favorite={asset.IsFavorite} | live={asset.IsLivePhoto} | gps={(asset.GpsLat is null || asset.GpsLon is null ? "False" : "True")} | small={asset.SmallThumbnailStatus}:{asset.SmallThumbnailPath ?? "-"} | medium={asset.MediumThumbnailStatus}:{asset.MediumThumbnailPath ?? "-"}");
        }
    }

    private static string FormatCatalogQuery(LibraryCatalogQuery query)
    {
        var parts = new List<string>
        {
            $"media={query.MediaType?.ToString() ?? "any"}",
            $"date_from={FormatOptionalDate(query.DateFromUtc)}",
            $"date_to={FormatOptionalDate(query.DateToUtc)}",
            $"imported_from={FormatOptionalDate(query.ImportedFromUtc)}",
            $"imported_to={FormatOptionalDate(query.ImportedToUtc)}",
            $"camera={query.CameraMake ?? "-"}",
            $"camera_model={query.CameraModel ?? "-"}",
            $"gps={query.HasGps?.ToString() ?? "-"}",
            $"favorite={query.IsFavorite?.ToString() ?? "-"}",
            $"live={query.IsLivePhoto?.ToString() ?? "-"}",
            $"import_session={query.ImportSessionId ?? "-"}",
            $"sort={query.SortMode}",
            $"limit={query.Limit}"
        };
        return string.Join(", ", parts);
    }

    private static async Task<int> MoveToTrashAsync(string rootPath, string assetId, string? reason)
    {
        try
        {
            var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
            await WithLibraryWriteLockAsync(
                    paths,
                    "CLI move to trash",
                    () => new TrashService().MoveToTrashAsync(paths, assetId, reason))
                .ConfigureAwait(false);
            Console.WriteLine($"Moved to trash: {assetId}");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> RestoreFromTrashAsync(string rootPath, string assetId)
    {
        try
        {
            var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
            await WithLibraryWriteLockAsync(
                    paths,
                    "CLI restore from trash",
                    () => new TrashService().RestoreAsync(paths, assetId))
                .ConfigureAwait(false);
            Console.WriteLine($"Restored from trash: {assetId}");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> ListTrashAsync(string rootPath, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 200, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var rows = await new TrashService().ListTrashAsync(paths, limit).ConfigureAwait(false);

        Console.WriteLine($"Trash items: {rows.Count}");
        foreach (var row in rows)
        {
            Console.WriteLine(
                $"{row.AssetId} | {row.MediaType} | {row.OriginalFilename} | deleted={FormatDate(row.DeletedAtUtc)} | reason={row.Reason ?? "-"} | path={row.RelativeLibraryPath} | small={row.SmallThumbnailStatus}:{row.SmallThumbnailPath ?? "-"} | medium={row.MediumThumbnailStatus}:{row.MediumThumbnailPath ?? "-"}");
        }

        return 0;
    }

    private static async Task<int> DeletePermanentlyAsync(string rootPath, string assetId, string? confirmation)
    {
        if (!string.Equals(confirmation, "--confirm", StringComparison.Ordinal))
        {
            try
            {
                var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
            await WithLibraryWriteLockAsync(
                    paths,
                    "CLI permanent delete refusal",
                    () => new TrashService().PermanentlyDeleteAsync(paths, assetId, confirmPermanentDelete: false))
                .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The command still refuses the destructive action; diagnostics are best-effort.
            }

            Console.Error.WriteLine("Permanent delete requires explicit --confirm.");
            return 2;
        }

        try
        {
            var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
            await WithLibraryWriteLockAsync(
                    paths,
                    "CLI permanent delete",
                    () => new TrashService().PermanentlyDeleteAsync(paths, assetId, confirmPermanentDelete: true))
                .ConfigureAwait(false);
            Console.WriteLine($"Permanently deleted: {assetId}");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> DiagnosticsSummaryAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var summary = await new DiagnosticService().GetSummaryAsync(paths).ConfigureAwait(false);

        Console.WriteLine($"Library path: {summary.LibraryPath}");
        Console.WriteLine($"Total assets: {summary.AssetCount}");
        Console.WriteLine($"Total diagnostic events: {summary.TotalEvents}");
        Console.WriteLine($"Info count: {summary.InfoCount}");
        Console.WriteLine($"Warning count: {summary.WarningCount}");
        Console.WriteLine($"Error count: {summary.ErrorCount}");
        Console.WriteLine($"Pending jobs: {summary.PendingJobsCount}");
        Console.WriteLine($"Failed jobs: {summary.FailedJobsCount}");
        Console.WriteLine($"Failed thumbnails: {summary.FailedThumbnailCount}");
        Console.WriteLine($"Thumbnails pending: {summary.PendingThumbnailCount}");
        Console.WriteLine($"Metadata pending: {summary.MetadataPendingCount}");
        Console.WriteLine($"Last error: {FormatOptionalDate(summary.LastErrorAtUtc)}");
        Console.WriteLine($"Last import session: {summary.LastImportSessionId ?? "-"}");
        return 0;
    }

    private static async Task<int> PerformanceSummaryAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var summary = await new DiagnosticService().GetPerformanceSummaryAsync(paths).ConfigureAwait(false);

        Console.WriteLine($"Library path: {paths.Root}");
        Console.WriteLine($"Asset count: {summary.LibraryAssetCount}");
        Console.WriteLine($"Database size: {FormatFileSize(summary.DatabaseSizeBytes)}");
        Console.WriteLine($"Thumbnail cache size: {FormatFileSize(summary.ThumbnailCacheSizeBytes)}");
        Console.WriteLine($"Pending jobs: {summary.PendingJobsCount}");
        Console.WriteLine($"Failed jobs: {summary.FailedJobsCount}");
        Console.WriteLine($"Slow operations: {summary.SlowOperationCount}");
        Console.WriteLine($"Last catalog query ms: {FormatNullableNumber(summary.LastCatalogQueryMs)}");
        Console.WriteLine($"Last search query ms: {FormatNullableNumber(summary.LastSearchQueryMs)}");
        Console.WriteLine($"Average thumbnail job ms: {FormatNullableNumber(summary.AverageThumbnailJobMs)}");
        Console.WriteLine($"Last import scan ms: {FormatNullableNumber(summary.LastImportScanMs)}");
        Console.WriteLine("Performance diagnostics are local-only and are not uploaded.");
        return 0;
    }

    /// <summary>
    /// --create-synthetic-library &lt;path&gt; &lt;count&gt; [--realistic] [--album-size N] [--album-spread]: the album options
    /// size the realistic library's album (a large album for performance checks) and spread it over the library.
    /// </summary>
    private static async Task<int> CreateSyntheticLibraryAsync(string rootPath, string assetCountText, string[] flags)
    {
        if (!int.TryParse(assetCountText, out var assetCount) || assetCount < 0)
        {
            Console.Error.WriteLine("Synthetic asset count must be a non-negative integer.");
            return 2;
        }

        var realistic = flags.Contains("--realistic", StringComparer.Ordinal);
        var options = realistic ? SyntheticLibraryOptions.Realistic : null;
        var albumSizeIndex = Array.IndexOf(flags, "--album-size");
        if (albumSizeIndex >= 0)
        {
            if (albumSizeIndex + 1 >= flags.Length || !int.TryParse(flags[albumSizeIndex + 1], out var albumSize) || albumSize < 0)
            {
                Console.Error.WriteLine("--album-size needs a non-negative number.");
                return 2;
            }

            options = (options ?? new SyntheticLibraryOptions()) with { AlbumSize = albumSize };
        }

        if (flags.Contains("--album-spread", StringComparer.Ordinal))
        {
            options = (options ?? new SyntheticLibraryOptions()) with { AlbumSpread = true };
        }

        try
        {
            var result = await WithLibraryWriteLockAsync(
                    LibraryPaths.FromRoot(rootPath),
                    "CLI synthetic library creation",
                    () => new SyntheticLibraryBuilder().CreateAsync(rootPath, assetCount, options: options))
                .ConfigureAwait(false);
            if (realistic)
            {
                Console.WriteLine($"Synthetic thumbnail files written: {CatalogBenchmark.WriteSyntheticThumbnails(LibraryPaths.FromRoot(rootPath))}");
            }

            Console.WriteLine($"Synthetic library created: {result.LibraryPath}");
            Console.WriteLine($"Assets inserted: {result.AssetCount}");
            Console.WriteLine($"Thumbnail rows inserted: {result.ThumbnailRows}");
            Console.WriteLine($"Elapsed ms: {result.ElapsedMs}");
            Console.WriteLine("No real media files were created. This command is for local development and performance checks.");
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> RetryFailedJobsAsync(string rootPath, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 100, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var repository = new JobRepository(paths);
        var retried = await WithLibraryWriteLockAsync(
                paths,
                "CLI retry failed jobs",
                () => repository.RetryFailedAsync(limit))
            .ConfigureAwait(false);

        await new DiagnosticEventRepository(paths).AddAsync(new DiagnosticEvent(
                Id: AssetId.New().Value,
                Severity: DiagnosticSeverity.Info,
                Module: DiagnosticModules.Jobs,
                EventCode: DiagnosticEventCodes.FailedJobsRetried,
                Message: $"Retryable failed jobs requeued: {retried}.",
                CreatedAtUtc: DateTimeOffset.UtcNow))
            .ConfigureAwait(false);

        Console.WriteLine($"Failed jobs retried: {retried}");
        await PrintJobCountsAsync(repository).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> ListDiagnosticsAsync(string rootPath, string? limitText, bool errorsOnly)
    {
        if (!TryParseLimit(limitText, defaultLimit: 200, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var service = new DiagnosticService();
        var events = errorsOnly
            ? await service.ListErrorsAsync(paths, limit).ConfigureAwait(false)
            : await service.ListRecentAsync(paths, limit).ConfigureAwait(false);

        Console.WriteLine(errorsOnly ? $"Diagnostic errors: {events.Count}" : $"Diagnostic events: {events.Count}");
        foreach (var diagnosticEvent in events)
        {
            Console.WriteLine(
                $"{FormatDate(diagnosticEvent.CreatedAtUtc)} | {diagnosticEvent.Severity} | {diagnosticEvent.Module} | {diagnosticEvent.EventCode} | {diagnosticEvent.Message} | asset={ShortId(diagnosticEvent.AssetId)}");
        }

        return 0;
    }

    private static async Task<int> ExportDiagnosticsAsync(string rootPath, string? includePathsFlag)
    {
        if (!string.IsNullOrWhiteSpace(includePathsFlag)
            && !string.Equals(includePathsFlag, "--include-paths", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Usage: PearlPhotos.App --export-diagnostics <library-path> [--include-paths]");
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var reportPath = await new DiagnosticService()
            .ExportReportAsync(paths, new DiagnosticExportOptions(IncludeFilePaths: includePathsFlag is not null))
            .ConfigureAwait(false);
        Console.WriteLine($"Diagnostic report exported: {reportPath}");
        return 0;
    }

    private static async Task<int> BackupDatabaseAsync(string rootPath)
    {
        try
        {
            var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
            var backupService = new LibraryBackupService();
            var backup = await WithLibraryWriteLockAsync(
                    paths,
                    "CLI database backup",
                    () => backupService.BackupDatabaseAsync(paths))
                .ConfigureAwait(false);
            var status = await backupService.GetBackupStatusAsync(paths).ConfigureAwait(false);

            Console.WriteLine($"Database backup created: {backup.BackupFilePath}");
            Console.WriteLine($"Backup size: {FormatFileSize(backup.SizeBytes)}");
            Console.WriteLine($"Last backup at UTC: {FormatOptionalDate(status.LastBackupAtUtc)}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    /// <summary>Every catalog backup of the library, newest first (read only: the catalog is not opened).</summary>
    private static Task<int> ListBackupsAsync(string rootPath)
    {
        var paths = LibraryPaths.FromRoot(rootPath);
        if (!Directory.Exists(paths.Root))
        {
            throw new DirectoryNotFoundException($"Library folder was not found: {paths.Root}");
        }

        var backups = new CatalogBackupService().List(paths);
        Console.WriteLine($"Database backups: {backups.Count}");
        foreach (var backup in backups)
        {
            var local = backup.CreatedAtUtc.ToLocalTime();
            Console.WriteLine($"{backup.FileName} | {local.ToString("d MMMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture)} (local) | {CatalogBackupRetention.Label(backup.Kind)} | {FormatFileSize(backup.SizeBytes)}");
        }

        return Task.FromResult(0);
    }

    private static async Task<int> BackupStatusAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var status = await new LibraryBackupService().GetBackupStatusAsync(paths).ConfigureAwait(false);

        Console.WriteLine($"Last backup: {FormatOptionalDate(status.LastBackupAtUtc)}");
        Console.WriteLine($"Days since backup: {(status.DaysSinceLastBackup is null ? "-" : status.DaysSinceLastBackup.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        Console.WriteLine($"Backup recommended: {status.BackupRecommended}");
        Console.WriteLine($"Backup count: {status.BackupCount}");
        Console.WriteLine($"Recommendation: {status.RecommendationMessage}");
        return 0;
    }

    private static async Task<int> ExportManifestAsync(string rootPath, string? outputPath)
    {
        try
        {
            var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
            var exportPath = await WithLibraryWriteLockAsync(
                    paths,
                    "CLI manifest export",
                    () => new LibraryBackupService().ExportManifestAsync(paths, outputPath))
                .ConfigureAwait(false);
            Console.WriteLine($"Manifest exported: {exportPath}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> LibraryPathsAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);

        Console.WriteLine($"Root: {paths.Root}");
        Console.WriteLine($"Originals: {paths.Originals}");
        Console.WriteLine($"Database: {paths.Database}");
        Console.WriteLine($"Database backups: {paths.DatabaseBackups}");
        Console.WriteLine($"Cache: {paths.Cache}");
        Console.WriteLine($"Thumbnails: {paths.ThumbnailCache}");
        Console.WriteLine($"Sidecars: {paths.Sidecars}");
        Console.WriteLine($"Logs: {paths.Logs}");
        Console.WriteLine($"Trash: {paths.Trash}");
        Console.WriteLine($"Manifest: {paths.ManifestFile}");
        return 0;
    }

    private static async Task<int> ListThumbnailsAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var repository = new ThumbnailRepository(paths);
        var rows = await repository.ListAllAsync(limit: 100).ConfigureAwait(false);

        Console.WriteLine($"Total thumbnail rows: {rows.Count}");
        Console.WriteLine("Thumbnail rows:");
        foreach (var row in rows)
        {
            Console.WriteLine(
                $"{row.AssetId} | {row.SmallStatus} | {row.SmallPath ?? "-"} | {row.MediumStatus} | {row.MediumPath ?? "-"}");
        }

        return 0;
    }

    private static async Task<int> LibrarySummaryAsync(string rootPath)
    {
        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var summary = await new LibraryCatalogService().GetSummaryAsync(paths).ConfigureAwait(false);

        Console.WriteLine($"Total assets: {summary.TotalAssets}");
        Console.WriteLine($"Photos count: {summary.PhotosCount}");
        Console.WriteLine($"Videos count: {summary.VideosCount}");
        Console.WriteLine($"Raw count: {summary.RawCount}");
        Console.WriteLine($"Deleted count: {summary.DeletedCount}");
        Console.WriteLine($"Hidden count: {summary.HiddenCount}");
        Console.WriteLine($"Completed small thumbnails count: {summary.CompletedSmallThumbnailsCount}");
        Console.WriteLine($"Completed medium thumbnails count: {summary.CompletedMediumThumbnailsCount}");
        Console.WriteLine($"Recent import sessions count: {summary.RecentImportSessionsCount}");
        return 0;
    }

    private static async Task<int> ListAssetsAsync(string rootPath, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 100, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var assets = await new LibraryCatalogService()
            .ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: limit))
            .ConfigureAwait(false);

        Console.WriteLine($"Total listed assets: {assets.Count}");
        foreach (var asset in assets)
        {
            Console.WriteLine(
                $"{asset.AssetId} | {asset.MediaType} | {asset.OriginalFilename} | {FormatDate(asset.DisplayDateUtc)} | small={asset.SmallThumbnailStatus}:{asset.SmallThumbnailPath ?? "-"} | medium={asset.MediumThumbnailStatus}:{asset.MediumThumbnailPath ?? "-"}");
        }

        return 0;
    }

    private static async Task<int> TimelineAsync(string rootPath, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 100, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var groups = await new LibraryCatalogService()
            .GetTimelineAsync(paths, new LibraryCatalogQuery(Limit: limit))
            .ConfigureAwait(false);

        Console.WriteLine($"Timeline groups: {groups.Count}");
        foreach (var group in groups)
        {
            var filenames = string.Join(", ", group.Items.Take(3).Select(asset => asset.OriginalFilename));
            Console.WriteLine($"{group.DisplayLabel} | count={group.Items.Count} | {filenames}");
        }

        return 0;
    }

    private static async Task<int> RecentImportsAsync(string rootPath, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 20, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var sessions = await new LibraryCatalogService().ListRecentImportsAsync(paths, limit).ConfigureAwait(false);

        Console.WriteLine($"Recent import sessions: {sessions.Count}");
        foreach (var session in sessions)
        {
            Console.WriteLine(
                $"{session.SessionId} | {session.SourceType} | {session.SourceName ?? "-"} | started={FormatDate(session.StartedAtUtc)} | finished={(session.FinishedAtUtc is null ? "-" : FormatDate(session.FinishedAtUtc.Value))} | imported={session.ImportedCount} | skipped={session.SkippedDuplicates} | errors={session.ErrorCount}");
        }

        return 0;
    }

    private static async Task<int> ListImportAssetsAsync(string rootPath, string sessionId, string? limitText)
    {
        if (!TryParseLimit(limitText, defaultLimit: 200, out var limit))
        {
            return 2;
        }

        var paths = await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var assets = await new LibraryCatalogService()
            .ListAssetsByImportSessionAsync(paths, sessionId, limit)
            .ConfigureAwait(false);

        Console.WriteLine($"Import session assets: {assets.Count}");
        foreach (var asset in assets)
        {
            Console.WriteLine(
                $"{asset.AssetId} | {asset.MediaType} | {asset.OriginalFilename} | {FormatDate(asset.DisplayDateUtc)} | small={asset.SmallThumbnailStatus}:{asset.SmallThumbnailPath ?? "-"} | medium={asset.MediumThumbnailStatus}:{asset.MediumThumbnailPath ?? "-"}");
        }

        return 0;
    }

    private static void WriteValidationErrors(PearlPhotos.Core.LibraryValidationResult validation)
    {
        foreach (var error in validation.Errors)
        {
            Console.Error.WriteLine(error);
        }

        foreach (var warning in validation.Warnings)
        {
            Console.Error.WriteLine(warning);
        }
    }

    private static int CountFiles(string path)
        => Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Count()
            : 0;

    private static void WriteLockFailure(LibraryLockException exception)
    {
        Console.Error.WriteLine("Library is busy or being upgraded by another Pearl Photos process.");
        Console.Error.WriteLine("Close the other process or try again.");
        if (exception.Status?.Metadata is { } metadata)
        {
            Console.Error.WriteLine($"Lock owner: {metadata.Owner}");
            Console.Error.WriteLine($"Lock mode: {metadata.Mode}");
            Console.Error.WriteLine($"Acquired at UTC: {FormatDate(metadata.AcquiredAtUtc)}");
        }
        else
        {
            Console.Error.WriteLine(exception.Message);
        }
    }

    private static async Task<T> WithLibraryWriteLockAsync<T>(
        LibraryPaths paths,
        string owner,
        Func<Task<T>> action)
    {
        await using var handle = await new LibraryLockService()
            .AcquireAsync(
                paths,
                LibraryLockMode.Write,
                LibraryLockOptions.Default(LibraryLockMode.Write) with { Owner = owner, Timeout = TimeSpan.FromSeconds(5), AllowWait = true })
            .ConfigureAwait(false);
        return await action().ConfigureAwait(false);
    }

    private static async Task WithLibraryWriteLockAsync(
        LibraryPaths paths,
        string owner,
        Func<Task> action)
    {
        await using var handle = await new LibraryLockService()
            .AcquireAsync(
                paths,
                LibraryLockMode.Write,
                LibraryLockOptions.Default(LibraryLockMode.Write) with { Owner = owner, Timeout = TimeSpan.FromSeconds(5), AllowWait = true })
            .ConfigureAwait(false);
        await action().ConfigureAwait(false);
    }

    private static async Task<LibraryPaths> EnsureDatabaseAsync(string rootPath)
    {
        var layoutService = new LibraryLayoutService();
        var manifestService = new LibraryManifestService();
        var databaseService = new LibraryDatabaseService();

        var paths = await layoutService.CreateLayoutAsync(rootPath).ConfigureAwait(false);
        await manifestService.CreateManifestAsync(paths).ConfigureAwait(false);
        await databaseService.InitializeAsync(paths).ConfigureAwait(false);
        return paths;
    }

    private static async Task PrintJobCountsAsync(IJobRepository repository)
    {
        Console.WriteLine($"Pending count: {await repository.CountByStatusAsync(JobStatus.Pending).ConfigureAwait(false)}");
        Console.WriteLine($"Running count: {await repository.CountByStatusAsync(JobStatus.Running).ConfigureAwait(false)}");
        Console.WriteLine($"Completed count: {await repository.CountByStatusAsync(JobStatus.Completed).ConfigureAwait(false)}");
        Console.WriteLine($"Failed count: {await repository.CountByStatusAsync(JobStatus.Failed).ConfigureAwait(false)}");
    }

    private static IReadOnlyList<IJobHandler> CreateRunnableJobHandlers(LibraryPaths paths)
    {
        var handlers = new List<IJobHandler>
        {
            new PairLivePhotoJobHandler(paths),
            new ExtractMetadataJobHandler(paths)
        };

        return handlers;
    }

    private static bool TryParseLimit(string? limitText, int defaultLimit, out int limit)
    {
        limit = defaultLimit;
        if (string.IsNullOrWhiteSpace(limitText))
        {
            return true;
        }

        if (int.TryParse(limitText, out limit) && limit > 0)
        {
            return true;
        }

        Console.Error.WriteLine("Limit must be a positive integer.");
        return false;
    }

    private static string FormatDate(DateTimeOffset value)
        => value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private static string FormatDimensions(int? width, int? height)
        => width is null || height is null ? "-" : $"{width}x{height}";

    private static string FormatDuration(long? durationMs)
    {
        if (durationMs is null)
        {
            return "-";
        }

        var duration = TimeSpan.FromMilliseconds(durationMs.Value);
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture)
            : duration.ToString(@"m\:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string FormatFileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)Math.Max(bytes, 0);
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes} {units[unitIndex]}"
            : $"{value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }

    private static string FormatNullableSize(long? bytes)
        => bytes is null ? "-" : FormatFileSize(bytes.Value);

    private static string FormatNullableNumber(long? value)
        => value is null ? "-" : value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string FormatGuid(Guid? value)
        => value is null ? "-" : value.Value.ToString("D");

    private static string RedactIdentifier(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? "-"
            : WindowsIPhoneDeviceDetector.ComputeStableHash(value)[..12];

    private static string RedactVirtualPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "-";
        }

        return IPhonePhotoFolders.Contains(null, value)
            ? value
            : $"redacted-{RedactIdentifier(value)}";
    }

    private static string FormatCamera(ExtractedMetadata metadata)
    {
        var parts = new[] { metadata.CameraMake, metadata.CameraModel, metadata.LensModel }
            .Where(part => !string.IsNullOrWhiteSpace(part));
        var value = string.Join(" ", parts);
        return string.IsNullOrWhiteSpace(value) ? "-" : value;
    }

    private static string FormatCamera(string? cameraMake, string? cameraModel)
        => CameraName.Format(cameraMake, cameraModel) ?? "-";

    private static string FormatGps(ExtractedMetadata metadata)
        => metadata.GpsLat is null || metadata.GpsLon is null
            ? "-"
            : $"{metadata.GpsLat.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)},{metadata.GpsLon.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    private static string FormatGps(double? gpsLat, double? gpsLon)
        => gpsLat is null || gpsLon is null
            ? "-"
            : $"{gpsLat.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)},{gpsLon.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    private static string FormatOptionalDate(DateTimeOffset? value)
        => value is null ? "-" : FormatDate(value.Value);

    private static string FormatMetadataStatus(string? source, string? confidence)
        => string.IsNullOrWhiteSpace(source) && string.IsNullOrWhiteSpace(confidence)
            ? "Not extracted"
            : $"{source ?? "-"} / {confidence ?? "-"}";

    private static string ShortId(string? id)
        => string.IsNullOrWhiteSpace(id) ? "-" : id[..Math.Min(id.Length, 12)];

    private sealed class UnavailableMediaEnumerator : IWindowsIPhoneMediaEnumerator
    {
        private readonly string message;

        public UnavailableMediaEnumerator(string message)
        {
            this.message = message;
        }

        public Task<WindowsIPhoneMediaEnumerationResult> ListMediaObjectsAsync(
            IPhoneDeviceView device,
            CancellationToken cancellationToken = default)
            => Task.FromResult(WindowsIPhoneMediaEnumerationResult.Unavailable(
                DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
                message,
                "Shell enumeration is being evaluated as a count-only fallback.",
                backendName: "WPD"));
    }
}
