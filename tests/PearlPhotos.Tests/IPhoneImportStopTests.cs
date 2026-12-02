using System.Text.Json;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Stop and progress for the iPhone import (T32b): Stop ends the import after the item being copied (which is kept),
/// the rest stay planned, and the session ends as Cancelled with its counts. The isolated helper carries progress and
/// Stop through two files next to its request; the helper refuses files anywhere else.
/// </summary>
public sealed class IPhoneImportStopTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    [Fact]
    public async Task Stop_finishes_the_current_item_keeps_what_was_copied_and_closes_the_session_as_stopped()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await CreateSessionAsync(paths, "IMG_0001.JPG", "IMG_0002.JPG", "IMG_0003.JPG");
            using var stop = new CancellationTokenSource();
            var reports = new List<IPhoneImportProgress>();
            // Stop is pressed while the second item is being copied.
            var transfer = new BytesTransferService(onTransfer: name =>
            {
                if (name == "IMG_0002.JPG")
                {
                    stop.Cancel();
                }
            });
            var destination = TestLibraryFactory.CreateIPhoneDestination(paths);
            Directory.CreateDirectory(destination);
            var options = ImportOptions.Default with { DestinationFolderPath = destination };
            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId);
            var request = new IPhoneImportRequest(
                sessionId,
                items.Select(item => item.Id).ToArray(),
                options,
                ConfirmedDestinationFolderPath: destination,
                ConfirmedSkipExactDuplicates: options.SkipExactDuplicates,
                RunControl: new IPhoneImportRunControl
                {
                    Progress = new CallbackProgress<IPhoneImportProgress>(reports.Add),
                    StopToken = stop.Token
                });

            var result = await new IPhoneImportExecutor(transferService: transfer).ExecuteAsync(paths, request);

            Assert.True(result.Stopped);
            Assert.Equal(2, result.ImportedCount);
            Assert.Equal(1, result.NotStartedCount);
            Assert.Equal(["IMG_0001.JPG", "IMG_0002.JPG"], transfer.Transferred);
            Assert.Equal(2, Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).Count());

            // Progress: once before the first item, then after each item, with the file each one became.
            Assert.Equal([0, 1, 2], reports.Select(report => report.Processed));
            Assert.All(reports, report => Assert.Equal(3, report.Total));
            Assert.All(reports.Skip(1), report => Assert.True(File.Exists(report.LastDestinationPath)));
            Assert.Equal(IPhoneImportItemStatus.Imported, reports[^1].LastStatus);

            var session = await new ImportSessionRepository(paths).GetByIdAsync(sessionId);
            Assert.Equal(ImportSessionStatus.Cancelled, session!.Status);
            Assert.Equal(2, session.ImportedCount);
            var after = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId);
            Assert.Equal(ImportItemStatus.Pending, after.Single(item => item.SourceName == "IMG_0003.JPG").Status);
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Without_stop_the_import_completes_and_reports_every_item()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await CreateSessionAsync(paths, "IMG_0001.JPG", "IMG_0002.JPG");
            var reports = new List<IPhoneImportProgress>();
            var destination = TestLibraryFactory.CreateIPhoneDestination(paths);
            Directory.CreateDirectory(destination);
            var options = ImportOptions.Default with { DestinationFolderPath = destination };
            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId);
            var request = new IPhoneImportRequest(
                sessionId,
                items.Select(item => item.Id).ToArray(),
                options,
                ConfirmedDestinationFolderPath: destination,
                ConfirmedSkipExactDuplicates: true,
                RunControl: new IPhoneImportRunControl { Progress = new CallbackProgress<IPhoneImportProgress>(reports.Add) });

            var result = await new IPhoneImportExecutor(transferService: new BytesTransferService()).ExecuteAsync(paths, request);

            Assert.False(result.Stopped);
            Assert.Equal(0, result.NotStartedCount);
            Assert.Equal(2, result.ImportedCount);
            Assert.Equal([0, 1, 2], reports.Select(report => report.Processed));
            Assert.Equal(ImportSessionStatus.Completed, (await new ImportSessionRepository(paths).GetByIdAsync(sessionId))!.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Helper_transport_passes_progress_and_writes_the_stop_file_then_cleans_up()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            using var stop = new CancellationTokenSource();
            var reports = new List<IPhoneImportProgress>();
            var runner = new StoppableHelperRunner();
            var service = new IPhoneWpdHelperProcessService(CreateFakeCli(root), runner);
            var control = new IPhoneImportRunControl
            {
                Progress = new CallbackProgress<IPhoneImportProgress>(progress =>
                {
                    lock (reports)
                    {
                        reports.Add(progress);
                    }

                    if (progress.Processed >= 1)
                    {
                        stop.Cancel();
                    }
                }),
                StopToken = stop.Token
            };

            var result = await service.ImportAsync(
                root,
                "session-1",
                ["item-a", "item-b", "item-c"],
                ImportOptions.Default with { DestinationFolderPath = Path.Combine(root, "destination") },
                cancellationToken: CancellationToken.None,
                runControl: control);

            var request = runner.Request!;
            Assert.NotNull(request.ProgressFilePath);
            Assert.NotNull(request.StopFilePath);
            Assert.True(IPhoneImportProgressFile.IsBesideRequest(runner.RequestPath!, request.ProgressFilePath));
            Assert.True(IPhoneImportProgressFile.IsBesideRequest(runner.RequestPath!, request.StopFilePath));
            Assert.True(runner.SawStopFile);
            Assert.True(result.ImportReport!.Stopped);
            Assert.Equal(2, result.ImportReport.NotStartedCount);
            lock (reports)
            {
                Assert.Contains(reports, report => report.Processed == 1 && report.LastFilename == "IMG_0001.JPG");
            }

            Assert.False(File.Exists(runner.RequestPath));
            Assert.False(File.Exists(request.ProgressFilePath));
            Assert.False(File.Exists(request.StopFilePath));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Without_a_run_control_the_helper_request_has_no_progress_or_stop_file()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var runner = new StoppableHelperRunner();
            var service = new IPhoneWpdHelperProcessService(CreateFakeCli(root), runner);

            await service.ImportAsync(root, "session-1", ["item-a"], ImportOptions.Default with { DestinationFolderPath = root });

            Assert.Null(runner.Request!.ProgressFilePath);
            Assert.Null(runner.Request.StopFilePath);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("same", true)]
    [InlineData("other", false)]
    [InlineData("relative", false)]
    public void The_helper_accepts_progress_and_stop_files_only_next_to_its_request(string? where, bool accepted)
    {
        var requestPath = Path.Combine(Path.GetTempPath(), "PearlPhotos", "IPhoneHelperRequests", "iphone-import-x.json");
        var path = where switch
        {
            null => null,
            "same" => Path.Combine(Path.GetDirectoryName(requestPath)!, "iphone-import-x.stop"),
            "other" => Path.Combine(Path.GetTempPath(), "elsewhere", "iphone-import-x.stop"),
            _ => "iphone-import-x.stop"
        };

        Assert.Equal(accepted, IPhoneImportProgressFile.IsBesideRequest(requestPath, path));
    }

    [Fact]
    public async Task Actual_cli_refuses_a_request_whose_progress_file_is_elsewhere_without_device_access()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var requestPath = Path.Combine(root, "requests", "request.json");
        try
        {
            await IPhoneHelperImportRequestFile.WriteAsync(
                requestPath,
                new IPhoneHelperImportRequest(
                    IPhoneHelperImportRequest.CurrentSchemaVersion,
                    "session-x",
                    ["item-a"],
                    ImportOptions.Default with { DestinationFolderPath = Path.Combine(root, "destination") },
                    AllowPartialScan: false,
                    Limit: null,
                    TimeoutSeconds: 45,
                    ProgressFilePath: Path.Combine(root, "elsewhere", "progress.json")));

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
            process.StartInfo.ArgumentList.Add("--import-iphone-json");
            process.StartInfo.ArgumentList.Add(Path.Combine(root, "library"));
            process.StartInfo.ArgumentList.Add("--request-file");
            process.StartInfo.ArgumentList.Add(requestPath);
            process.Start();
            var stdout = await process.StandardOutput.ReadToEndAsync();
            await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.Equal(2, process.ExitCode);
            using var json = JsonDocument.Parse(stdout);
            Assert.False(json.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("InvalidRequestFile", json.RootElement.GetProperty("error_code").GetString());
            Assert.False(Directory.Exists(Path.Combine(root, "library")));
            Assert.False(Directory.Exists(Path.Combine(root, "elsewhere")));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    // T92 (T85 review, 4) -------------------------------------------------------------------------------------------

    [Trait("Category", "Slow")]
    [Theory]
    [InlineData("io")]
    [InlineData("json")]
    public async Task A_sidecar_that_cannot_be_written_leaves_the_imported_photo_Imported(string failure)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await CreateSessionAsync(paths, "IMG_0001.JPG");
            var destination = TestLibraryFactory.CreateIPhoneDestination(paths);
            Directory.CreateDirectory(destination);
            var options = ImportOptions.Default with { DestinationFolderPath = destination };
            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId);
            var request = new IPhoneImportRequest(
                sessionId,
                items.Select(item => item.Id).ToArray(),
                options,
                ConfirmedDestinationFolderPath: destination,
                ConfirmedSkipExactDuplicates: options.SkipExactDuplicates);

            var result = await new IPhoneImportExecutor(
                    transferService: new BytesTransferService(),
                    sidecarService: new FailingSidecarService(failure == "json"
                        ? new JsonException("broken sidecar")
                        : new IOException("Sidecar exists for another asset and will not be overwritten")))
                .ExecuteAsync(paths, request);

            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(0, result.FailedCount);
            var item = Assert.Single(await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId));
            Assert.Equal(ImportItemStatus.Imported, item.Status);
            Assert.NotNull(item.AssetId);
            Assert.Single(Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void A_name_whose_sidecar_was_left_behind_is_taken()
    {
        var root = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", $"t92-name-{Guid.NewGuid():N}");
        try
        {
            var paths = LibraryPaths.FromRoot(Path.Combine(root, "library"));
            var destination = Path.Combine(root, "iPhone");
            Directory.CreateDirectory(destination);
            var folder = new LibraryFolder("folder-1", "iPhone", destination, LibraryFolderKind.IPhoneImportDestination, IsActive: true,
                IsDefaultImportDestination: true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            // The photo was deleted in Explorer; its sidecar stayed.
            var stale = Path.Combine(paths.Root, LibraryPaths.SidecarsRelativePath, "LibraryFolders", "folder-1", "IMG_0001.JPG.json");
            Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
            File.WriteAllText(stale, "{}");

            var layout = new AssetFileLayoutService().PlanOriginalPathInFolder(paths, folder, AssetId.New(), "IMG_0001.JPG", null, DateTimeOffset.UtcNow);

            Assert.Equal("IMG_0001_01.JPG", layout.LibraryFilename);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class FailingSidecarService(Exception failure) : IAssetSidecarService
    {
        public Task WriteAsync(AssetFileLayout layout, AssetSidecar sidecar, CancellationToken cancellationToken = default) => Task.FromException(failure);

        public Task<AssetSidecar?> ReadAsync(string sidecarPath, CancellationToken cancellationToken = default) => Task.FromResult<AssetSidecar?>(null);

        public Task<bool> ExistsAsync(string sidecarPath, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private static async Task<string> CreateSessionAsync(LibraryPaths paths, params string[] filenames)
    {
        var session = new ImportSession(
            Id: AssetId.New().Value,
            SourceType: ImportSourceType.IPhone.ToString(),
            Status: ImportSessionStatus.Pending,
            StartedAtUtc: DateTimeOffset.UtcNow,
            SourceName: "Test iPhone",
            SourcePath: "redacted-test-device",
            TotalFound: filenames.Length,
            ScanStatus: IPhoneMediaScanStatuses.Completed,
            ScanTerminationReason: IPhoneScanTerminationReasons.Exhausted,
            ScanBackend: "FakeWPD",
            IsActionable: true);
        await new ImportSessionRepository(paths).AddAsync(session);
        var repository = new ImportSessionItemRepository(paths);
        var order = 0;
        foreach (var filename in filenames)
        {
            await repository.AddAsync(new ImportSessionItem(
                Id: $"{++order:00}-{AssetId.New().Value}",
                SessionId: session.Id,
                SourceName: filename,
                Status: ImportItemStatus.Pending,
                SourcePath: $"device://{filename}",
                IsSelected: true,
                SelectedAtUtc: DateTimeOffset.UtcNow,
                PlanningStatus: IPhoneMediaPlanningStatus.New.ToString(),
                MediaType: MediaType.Photo.ToString(),
                AccessStatus: IPhoneMediaAccessStatus.Readable.ToString()));
        }

        return session.Id;
    }

    private static string CreateFakeCli(string root)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "PearlPhotos.App.exe");
        File.WriteAllText(path, "");
        return path;
    }

    /// <summary>Each item's bytes are its name (so every item is a new file); tells the test when an item is copied.</summary>
    private sealed class BytesTransferService(Action<string>? onTransfer = null) : IIPhoneMediaTransferService
    {
        public List<string> Transferred { get; } = [];

        public async Task<IPhoneTransferResult> TransferToStagingAsync(
            LibraryPaths libraryPaths,
            IPhoneMediaCandidate candidate,
            string importSessionId,
            CancellationToken cancellationToken = default)
        {
            Transferred.Add(candidate.OriginalFilename);
            onTransfer?.Invoke(candidate.OriginalFilename);
            var bytes = System.Text.Encoding.UTF8.GetBytes($"photo {candidate.OriginalFilename}");
            var stagingPath = new StagingPathService().GetCandidateStagingPath(libraryPaths, importSessionId, candidate.CandidateId, candidate.Extension);
            Directory.CreateDirectory(Path.GetDirectoryName(stagingPath)!);
            await File.WriteAllBytesAsync(stagingPath, bytes, cancellationToken);
            return new IPhoneTransferResult(
                candidate.CandidateId,
                Success: true,
                StagingPath: stagingPath,
                BytesExpected: bytes.LongLength,
                BytesWritten: bytes.LongLength,
                StartedAtUtc: DateTimeOffset.UtcNow,
                FinishedAtUtc: DateTimeOffset.UtcNow);
        }
    }

    /// <summary>
    /// Plays the helper: reports one item done, waits for the desktop's stop file, then answers that it stopped after
    /// that item (as the real helper's executor does).
    /// </summary>
    private sealed class StoppableHelperRunner : IIPhoneWpdHelperProcessRunner
    {
        public string? RequestPath { get; private set; }

        public IPhoneHelperImportRequest? Request { get; private set; }

        public bool SawStopFile { get; private set; }

        public async Task<IPhoneWpdHelperRawProcessResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            RequestPath = arguments[arguments.ToList().IndexOf("--request-file") + 1];
            Request = await IPhoneHelperImportRequestFile.ReadAsync(RequestPath, cancellationToken);
            if (Request.ProgressFilePath is { } progressPath && Request.StopFilePath is { } stopPath)
            {
                IPhoneImportProgressFile.Write(progressPath, new IPhoneImportProgress(3, 0, 0, 0, 0));
                IPhoneImportProgressFile.Write(progressPath, new IPhoneImportProgress(3, 1, 1, 0, 0, "IMG_0001.JPG", IPhoneImportItemStatus.Imported));
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (!File.Exists(stopPath) && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(50, cancellationToken);
                }

                SawStopFile = File.Exists(stopPath);
            }

            var report = new IPhoneWpdHelperImportReport(
                "session-1", 3, 1, 0, 0, 0, 0, 0, 0, 0, 0, true, [], [], "Stopped.",
                Stopped: SawStopFile,
                NotStartedCount: SawStopFile ? 2 : 0);
            var result = new IPhoneWpdHelperResult(
                Ok: true,
                Backend: "WPD",
                Status: IPhoneWpdHelperStatuses.Completed,
                ElapsedMs: 1,
                DeviceCount: 0,
                Devices: [],
                CandidateCount: 3,
                Candidates: [],
                Warnings: [],
                ErrorCode: null,
                ErrorMessage: null,
                DiagnosticLogPath: null,
                ImportSessionId: "session-1",
                ImportReport: report);
            return new IPhoneWpdHelperRawProcessResult(0, JsonSerializer.Serialize(result, JsonOptions), "", TimedOut: false, Killed: false);
        }
    }
}
