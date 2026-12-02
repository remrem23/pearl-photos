using Microsoft.Data.Sqlite;
using PearlPhotos.App;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using System.Text.Json;

namespace PearlPhotos.Tests;

public sealed class IPhoneMediaScanTests
{
    [Fact]
    public void Wpd_functional_storage_object_is_traversable()
    {
        var storage = new WpdObjectInfo(
            DeviceId: "device",
            ObjectId: "storage",
            ParentObjectId: WpdConstants.DeviceObjectId,
            Name: "Internal Storage",
            ContentType: WpdConstants.ContentTypeFunctionalObject);

        Assert.True(WpdPortableDeviceApi.CanContainChildren(storage));
    }

    [Fact]
    public async Task Planning_failure_never_leaves_an_actionable_partial_session()
    {
        LibraryPaths? paths = null;
        try
        {
            paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            var duplicateId = AssetId.New().Value;
            var raw = RawScan(
                Candidate("IMG_1.JPG", 100, DateTimeOffset.UtcNow) with { CandidateId = duplicateId },
                Candidate("IMG_2.JPG", 200, DateTimeOffset.UtcNow) with { CandidateId = duplicateId });

            await Assert.ThrowsAnyAsync<Exception>(() => new IPhoneImportPlanner().PlanAsync(paths, raw));

            await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*), COALESCE(SUM(is_actionable), 0) FROM import_sessions;";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(1, reader.GetInt32(0));
            Assert.Equal(0, reader.GetInt32(1));
        }
        finally
        {
            if (paths is not null)
            {
                TestLibraryFactory.DeleteTempLibrary(paths.Root);
            }
        }
    }

    [Fact]
    public async Task Planner_marks_supported_candidates_new_and_creates_pending_items()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var modified = DateTimeOffset.UtcNow.AddMinutes(-5);
            var rawScan = RawScan(
                Candidate("IMG_0001.JPG", 1200, modified),
                Candidate("IMG_0002.MOV", 2400, modified));

            var planned = await new IPhoneImportPlanner().PlanAsync(paths, rawScan);

            Assert.Equal(2, planned.NewCount);
            Assert.Equal(0, planned.LikelyExistingCount);
            Assert.NotNull(planned.ImportSessionId);
            Assert.All(planned.Candidates, candidate => Assert.Equal(IPhoneMediaPlanningStatus.New, candidate.PlanningStatus));
            Assert.All(planned.Candidates, candidate =>
            {
                Assert.False(string.IsNullOrWhiteSpace(candidate.FastFingerprint));
                Assert.DoesNotContain(candidate.OriginalFilename, candidate.FastFingerprint, StringComparison.OrdinalIgnoreCase);
            });

            var session = await new ImportSessionRepository(paths).GetByIdAsync(planned.ImportSessionId!);
            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(planned.ImportSessionId!);
            Assert.NotNull(session);
            Assert.Equal(ImportSourceType.IPhone.ToString(), session.SourceType);
            Assert.Equal(2, items.Count);
            Assert.All(items, item =>
            {
                Assert.Equal(ImportItemStatus.Pending, item.Status);
                Assert.Null(item.AssetId);
            });
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Planner_marks_likely_existing_without_treating_it_as_exact_duplicate()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var modified = DateTimeOffset.UtcNow.AddMinutes(-10);
            await new AssetRepository(paths).AddAsync(new Asset(
                Id: AssetId.New().Value,
                MediaType: MediaType.Photo,
                LibraryPath: "Originals/Unknown/imported.jpg",
                OriginalFilename: "IMG_0100.JPG",
                LibraryFilename: "imported.jpg",
                Extension: "jpg",
                FileSize: 4096,
                ImportedAtUtc: DateTimeOffset.UtcNow,
                ModifiedAtUtc: modified));
            var rawScan = RawScan(Candidate("IMG_0100.JPG", 4096, modified));

            var planned = await new IPhoneImportPlanner().PlanAsync(paths, rawScan);

            var candidate = Assert.Single(planned.Candidates);
            Assert.Equal(IPhoneMediaPlanningStatus.LikelyExisting, candidate.PlanningStatus);
            Assert.Equal(1, planned.LikelyExistingCount);
            Assert.NotNull(planned.ImportSessionId);
            var session = await new ImportSessionRepository(paths).GetByIdAsync(planned.ImportSessionId!);
            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(planned.ImportSessionId!);
            Assert.NotNull(session);
            Assert.Equal(1, session.SkippedDuplicates);
            var item = Assert.Single(items);
            Assert.Equal(IPhoneMediaPlanningStatus.LikelyExisting.ToString(), item.PlanningStatus);
            Assert.False(item.IsSelected);
            Assert.Equal(1, await new AssetRepository(paths).CountAsync());
            Assert.Equal(0, await CountRowsAsync(paths, "asset_hashes"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Planner_marks_unsupported_and_unknown_without_copying_files_or_creating_assets()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            // T58: without size or date an item is Unknown only when the library has a file of that name it could be;
            // with nothing to confuse it with it is New (on a real iPhone every item used to be Unknown, so New was 0).
            await new AssetRepository(paths).AddAsync(new Asset(
                AssetId.New().Value, MediaType.Photo, "Originals/2024/IMG_0002.HEIC", "IMG_0002.HEIC", "IMG_0002.HEIC", ".heic", 4096, DateTimeOffset.UtcNow));
            var rawScan = RawScan(
                Candidate("IMG_0001.AAE", 128, DateTimeOffset.UtcNow),
                Candidate("IMG_0002.HEIC", null, null),
                Candidate("IMG_0003.HEIC", null, null));

            var planned = await new IPhoneImportPlanner().PlanAsync(paths, rawScan);

            Assert.Equal(1, planned.UnsupportedCount);
            Assert.Equal(1, planned.UnknownCount);
            Assert.Equal(1, planned.NewCount);
            Assert.Contains(planned.Candidates, candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.Unsupported);
            Assert.Contains(planned.Candidates, candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.Unknown);

            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(planned.ImportSessionId!);
            Assert.Equal(3, items.Count);
            Assert.All(items, item => Assert.False(item.IsSelected));
            Assert.Contains(items, item => item.SourceName == "IMG_0002.HEIC" && item.PlanningStatus == IPhoneMediaPlanningStatus.Unknown.ToString());
            Assert.Contains(items, item => item.SourceName == "IMG_0003.HEIC" && item.PlanningStatus == IPhoneMediaPlanningStatus.New.ToString());
            Assert.Contains(items, item => item.SourceName == "IMG_0001.AAE" && item.PlanningStatus == IPhoneMediaPlanningStatus.Unsupported.ToString());
            Assert.Equal(1, await new AssetRepository(paths).CountAsync());
            Assert.Equal(0, await CountRowsAsync(paths, "asset_hashes"));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Sidecars, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Scanner_returns_clean_no_device_state_without_real_iphone()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var scanner = new WindowsIPhoneMediaScanner(
                deviceDetector: new FakeIPhoneDeviceDetector(IPhoneDetectionResult.NoDevices(DateTimeOffset.UtcNow)),
                mediaEnumerator: new ThrowingMediaEnumerator());

            var result = await scanner.ScanFirstAvailableAsync(paths);

            Assert.Null(result.Device);
            Assert.Equal(0, result.TotalFound);
            Assert.Contains("No iPhone detected", result.UserMessage);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Scanner_uses_fake_media_enumerator_and_plans_candidates()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var device = ConnectedDevice();
            var scanner = new WindowsIPhoneMediaScanner(
                deviceDetector: new FakeIPhoneDeviceDetector(new IPhoneDetectionResult(DateTimeOffset.UtcNow, [device], [])),
                mediaEnumerator: new FakeMediaEnumerator(new WindowsIPhoneMediaEnumerationResult(
                    IsAvailable: true,
                    Objects:
                    [
                        new WindowsIPhoneMediaObject("object-1", "IMG_1001.JPG", "DCIM/100APPLE/IMG_1001.JPG", "DCIM/100APPLE", 512, ModifiedAtUtc: DateTimeOffset.UtcNow)
                    ])));

            var result = await scanner.ScanFirstAvailableAsync(paths);

            Assert.Equal(device.DeviceId, result.Device?.DeviceId);
            Assert.Equal(1, result.TotalFound);
            Assert.Equal(1, result.NewCount);
            Assert.NotNull(result.ImportSessionId);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Scanner_maps_mixed_wpd_media_candidates_and_preserves_virtual_paths()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var device = ConnectedDevice();
            var modified = DateTimeOffset.UtcNow.AddMinutes(-3);
            var scanner = new WindowsIPhoneMediaScanner(
                deviceDetector: new FakeIPhoneDeviceDetector(new IPhoneDetectionResult(DateTimeOffset.UtcNow, [device], [])),
                mediaEnumerator: new FakeMediaEnumerator(new WindowsIPhoneMediaEnumerationResult(
                    IsAvailable: true,
                    Objects:
                    [
                        new WindowsIPhoneMediaObject("object-photo", "IMG_1001.JPEG", "DCIM/100APPLE/IMG_1001.JPEG", "DCIM/100APPLE", 512, ModifiedAtUtc: modified, Width: 4032, Height: 3024),
                        new WindowsIPhoneMediaObject("object-video", "IMG_1002.MOV", "DCIM/100APPLE/IMG_1002.MOV", "DCIM/100APPLE", 2048, ModifiedAtUtc: modified, DurationMs: 1200),
                        new WindowsIPhoneMediaObject("object-raw", "IMG_1003.DNG", "DCIM/100APPLE/IMG_1003.DNG", "DCIM/100APPLE", 4096, ModifiedAtUtc: modified),
                        new WindowsIPhoneMediaObject("object-sidecar", "IMG_1004.AAE", "DCIM/100APPLE/IMG_1004.AAE", "DCIM/100APPLE", 64, ModifiedAtUtc: modified)
                    ])));

            var result = await scanner.ScanFirstAvailableAsync(paths);

            Assert.Equal(4, result.TotalFound);
            Assert.Equal(3, result.NewCount);
            Assert.Equal(1, result.UnsupportedCount);
            Assert.Contains(result.Candidates, candidate =>
                candidate.SourceObjectId == "object-photo"
                && candidate.SourcePath == "DCIM/100APPLE/IMG_1001.JPEG"
                && candidate.MediaTypeGuess == MediaType.Photo
                && candidate.Width == 4032
                && candidate.Height == 3024);
            Assert.Contains(result.Candidates, candidate => candidate.MediaTypeGuess == MediaType.Video && candidate.DurationMs == 1200);
            Assert.Contains(result.Candidates, candidate => candidate.MediaTypeGuess == MediaType.Raw);
            Assert.Contains(result.Candidates, candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.Unsupported);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Scanner_reports_access_denied_and_disconnected_warnings_cleanly()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var device = ConnectedDevice();
            var accessDeniedScanner = new WindowsIPhoneMediaScanner(
                deviceDetector: new FakeIPhoneDeviceDetector(new IPhoneDetectionResult(DateTimeOffset.UtcNow, [device], [])),
                mediaEnumerator: new FakeMediaEnumerator(WindowsIPhoneMediaEnumerationResult.Unavailable(
                    DiagnosticEventCodes.IPhoneWpdAccessDenied,
                    "Windows denied access to iPhone media.",
                    "Unlock and trust the iPhone.")));

            var accessDenied = await accessDeniedScanner.ScanFirstAvailableAsync(paths);

            Assert.Equal(0, accessDenied.TotalFound);
            Assert.Contains(accessDenied.Warnings, warning => warning.Code == DiagnosticEventCodes.IPhoneWpdAccessDenied);

            var disconnectedScanner = new WindowsIPhoneMediaScanner(
                deviceDetector: new FakeIPhoneDeviceDetector(new IPhoneDetectionResult(DateTimeOffset.UtcNow, [device], [])),
                mediaEnumerator: new FakeMediaEnumerator(new WindowsIPhoneMediaEnumerationResult(
                    IsAvailable: true,
                    Objects:
                    [
                        new WindowsIPhoneMediaObject("object-partial", "IMG_2001.JPG", "DCIM/100APPLE/IMG_2001.JPG", "DCIM/100APPLE", 1024, ModifiedAtUtc: DateTimeOffset.UtcNow)
                    ],
                    WarningCode: DiagnosticEventCodes.IPhoneWpdDeviceDisconnected,
                    WarningMessage: "The iPhone disconnected during the read-only scan. No files were copied.",
                    RecommendedAction: "Reconnect the iPhone and retry.")));

            var disconnected = await disconnectedScanner.ScanFirstAvailableAsync(paths);

            Assert.Equal(1, disconnected.TotalFound);
            Assert.Equal(1, disconnected.NewCount);
            Assert.Contains(disconnected.Warnings, warning => warning.Code == DiagnosticEventCodes.IPhoneWpdDeviceDisconnected);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Production_windows_media_enumerator_returns_clean_result_without_required_hardware()
    {
        var result = await new WindowsIPhoneMediaEnumerator(maxItems: 5, useShellFallback: false).ListMediaObjectsAsync(ConnectedDevice());

        Assert.NotNull(result);
        if (!result.IsAvailable)
        {
            Assert.False(string.IsNullOrWhiteSpace(result.WarningCode));
            Assert.False(string.IsNullOrWhiteSpace(result.WarningMessage));
        }
    }

    [Fact]
    public async Task Diagnostics_reporter_writes_scan_lifecycle_events()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
            var result = IPhoneMediaScanResult.NoDevice(DateTimeOffset.UtcNow);

            await IPhoneMediaScanDiagnosticReporter.WriteStartedAsync(writer);
            await IPhoneMediaScanDiagnosticReporter.WriteResultAsync(writer, result);

            var events = await new DiagnosticService().ListRecentAsync(paths, 20);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneMediaScanStarted);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneWpdEnumerationStarted);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneNotDetected);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Diagnostics_reporter_writes_wpd_warning_codes()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
            var result = new IPhoneMediaScanResult(
                ScanId: AssetId.New().Value,
                Device: ConnectedDevice(),
                StartedAtUtc: DateTimeOffset.UtcNow,
                FinishedAtUtc: DateTimeOffset.UtcNow,
                Candidates: [],
                Warnings:
                [
                    new IPhoneMediaScanWarning(
                        DiagnosticEventCodes.IPhoneWpdAccessDenied,
                        "Windows denied access to iPhone media.",
                        "Unlock and trust the iPhone.")
                ],
                UserMessage: "Windows denied access to iPhone media.");

            await IPhoneMediaScanDiagnosticReporter.WriteResultAsync(writer, result);

            var events = await new DiagnosticService().ListRecentAsync(paths, 20);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneWpdAccessDenied);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    [Trait("Category", "Hardware")]
    [Trait("Category", "RealIPhone")]
    public async Task Cli_scan_iphone_exits_zero_without_real_device_and_copies_no_files()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var result = await CaptureConsoleAsync(() => Program.Main(["--scan-iphone", root, "--limit", "5", "--timeout-seconds", "15"]));
            var paths = LibraryPaths.FromRoot(root);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("iPhone media scan completed:", result.StandardOutput);
            Assert.Contains("No files were copied", result.StandardOutput);
            Assert.Contains("Fresh scan:", result.StandardOutput);
            Assert.Contains("Traversal limit:", result.StandardOutput);
            Assert.True(
                result.StandardOutput.Contains("No iPhone detected", StringComparison.OrdinalIgnoreCase)
                || result.StandardOutput.Contains("Total found:", StringComparison.OrdinalIgnoreCase));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));

            var verboseResult = await CaptureConsoleAsync(() => Program.Main(["--scan-iphone", root, "--verbose", "--limit", "5", "--timeout-seconds", "5"]));
            Assert.Equal(0, verboseResult.ExitCode);
            Assert.Contains("No files were copied", verboseResult.StandardOutput);

            var badTimeout = await CaptureConsoleAsync(() => Program.Main(["--scan-iphone", root, "--timeout-seconds", "0"]));
            Assert.Equal(2, badTimeout.ExitCode);
            Assert.Contains("--timeout-seconds requires a positive integer", badTimeout.StandardError);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    [Trait("Category", "Hardware")]
    [Trait("Category", "RealIPhone")]
    public async Task Cli_scan_iphone_json_prints_valid_redacted_json()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var result = await CaptureConsoleAsync(() => Program.Main(["--scan-iphone-json", root, "--limit", "5", "--timeout-seconds", "5"]));
            var parsed = JsonSerializer.Deserialize<IPhoneWpdHelperResult>(
                result.StandardOutput,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });

            Assert.Equal(0, result.ExitCode);
            Assert.NotNull(parsed);
            Assert.False(string.IsNullOrWhiteSpace(parsed!.Backend));
            Assert.NotEqual(IPhoneWpdHelperStatuses.InvalidJson, parsed.Status);
            Assert.DoesNotContain("DEVICE\\", result.StandardOutput, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "Originals"), "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "Staging"), "*", SearchOption.AllDirectories));

            var badTimeout = await CaptureConsoleAsync(() => Program.Main(["--scan-iphone-json", root, "--timeout-seconds", "0"]));
            var error = JsonSerializer.Deserialize<IPhoneWpdHelperResult>(
                badTimeout.StandardOutput,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
            Assert.Equal(2, badTimeout.ExitCode);
            Assert.NotNull(error);
            Assert.False(error!.Ok);
            Assert.Equal("InvalidArguments", error.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    [Trait("Category", "Hardware")]
    [Trait("Category", "RealIPhone")]
    public async Task Cli_iphone_count_compare_reports_all_backend_sections_without_copying()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var result = await CaptureConsoleAsync(() => Program.Main(["--iphone-count-compare", root, "--timeout-seconds", "5"]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("PnP/WMI detection", result.StandardOutput);
            Assert.Contains("WPD direct count", result.StandardOutput);
            Assert.Contains("Shell/Explorer namespace count", result.StandardOutput);
            Assert.Contains("Windows.Media.Import / PhotoImport API count", result.StandardOutput);
            Assert.Contains("Current normal scan", result.StandardOutput);
            Assert.Contains("No files were copied", result.StandardOutput);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "Originals"), "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "Staging"), "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private static IPhoneMediaScanResult RawScan(params IPhoneMediaCandidate[] candidates)
        => new(
            ScanId: AssetId.New().Value,
            Device: ConnectedDevice(),
            StartedAtUtc: DateTimeOffset.UtcNow,
            FinishedAtUtc: DateTimeOffset.UtcNow,
            Candidates: candidates,
            Warnings: Array.Empty<IPhoneMediaScanWarning>(),
            UserMessage: "Raw fake scan.");

    private static IPhoneMediaCandidate Candidate(string filename, long? size, DateTimeOffset? modifiedAtUtc)
        => new(
            CandidateId: AssetId.New().Value,
            DeviceId: "iphone-test",
            DeviceDisplayName: "Test iPhone",
            OriginalFilename: filename,
            Extension: Path.GetExtension(filename),
            MediaTypeGuess: MediaType.Unknown,
            FastFingerprint: string.Empty,
            PlanningStatus: IPhoneMediaPlanningStatus.Unknown,
            AccessStatus: IPhoneMediaAccessStatus.Readable,
            SourceObjectId: $"object-{filename}",
            SourcePath: $"DCIM/100APPLE/{filename}",
            ParentPath: "DCIM/100APPLE",
            FileSize: size,
            ModifiedAtUtc: modifiedAtUtc);

    private static IPhoneDeviceView ConnectedDevice()
        => new(
            DeviceId: "iphone-test",
            DisplayName: "Test iPhone",
            BackendKind: DeviceImportBackendKind.Wpd,
            AccessStatus: IPhoneDeviceAccessStatus.Connected,
            IsAccessible: false,
            LastSeenAtUtc: DateTimeOffset.UtcNow,
            UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.Connected),
            RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.Connected),
            StableDeviceHash: "abcdef1234567890");

    private static async Task<int> CountRowsAsync(LibraryPaths paths, string tableName)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result);
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> CaptureConsoleAsync(Func<Task<int>> action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();

        try
        {
            Console.SetOut(standardOutput);
            Console.SetError(standardError);
            var exitCode = await action();
            return (exitCode, standardOutput.ToString(), standardError.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed class FakeIPhoneDeviceDetector : IIPhoneDeviceDetector
    {
        private readonly IPhoneDetectionResult result;

        public FakeIPhoneDeviceDetector(IPhoneDetectionResult result)
        {
            this.result = result;
        }

        public Task<IPhoneDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    private sealed class FakeMediaEnumerator : IWindowsIPhoneMediaEnumerator
    {
        private readonly WindowsIPhoneMediaEnumerationResult result;

        public FakeMediaEnumerator(WindowsIPhoneMediaEnumerationResult result)
        {
            this.result = result;
        }

        public Task<WindowsIPhoneMediaEnumerationResult> ListMediaObjectsAsync(
            IPhoneDeviceView device,
            CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    private sealed class ThrowingMediaEnumerator : IWindowsIPhoneMediaEnumerator
    {
        public Task<WindowsIPhoneMediaEnumerationResult> ListMediaObjectsAsync(
            IPhoneDeviceView device,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Enumerator should not run without a device.");
    }
}
