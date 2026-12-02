using System.Text.Json;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

[Trait("Category", "Slow")]
public sealed class IPhoneWpdHelperProcessServiceTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    [Fact]
    public async Task Helper_process_service_parses_success_json()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var expected = new IPhoneWpdHelperResult(
                Ok: true,
                Backend: "WPD",
                Status: IPhoneWpdHelperStatuses.Completed,
                ElapsedMs: 42,
                DeviceCount: 1,
                Devices:
                [
                    new IPhoneWpdHelperDevice(
                        DisplayName: "Test iPhone",
                        Manufacturer: "Apple",
                        Model: "iPhone",
                        DeviceIdHash: "abcdef123456",
                        AccessStatus: IPhoneDeviceAccessStatus.Connected.ToString())
                ],
                CandidateCount: 1,
                Candidates:
                [
                    new IPhoneWpdHelperCandidate(
                        CandidateId: "candidate-1",
                        Filename: "IMG_0001.JPG",
                        Extension: ".JPG",
                        MediaType: MediaType.Photo.ToString(),
                        PlanningStatus: IPhoneMediaPlanningStatus.New.ToString(),
                        SizeBytes: 123,
                        TakenAtUtc: null,
                        ObjectIdHash: "objecthash")
                ],
                Warnings: [],
                ErrorCode: null,
                ErrorMessage: null,
                DiagnosticLogPath: null,
                ImportSessionId: "session-1",
                NewCount: 1,
                TerminationReason: IPhoneScanTerminationReasons.Exhausted);
            var runner = new FakeHelperRunner(new IPhoneWpdHelperRawProcessResult(
                ExitCode: 0,
                StandardOutput: JsonSerializer.Serialize(expected, JsonOptions),
                StandardError: "",
                TimedOut: false,
                Killed: false));
            var exe = CreateFakeCli(root);
            var service = new IPhoneWpdHelperProcessService(exe, runner);

            var result = await service.ScanAsync(root);

            Assert.True(result.Ok);
            Assert.Equal(IPhoneWpdHelperStatuses.Completed, result.Status);
            Assert.Equal("session-1", result.ImportSessionId);
            Assert.Equal("IMG_0001.JPG", Assert.Single(result.Candidates).Filename);
            Assert.Contains("--scan-iphone-json", runner.LastArguments);
            Assert.Contains("--request-file", runner.LastArguments);
            Assert.NotNull(runner.LastScanRequest);
            Assert.Equal(IPhoneScanOptions.Default, runner.LastScanRequest!.Options);
            Assert.Equal("Desktop", runner.LastScanRequest.ParentProcessType);
            Assert.Equal("RequestFile", runner.LastScanRequest.RequestSource);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Helper_process_service_returns_timeout_without_throwing()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var runner = new FakeHelperRunner(new IPhoneWpdHelperRawProcessResult(
                ExitCode: null,
                StandardOutput: "partial",
                StandardError: "hung",
                TimedOut: true,
                Killed: true));
            var exe = CreateFakeCli(root);
            var service = new IPhoneWpdHelperProcessService(exe, runner);

            var result = await service.ScanAsync(root, timeout: TimeSpan.FromMilliseconds(10));

            Assert.False(result.Ok);
            Assert.Equal(IPhoneWpdHelperStatuses.TimedOut, result.Status);
            Assert.Equal(DiagnosticEventCodes.IPhoneWpdHelperTimedOut, result.ErrorCode);
            Assert.True(File.Exists(result.DiagnosticLogPath));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Helper_process_service_returns_invalid_json_without_throwing()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var runner = new FakeHelperRunner(new IPhoneWpdHelperRawProcessResult(
                ExitCode: 0,
                StandardOutput: "not-json",
                StandardError: "oops",
                TimedOut: false,
                Killed: false));
            var exe = CreateFakeCli(root);
            var service = new IPhoneWpdHelperProcessService(exe, runner);

            var result = await service.ScanAsync(root);

            Assert.False(result.Ok);
            Assert.Equal(IPhoneWpdHelperStatuses.InvalidJson, result.Status);
            Assert.True(File.Exists(result.DiagnosticLogPath));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Helper_import_contract_preserves_session_selection_destination_and_partial_acknowledgement()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var expected = new IPhoneWpdHelperResult(
                Ok: true,
                Backend: "WPD",
                Status: IPhoneWpdHelperStatuses.Completed,
                ElapsedMs: 1,
                DeviceCount: 0,
                Devices: [],
                CandidateCount: 0,
                Candidates: [],
                Warnings: [],
                ErrorCode: null,
                ErrorMessage: null,
                DiagnosticLogPath: null,
                ImportSessionId: "session-1",
                TerminationReason: IPhoneScanTerminationReasons.Exhausted);
            var runner = new FakeHelperRunner(new IPhoneWpdHelperRawProcessResult(
                0,
                JsonSerializer.Serialize(expected, JsonOptions),
                "",
                TimedOut: false,
                Killed: false));
            var service = new IPhoneWpdHelperProcessService(CreateFakeCli(root), runner);
            var destination = Path.Combine(root, "destination folder");

            await service.ImportAsync(
                root,
                "session-1",
                ["item-a", "item-b"],
                ImportOptions.Default with { DestinationFolderPath = destination },
                allowPartialScan: true);

            AssertArgumentsContainPair(runner.LastArguments, "--request-file", runner.LastRequestPath!);
            Assert.DoesNotContain("--items", runner.LastArguments);
            Assert.DoesNotContain("item-a,item-b", runner.LastArguments);
            Assert.Equal("session-1", runner.LastRequest!.SessionId);
            Assert.Equal(["item-a", "item-b"], runner.LastRequest.SelectedItemIds);
            Assert.Equal(destination, runner.LastRequest.Options.DestinationFolderPath);
            Assert.True(runner.LastRequest.AllowPartialScan);
            Assert.False(File.Exists(runner.LastRequestPath));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Helper_import_transport_keeps_10000_selected_ids_out_of_the_command_line()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var selectedIds = Enumerable.Range(0, 10_000).Select(index => $"{index:x32}").ToArray();
            var expected = new IPhoneWpdHelperResult(
                Ok: true,
                Backend: "WPD",
                Status: IPhoneWpdHelperStatuses.Completed,
                ElapsedMs: 1,
                DeviceCount: 0,
                Devices: [],
                CandidateCount: 0,
                Candidates: [],
                Warnings: [],
                ErrorCode: null,
                ErrorMessage: null,
                DiagnosticLogPath: null,
                ImportSessionId: "session-large",
                TerminationReason: IPhoneScanTerminationReasons.Exhausted);
            var runner = new FakeHelperRunner(new IPhoneWpdHelperRawProcessResult(
                0,
                JsonSerializer.Serialize(expected, JsonOptions),
                "",
                TimedOut: false,
                Killed: false));
            var service = new IPhoneWpdHelperProcessService(CreateFakeCli(root), runner);

            await service.ImportAsync(
                root,
                "session-large",
                selectedIds,
                ImportOptions.Default with { DestinationFolderPath = Path.Combine(root, "destination") });

            Assert.Equal(10_000, runner.LastRequest!.SelectedItemIds.Count);
            Assert.True(string.Join(' ', runner.LastArguments).Length < 1_000);
            Assert.DoesNotContain(selectedIds[0], runner.LastArguments);
            Assert.DoesNotContain(selectedIds[^1], runner.LastArguments);
            Assert.False(File.Exists(runner.LastRequestPath));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Actual_cli_process_parses_10000_id_request_file_without_device_access()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var requestPath = Path.Combine(root, "request.json");
        try
        {
            var selectedIds = Enumerable.Range(0, 10_000).Select(index => $"{index:x32}").ToArray();
            await IPhoneHelperImportRequestFile.WriteAsync(
                requestPath,
                new IPhoneHelperImportRequest(
                    IPhoneHelperImportRequest.CurrentSchemaVersion,
                    "session-process-boundary",
                    selectedIds,
                    ImportOptions.Default with { DestinationFolderPath = Path.Combine(root, "destination") },
                    AllowPartialScan: false,
                    Limit: null,
                    TimeoutSeconds: 45));

            var appAssembly = typeof(PearlPhotos.App.AssemblyMarker).Assembly.Location;
            using var process = new System.Diagnostics.Process();
            process.StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            process.StartInfo.ArgumentList.Add(appAssembly);
            process.StartInfo.ArgumentList.Add("--iphone-import-request-summary-json");
            process.StartInfo.ArgumentList.Add(requestPath);
            process.Start();
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.True(process.ExitCode == 0, stderr);
            using var json = JsonDocument.Parse(stdout);
            Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(10_000, json.RootElement.GetProperty("selected_count").GetInt32());
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Desktop_scan_uses_helper_process_service_when_no_scanner_is_injected()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var helper = new FakeHelperService(new IPhoneWpdHelperResult(
                Ok: true,
                Backend: "WPD",
                Status: IPhoneWpdHelperStatuses.Completed,
                ElapsedMs: 25,
                DeviceCount: 1,
                Devices:
                [
                    new IPhoneWpdHelperDevice(
                        DisplayName: "Helper iPhone",
                        Manufacturer: "Apple",
                        Model: "iPhone",
                        DeviceIdHash: "abcdef123456",
                        AccessStatus: IPhoneDeviceAccessStatus.Connected.ToString())
                ],
                CandidateCount: 1,
                Candidates:
                [
                    new IPhoneWpdHelperCandidate(
                        CandidateId: "helper-candidate",
                        Filename: "IMG_HELPER.JPG",
                        Extension: ".JPG",
                        MediaType: MediaType.Photo.ToString(),
                        PlanningStatus: IPhoneMediaPlanningStatus.New.ToString(),
                        SizeBytes: 100,
                        TakenAtUtc: null,
                        ObjectIdHash: "hash")
                ],
                Warnings: [],
                ErrorCode: null,
                ErrorMessage: "Read-only helper scan completed.",
                DiagnosticLogPath: null,
                ImportSessionId: "helper-session",
                NewCount: 1,
                TerminationReason: IPhoneScanTerminationReasons.Exhausted));
            var coordinator = new DesktopLibraryCoordinator(iphoneWpdHelperProcessService: helper);
            var viewModel = new LibraryShellViewModel(coordinator: coordinator);

            await viewModel.OpenLibraryAsync(root);
            await viewModel.ScanIPhoneAsync();

            Assert.Equal(1, helper.ScanCallCount);
            Assert.Equal(1, viewModel.IPhoneScanNewCount);
            Assert.Equal("helper-session", viewModel.IPhoneScanImportSessionId);
            Assert.Equal("IMG_HELPER.JPG", Assert.Single(viewModel.IPhoneMediaCandidates).OriginalFilename);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Desktop_scan_hydrates_compact_helper_result_from_persisted_session()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = AssetId.New().Value;
            await new ImportSessionRepository(paths).AddAsync(new ImportSession(
                sessionId,
                ImportSourceType.IPhone.ToString(),
                ImportSessionStatus.Pending,
                DateTimeOffset.UtcNow,
                SourceName: "Helper iPhone",
                SourcePath: "redacted-device",
                TotalFound: 2,
                ScanStatus: IPhoneMediaScanStatuses.Completed,
                ScanTerminationReason: IPhoneScanTerminationReasons.Exhausted,
                ScanBackend: "WPD",
                IsActionable: true));
            await new ImportSessionItemRepository(paths).AddRangeAsync(
            [
                new ImportSessionItem(
                    "persisted-1",
                    sessionId,
                    "IMG_PERSISTED_1.JPG",
                    ImportItemStatus.Pending,
                    SourcePath: "device://persisted-1",
                    PlanningStatus: IPhoneMediaPlanningStatus.Unknown.ToString(),
                    MediaType: MediaType.Photo.ToString(),
                    FileSize: 100,
                    AccessStatus: IPhoneMediaAccessStatus.Readable.ToString()),
                new ImportSessionItem(
                    "persisted-2",
                    sessionId,
                    "IMG_PERSISTED_2.MOV",
                    ImportItemStatus.Pending,
                    SourcePath: "device://persisted-2",
                    PlanningStatus: IPhoneMediaPlanningStatus.Unknown.ToString(),
                    MediaType: MediaType.Video.ToString(),
                    FileSize: 200,
                    AccessStatus: IPhoneMediaAccessStatus.Readable.ToString())
            ]);

            var helper = new FakeHelperService(new IPhoneWpdHelperResult(
                Ok: true,
                Backend: "WPD",
                Status: IPhoneWpdHelperStatuses.Completed,
                ElapsedMs: 25,
                DeviceCount: 1,
                Devices:
                [
                    new IPhoneWpdHelperDevice(
                        DisplayName: "Helper iPhone",
                        Manufacturer: "Apple",
                        Model: "iPhone",
                        DeviceIdHash: "abcdef123456",
                        AccessStatus: IPhoneDeviceAccessStatus.Connected.ToString())
                ],
                CandidateCount: 2,
                Candidates: [],
                Warnings: [],
                ErrorCode: null,
                ErrorMessage: "Read-only helper scan completed.",
                DiagnosticLogPath: null,
                ImportSessionId: sessionId,
                UnknownCount: 2,
                TerminationReason: IPhoneScanTerminationReasons.Exhausted));
            var viewModel = new LibraryShellViewModel(
                coordinator: new DesktopLibraryCoordinator(iphoneWpdHelperProcessService: helper));

            await viewModel.OpenLibraryAsync(paths.Root);
            await viewModel.ScanIPhoneAsync();

            Assert.Equal(2, viewModel.IPhoneScanTotalFound);
            Assert.Equal(2, viewModel.IPhoneScanUnknownCount);
            Assert.Equal(2, viewModel.IPhoneMediaCandidates.Count);
            Assert.Contains(viewModel.IPhoneMediaCandidates, item => item.OriginalFilename == "IMG_PERSISTED_1.JPG");
            Assert.Contains(viewModel.IPhoneMediaCandidates, item => item.OriginalFilename == "IMG_PERSISTED_2.MOV");
            Assert.Equal(sessionId, viewModel.IPhoneScanImportSessionId);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private sealed class FakeHelperRunner : IIPhoneWpdHelperProcessRunner
    {
        private readonly IPhoneWpdHelperRawProcessResult result;

        public FakeHelperRunner(IPhoneWpdHelperRawProcessResult result)
        {
            this.result = result;
        }

        public IReadOnlyList<string> LastArguments { get; private set; } = [];
        public string? LastRequestPath { get; private set; }
        public IPhoneHelperImportRequest? LastRequest { get; private set; }
        public IPhoneHelperScanRequest? LastScanRequest { get; private set; }

        public async Task<IPhoneWpdHelperRawProcessResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            LastArguments = arguments.ToArray();
            var requestIndex = Array.IndexOf(LastArguments.ToArray(), "--request-file");
            if (requestIndex >= 0 && requestIndex + 1 < LastArguments.Count)
            {
                LastRequestPath = LastArguments[requestIndex + 1];
                if (LastArguments.Contains("--scan-iphone-json"))
                {
                    LastScanRequest = await IPhoneHelperScanRequestFile.ReadAsync(LastRequestPath, cancellationToken);
                }
                else
                {
                    LastRequest = await IPhoneHelperImportRequestFile.ReadAsync(LastRequestPath, cancellationToken);
                }
            }

            return result;
        }
    }

    private static string CreateFakeCli(string root)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "PearlPhotos.App.exe");
        File.WriteAllText(path, "");
        return path;
    }

    private static void AssertArgumentsContainPair(IReadOnlyList<string> arguments, string name, string value)
    {
        var index = Array.IndexOf(arguments.ToArray(), name);
        Assert.True(index >= 0 && index + 1 < arguments.Count, $"Argument {name} was missing.");
        Assert.Equal(value, arguments[index + 1]);
    }

    private sealed class FakeHelperService : IIPhoneWpdHelperProcessService
    {
        private readonly IPhoneWpdHelperResult scanResult;

        public FakeHelperService(IPhoneWpdHelperResult scanResult)
        {
            this.scanResult = scanResult;
        }

        public int ScanCallCount { get; private set; }

        public Task<IPhoneWpdHelperResult> DumpAsync(
            string libraryPath,
            int maxDepth = 5,
            int limit = 100,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(scanResult);

        public Task<IPhoneWpdHelperResult> ScanAsync(
            string libraryPath,
            int limit = 250,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default,
            IProgress<int>? found = null,
            IProgress<IPhoneScanProgress>? detail = null,
            IPhoneScanStep? step = null)
        {
            ScanCallCount++;
            return Task.FromResult(scanResult);
        }

        public Task<IPhoneWpdHelperResult> ImportAsync(
            string libraryPath,
            string importSessionId,
            IReadOnlyList<string> selectedItemIds,
            ImportOptions options,
            bool allowPartialScan = false,
            int? limit = null,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default,
            IPhoneImportRunControl? runControl = null)
            => Task.FromResult(scanResult);
    }
}
