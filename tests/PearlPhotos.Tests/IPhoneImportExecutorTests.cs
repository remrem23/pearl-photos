using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class IPhoneImportExecutorTests
{
    [Theory]
    [InlineData(IPhoneImportErrorCodes.DeviceLocked, IPhoneImportRecoveryActionCodes.UnlockIPhone)]
    [InlineData(IPhoneImportErrorCodes.DeviceNotTrusted, IPhoneImportRecoveryActionCodes.TrustThisComputer)]
    [InlineData(IPhoneImportErrorCodes.DeviceDisconnected, IPhoneImportRecoveryActionCodes.ReconnectCable)]
    [InlineData(IPhoneImportErrorCodes.PossiblyInICloud, IPhoneImportRecoveryActionCodes.KeepOriginalsDownloaded)]
    [InlineData(IPhoneImportErrorCodes.UnsupportedCodec, IPhoneImportRecoveryActionCodes.UnsupportedFormat)]
    [InlineData(IPhoneImportErrorCodes.Unknown, IPhoneImportRecoveryActionCodes.TryAgain)]
    public void Error_advisor_maps_recovery_actions(string errorCode, string expectedActionCode)
    {
        var actions = IPhoneImportErrorAdvisor.GetRecoveryActions(errorCode);

        Assert.Contains(actions, action => action.Code == expectedActionCode);
        Assert.All(actions, action => Assert.False(string.IsNullOrWhiteSpace(action.Message)));
    }

    [Fact]
    public async Task ExecuteAsync_imports_iphone_item_through_staging_and_preserves_source()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await CreateIPhoneSessionAsync(paths, ("IMG_0001.JPG", "device://IMG_0001.JPG"));
            var transfer = new FakeIPhoneMediaTransferService()
                .WithBytes("device://IMG_0001.JPG", "iphone photo bytes"u8.ToArray());
            var executor = new IPhoneImportExecutor(transferService: transfer);
            var options = WithDestination(paths, out var destination);

            var result = await executor.ExecuteAsync(paths, sessionId, options);

            Assert.Equal(1, result.TotalItems);
            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(0, result.SkippedDuplicates);
            Assert.Equal(0, result.FailedCount);
            Assert.Single(result.ImportedAssetIds);
            Assert.True(transfer.SourceStillAvailable("device://IMG_0001.JPG"));

            var assets = await new AssetRepository(paths).ListAsync();
            var asset = Assert.Single(assets);
            Assert.Equal("IMG_0001.JPG", asset.OriginalFilename);
            Assert.StartsWith("LibraryFolders/", asset.LibraryPath, StringComparison.Ordinal);
            Assert.Equal(asset.StorageFolderId, asset.LibraryPath.Split('/')[1]);
            Assert.Equal(LibraryFolderKind.IPhoneImportDestination, asset.StorageFolderKind);
            var absoluteOriginal = AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset);
            Assert.StartsWith(destination, absoluteOriginal, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(absoluteOriginal));
            Assert.Equal(1, await CountRowsAsync(paths, "asset_hashes"));
            Assert.Equal(1, await CountRowsAsync(paths, "thumbnail_status"));
            Assert.Equal(2, await CountRowsAsync(paths, "jobs"));
            Assert.DoesNotContain(await new JobRepository(paths).ListRecentAsync(), job => JobTypes.IsRetired(job.JobType));
            Assert.Equal(1, CountFiles(paths.Sidecars, "*.json"));
            Assert.Equal(1, CountFiles(destination, "*"));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));

            var item = Assert.Single(await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId));
            Assert.Equal(ImportItemStatus.Imported, item.Status);
            Assert.Equal(asset.Id, item.AssetId);

            var events = await new DiagnosticService().ListRecentAsync(paths, 100);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneImportStarted);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneTransferCompleted);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneAssetCreated);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneImportCompleted);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ExecuteAsync_transfers_only_explicitly_selected_items()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await CreateIPhoneSessionAsync(
                paths,
                ("IMG_SELECTED.JPG", "device://selected.JPG"),
                ("IMG_UNSELECTED.JPG", "device://unselected.JPG"));
            var itemRepository = new ImportSessionItemRepository(paths);
            var items = await itemRepository.ListBySessionIdAsync(sessionId);
            var selected = items.Single(item => item.SourceName == "IMG_SELECTED.JPG");
            var unselected = items.Single(item => item.SourceName == "IMG_UNSELECTED.JPG");
            await itemRepository.SetSelectionAsync(sessionId, unselected.Id, selected: false);
            var transfer = new FakeIPhoneMediaTransferService()
                .WithBytes("device://selected.JPG", "selected bytes"u8.ToArray())
                .WithBytes("device://unselected.JPG", "unselected bytes"u8.ToArray());
            var options = WithDestination(paths, out var destination);
            var request = new IPhoneImportRequest(
                sessionId,
                [selected.Id],
                options,
                ConfirmedDestinationFolderPath: destination,
                ConfirmedSkipExactDuplicates: options.SkipExactDuplicates);

            var result = await new IPhoneImportExecutor(transferService: transfer).ExecuteAsync(paths, request);

            Assert.Equal(1, result.TotalItems);
            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(["device://selected.JPG"], transfer.TransferredSources);
            var persisted = await itemRepository.ListBySessionIdAsync(sessionId);
            Assert.Equal(ImportItemStatus.Imported, persisted.Single(item => item.Id == selected.Id).Status);
            Assert.Equal(ImportItemStatus.Pending, persisted.Single(item => item.Id == unselected.Id).Status);
            Assert.Equal(1, CountFiles(destination, "*"));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ExecuteAsync_skips_exact_duplicate_when_option_enabled()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var bytes = "duplicate iphone bytes"u8.ToArray();
            var executor = new IPhoneImportExecutor(transferService: new FakeIPhoneMediaTransferService()
                .WithBytes("device://first.JPG", bytes)
                .WithBytes("device://second.JPG", bytes));
            var options = WithDestination(paths, out var destination);

            var firstSession = await CreateIPhoneSessionAsync(paths, ("IMG_0001.JPG", "device://first.JPG"));
            var first = await executor.ExecuteAsync(paths, firstSession, options);
            var jobsAfterFirst = await CountRowsAsync(paths, "jobs");
            var secondSession = await CreateIPhoneSessionAsync(paths, ("IMG_0001.JPG", "device://second.JPG"));
            var second = await executor.ExecuteAsync(paths, secondSession, options);

            Assert.Equal(1, first.ImportedCount);
            Assert.Equal(0, first.SkippedDuplicates);
            Assert.Equal(0, second.ImportedCount);
            Assert.Equal(1, second.SkippedDuplicates);
            Assert.Equal(1, await new AssetRepository(paths).CountAsync());
            Assert.Equal(1, await CountRowsAsync(paths, "asset_hashes"));
            Assert.Equal(jobsAfterFirst, await CountRowsAsync(paths, "jobs"));
            Assert.Equal(1, CountFiles(destination, "*"));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));

            var duplicateItem = Assert.Single(await new ImportSessionItemRepository(paths).ListBySessionIdAsync(secondSession));
            Assert.Equal(ImportItemStatus.SkippedDuplicate, duplicateItem.Status);
            Assert.False(string.IsNullOrWhiteSpace(duplicateItem.AssetId));

            var events = await new DiagnosticService().ListRecentAsync(paths, 100);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneDuplicateSkipped);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ExecuteAsync_allows_exact_duplicate_when_option_disabled()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var bytes = "allowed duplicate iphone bytes"u8.ToArray();
            var executor = new IPhoneImportExecutor(transferService: new FakeIPhoneMediaTransferService()
                .WithBytes("device://first.JPG", bytes)
                .WithBytes("device://second.JPG", bytes));
            var skipOptions = WithDestination(paths, out var destination);
            var allowOptions = skipOptions with { SkipExactDuplicates = false };

            var firstSession = await CreateIPhoneSessionAsync(paths, ("IMG_1001.JPG", "device://first.JPG"));
            await executor.ExecuteAsync(paths, firstSession, skipOptions);
            var secondSession = await CreateIPhoneSessionAsync(paths, ("IMG_1001.JPG", "device://second.JPG"));
            var second = await executor.ExecuteAsync(
                paths,
                secondSession,
                allowOptions);

            Assert.Equal(1, second.ImportedCount);
            Assert.Equal(1, second.ImportedDuplicatesCount);
            Assert.False(second.SkipExactDuplicates);
            Assert.Equal(2, await new AssetRepository(paths).CountAsync());
            Assert.Equal(2, await CountRowsAsync(paths, "asset_hashes"));
            Assert.Equal(2, CountFiles(destination, "*"));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Equal(2, CountFiles(paths.Sidecars, "*.json"));
            Assert.Equal(4, await CountRowsAsync(paths, "jobs"));

            var hash = await new FileHashService().ComputeSha256Async(Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories).First());
            var matches = await new AssetHashRepository(paths).FindAssetsByHashAsync(FolderImportExecutor.Sha256HashType, hash);
            Assert.Equal(2, matches.Count);

            var events = await new DiagnosticService().ListRecentAsync(paths, 100);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneDuplicateAllowed);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ExecuteAsync_stops_at_a_disconnect_without_asset_or_original()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var transfer = new FakeIPhoneMediaTransferService()
                .WithBytes("device://ok.JPG", "ok bytes"u8.ToArray())
                .WithFailure("device://missing.JPG", IPhoneTransferErrorCodes.DeviceDisconnected, "The iPhone disconnected.");
            var sessionId = await CreateIPhoneSessionAsync(
                paths,
                ("IMG_OK.JPG", "device://ok.JPG"),
                ("IMG_PULLED.JPG", "device://missing.JPG"));
            var executor = new IPhoneImportExecutor(transferService: transfer);
            var options = WithDestination(paths, out var destination);

            var result = await executor.ExecuteAsync(paths, sessionId, options);

            Assert.Equal(2, result.TotalItems);
            Assert.Equal(1, result.ImportedCount);
            Assert.Equal(0, result.FailedCount);
            Assert.True(result.Stopped);
            Assert.Equal(IPhoneImportStopReasons.DeviceDisconnected, result.StopReason);
            Assert.Equal(1, result.NotStartedCount);
            Assert.Empty(result.Errors);
            Assert.Equal(1, await new AssetRepository(paths).CountAsync());
            Assert.Equal(1, CountFiles(destination, "*"));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));

            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId);
            Assert.Contains(items, item => item.SourceName == "IMG_OK.JPG" && item.Status == ImportItemStatus.Imported);
            Assert.Contains(items, item =>
                item.SourceName == "IMG_PULLED.JPG"
                && item.Status == ImportItemStatus.Pending
                && item.ErrorCode is null);

            var events = await new DiagnosticService().ListRecentAsync(paths, 100);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneDeviceDisconnectedDuringTransfer);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Theory]
    [InlineData(IPhoneImportErrorCodes.AccessDenied, IPhoneImportStopReasons.DeviceLocked)]
    [InlineData(IPhoneImportErrorCodes.DeviceNotTrusted, IPhoneImportStopReasons.DeviceLocked)]
    [InlineData(IPhoneImportErrorCodes.DeviceDisconnected, IPhoneImportStopReasons.DeviceDisconnected)]
    public async Task ExecuteAsync_stops_when_the_iphone_is_lost_and_leaves_the_item_for_later(string errorCode, string stopReason)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var transfer = new FakeIPhoneMediaTransferService()
                .WithFailure("device://failure.JPG", errorCode, $"Fake {errorCode} failure.");
            var sessionId = await CreateIPhoneSessionAsync(paths, ("IMG_FAIL.JPG", "device://failure.JPG"));
            var executor = new IPhoneImportExecutor(transferService: transfer);
            var options = WithDestination(paths, out var destination);

            var result = await executor.ExecuteAsync(paths, sessionId, options);

            // T58: a lost or locked iPhone isn't a failure of this item: the import stops and the item waits for a reconnect.
            Assert.True(result.Stopped);
            Assert.Equal(stopReason, result.StopReason);
            Assert.Equal(0, result.ImportedCount);
            Assert.Equal(0, result.FailedCount);
            Assert.Equal(1, result.NotStartedCount);
            Assert.Empty(result.ItemResults ?? []);
            Assert.Equal(ImportItemStatus.Pending, Assert.Single(await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId)).Status);
            Assert.Equal(0, await new AssetRepository(paths).CountAsync());
            Assert.Equal(0, CountFiles(destination, "*"));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Theory]
    [InlineData(IPhoneImportErrorCodes.FileUnavailable, IPhoneImportItemStatus.Failed, 0, 0, 0)]
    [InlineData(IPhoneImportErrorCodes.PossiblyInICloud, IPhoneImportItemStatus.PossiblyInICloud, 0, 1, 0)]
    [InlineData(IPhoneImportErrorCodes.UnsupportedBackend, IPhoneImportItemStatus.Unsupported, 0, 0, 0)]
    public async Task ExecuteAsync_reports_failure_modes_without_creating_assets(
        string errorCode,
        IPhoneImportItemStatus expectedStatus,
        int expectedAccessDeniedCount,
        int expectedICloudCount,
        int expectedDisconnectedCount)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var transfer = new FakeIPhoneMediaTransferService()
                .WithFailure("device://failure.JPG", errorCode, $"Fake {errorCode} failure.");
            var sessionId = await CreateIPhoneSessionAsync(paths, ("IMG_FAIL.JPG", "device://failure.JPG"));
            var executor = new IPhoneImportExecutor(transferService: transfer);
            var options = WithDestination(paths, out var destination);

            var result = await executor.ExecuteAsync(paths, sessionId, options);

            Assert.Equal(0, result.ImportedCount);
            Assert.Equal(1, result.FailedCount);
            Assert.Equal(expectedAccessDeniedCount, result.AccessDeniedCount);
            Assert.Equal(expectedICloudCount, result.PossiblyICloudCount);
            Assert.Equal(expectedDisconnectedCount, result.DeviceDisconnectedCount);
            if (expectedStatus == IPhoneImportItemStatus.Unsupported)
            {
                Assert.Equal(1, result.UnsupportedCount);
            }

            var itemResult = Assert.Single(result.ItemResults ?? []);
            Assert.Equal(expectedStatus, itemResult.Status);
            Assert.Equal(errorCode, itemResult.ErrorCode);
            Assert.True(itemResult.StagingCleanedUp);
            Assert.NotEmpty(itemResult.RecoveryActions ?? []);
            Assert.Equal(0, await new AssetRepository(paths).CountAsync());
            Assert.Equal(0, CountFiles(paths.Originals, "*"));
            Assert.Equal(0, CountFiles(destination, "*"));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));

            var events = await new DiagnosticService().ListRecentAsync(paths, 100);
            Assert.DoesNotContain(events, item => item.Message.Contains("device://failure", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Theory]
    [InlineData("empty", IPhoneImportErrorCodes.StagedFileEmpty)]
    [InlineData("mismatch", IPhoneImportErrorCodes.StagedFileSizeMismatch)]
    public async Task ExecuteAsync_rejects_unverified_staged_files_without_asset(string mode, string expectedErrorCode)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var transfer = mode == "empty"
                ? new FakeIPhoneMediaTransferService().WithBytes("device://bad.JPG", [])
                : new FakeIPhoneMediaTransferService().WithBytes("device://bad.JPG", "short"u8.ToArray(), expectedBytes: 100);
            var sessionId = await CreateIPhoneSessionAsync(paths, ("IMG_BAD.JPG", "device://bad.JPG"));
            var executor = new IPhoneImportExecutor(transferService: transfer);
            var options = WithDestination(paths, out var destination);

            var result = await executor.ExecuteAsync(paths, sessionId, options);

            Assert.Equal(1, result.FailedCount);
            var itemResult = Assert.Single(result.ItemResults ?? []);
            Assert.Equal(expectedErrorCode, itemResult.ErrorCode);
            Assert.Equal(IPhoneImportItemStatus.Failed, itemResult.Status);
            Assert.True(itemResult.StagingCleanedUp);
            Assert.Equal(0, await new AssetRepository(paths).CountAsync());
            Assert.Equal(0, CountFiles(paths.Originals, "*"));
            Assert.Equal(0, CountFiles(destination, "*"));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ExecuteAsync_requires_destination_folder_for_pending_iphone_items()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await CreateIPhoneSessionAsync(paths, ("IMG_0001.JPG", "device://IMG_0001.JPG"));
            var executor = new IPhoneImportExecutor(transferService: new FakeIPhoneMediaTransferService()
                .WithBytes("device://IMG_0001.JPG", "iphone photo bytes"u8.ToArray()));

            var exception = await Assert.ThrowsAsync<IPhoneImportGateException>(() =>
                executor.ExecuteAsync(paths, sessionId, ImportOptions.Default));

            Assert.Contains("Choose an explicit iPhone import destination folder", exception.Message);
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task ScanPlanAndExecuteAsync_returns_clean_no_device_result_without_copying_files()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var executor = new IPhoneImportExecutor(
                scanner: new FakeIPhoneMediaScanner(IPhoneMediaScanResult.NoDevice(DateTimeOffset.UtcNow)),
                transferService: new FakeIPhoneMediaTransferService());

            var result = await executor.ScanPlanAndExecuteAsync(paths, ImportOptions.Default);

            Assert.Equal("-", result.SessionId);
            Assert.Equal(0, result.TotalItems);
            Assert.Equal(0, result.ImportedCount);
            Assert.Contains("No iPhone detected", result.UserMessage);
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            Assert.Equal(0, await new AssetRepository(paths).CountAsync());
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Cli_import_iphone_flags_are_validated_without_touching_real_device()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var missingSession = await CaptureConsoleAsync(() => PearlPhotos.App.Program.Main(["--import-iphone", root, "--session", "missing-session", "--timeout-seconds", "2"]));
            var conflict = await CaptureConsoleAsync(() => PearlPhotos.App.Program.Main(["--import-iphone", root, "--skip-duplicates", "--allow-duplicates"]));
            var badTimeout = await CaptureConsoleAsync(() => PearlPhotos.App.Program.Main(["--import-iphone", root, "--timeout-seconds", "0"]));
            var paths = LibraryPaths.FromRoot(root);

            Assert.Equal(1, missingSession.ExitCode);
            Assert.Contains("scan session no longer exists", missingSession.StandardError);
            Assert.Equal(2, conflict.ExitCode);
            Assert.Contains("Use either --skip-duplicates or --allow-duplicates, not both.", conflict.StandardError);
            Assert.Equal(2, badTimeout.ExitCode);
            Assert.Contains("--timeout-seconds requires a positive integer", badTimeout.StandardError);
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Imported_Live_Photo_keeps_both_originals_and_shows_as_one_logical_asset()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var fixtures = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var id = LivePhotoFixtures.NewIdentifier();
            LivePhotoFixtures.CreateStill(Path.Combine(fixtures, "IMG_9001.jpg"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(fixtures, "IMG_9001.MOV"), id);
            var sessionId = await CreateIPhoneSessionAsync(
                paths,
                ("IMG_9001.JPG", "device://IMG_9001.JPG"),
                ("IMG_9001.MOV", "device://IMG_9001.MOV"));
            var transfer = new FakeIPhoneMediaTransferService()
                .WithBytes("device://IMG_9001.JPG", await File.ReadAllBytesAsync(Path.Combine(fixtures, "IMG_9001.jpg")))
                .WithBytes("device://IMG_9001.MOV", await File.ReadAllBytesAsync(Path.Combine(fixtures, "IMG_9001.MOV")));
            var options = WithDestination(paths, out var destination);

            var result = await new IPhoneImportExecutor(transferService: transfer).ExecuteAsync(paths, sessionId, options);
            await new LivePhotoLinker().LinkAsync(paths);

            Assert.Equal(2, result.ImportedCount);
            Assert.Equal(2, CountFiles(destination, "*"));
            Assert.True(transfer.SourceStillAvailable("device://IMG_9001.MOV"));
            var asset = Assert.Single(await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 100)));
            Assert.True(asset.IsLivePhoto);
            Assert.Equal("IMG_9001.JPG", asset.OriginalFilename);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(fixtures);
        }
    }

    [Fact]
    public async Task Importing_only_the_Live_Photo_still_does_not_transfer_its_movie()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var fixtures = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var id = LivePhotoFixtures.NewIdentifier();
            LivePhotoFixtures.CreateStill(Path.Combine(fixtures, "still.jpg"), id);
            LivePhotoFixtures.CreateMotion(Path.Combine(fixtures, "motion.mov"), id);
            var sessionId = await CreateIPhoneSessionAsync(
                paths,
                ("IMG_9002.JPG", "device://IMG_9002.JPG"),
                ("IMG_9002.MOV", "device://IMG_9002.MOV"));
            var items = await new ImportSessionItemRepository(paths).ListBySessionIdAsync(sessionId);
            var still = items.Single(item => item.SourceName == "IMG_9002.JPG");
            var transfer = new FakeIPhoneMediaTransferService()
                .WithBytes("device://IMG_9002.JPG", await File.ReadAllBytesAsync(Path.Combine(fixtures, "still.jpg")))
                .WithBytes("device://IMG_9002.MOV", await File.ReadAllBytesAsync(Path.Combine(fixtures, "motion.mov")));
            var options = WithDestination(paths, out _);
            var request = new IPhoneImportRequest(sessionId, [still.Id], options, ConfirmedDestinationFolderPath: options.DestinationFolderPath, ConfirmedSkipExactDuplicates: options.SkipExactDuplicates);

            await new IPhoneImportExecutor(transferService: transfer).ExecuteAsync(paths, request);
            await new LivePhotoLinker().LinkAsync(paths);

            Assert.Equal(["device://IMG_9002.JPG"], transfer.TransferredSources);
            var asset = Assert.Single(await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 100)));
            Assert.False(asset.IsLivePhoto);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(fixtures);
        }
    }

    private static async Task<string> CreateIPhoneSessionAsync(
        LibraryPaths paths,
        params (string Filename, string SourcePath)[] items)
    {
        var session = new ImportSession(
            Id: AssetId.New().Value,
            SourceType: ImportSourceType.IPhone.ToString(),
            Status: ImportSessionStatus.Pending,
            StartedAtUtc: DateTimeOffset.UtcNow,
            SourceName: "Test iPhone",
            SourcePath: "redacted-test-device",
            TotalFound: items.Length,
            ScanStatus: IPhoneMediaScanStatuses.Completed,
            ScanTerminationReason: IPhoneScanTerminationReasons.Exhausted,
            ScanBackend: "FakeWPD",
            IsActionable: true);
        await new ImportSessionRepository(paths).AddAsync(session);

        var itemRepository = new ImportSessionItemRepository(paths);
        foreach (var item in items)
        {
            await itemRepository.AddAsync(new ImportSessionItem(
                Id: AssetId.New().Value,
                SessionId: session.Id,
                SourceName: item.Filename,
                Status: ImportItemStatus.Pending,
                SourcePath: item.SourcePath,
                IsSelected: true,
                SelectedAtUtc: DateTimeOffset.UtcNow,
                PlanningStatus: IPhoneMediaPlanningStatus.New.ToString(),
                MediaType: MediaType.Photo.ToString(),
                AccessStatus: IPhoneMediaAccessStatus.Readable.ToString()));
        }

        return session.Id;
    }

    private static int CountFiles(string path, string searchPattern)
        => Directory.Exists(path) ? Directory.EnumerateFiles(path, searchPattern, SearchOption.AllDirectories).Count() : 0;

    private static ImportOptions WithDestination(LibraryPaths paths, out string destination, ImportOptions? options = null)
    {
        destination = TestLibraryFactory.CreateIPhoneDestination(paths);
        Directory.CreateDirectory(destination);
        return (options ?? ImportOptions.Default) with { DestinationFolderPath = destination };
    }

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

    private sealed class FakeIPhoneMediaScanner : IIPhoneMediaScanner
    {
        private readonly IPhoneMediaScanResult result;

        public FakeIPhoneMediaScanner(IPhoneMediaScanResult result)
        {
            this.result = result;
        }

        public Task<IPhoneMediaScanResult> ScanAsync(
            LibraryPaths libraryPaths,
            IPhoneDeviceView device,
            CancellationToken cancellationToken = default)
        {
            _ = libraryPaths;
            _ = device;
            return Task.FromResult(result);
        }

        public Task<IPhoneMediaScanResult> ScanFirstAvailableAsync(
            LibraryPaths libraryPaths,
            CancellationToken cancellationToken = default)
        {
            _ = libraryPaths;
            return Task.FromResult(result);
        }
    }

    internal sealed class FakeIPhoneMediaTransferService : IIPhoneMediaTransferService
    {
        private readonly Dictionary<string, byte[]> sources = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> expectedSizes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Code, string Message)> failures = new(StringComparer.OrdinalIgnoreCase);

        public List<string> TransferredSources { get; } = [];

        public FakeIPhoneMediaTransferService WithBytes(string sourcePath, byte[] bytes, long? expectedBytes = null)
        {
            sources[sourcePath] = bytes.ToArray();
            if (expectedBytes is { } expected)
            {
                expectedSizes[sourcePath] = expected;
            }

            return this;
        }

        public FakeIPhoneMediaTransferService WithFailure(string sourcePath, string errorCode, string message)
        {
            failures[sourcePath] = (errorCode, message);
            return this;
        }

        public bool SourceStillAvailable(string sourcePath)
            => sources.ContainsKey(sourcePath) || failures.ContainsKey(sourcePath);

        public async Task<IPhoneTransferResult> TransferToStagingAsync(
            LibraryPaths libraryPaths,
            IPhoneMediaCandidate candidate,
            string importSessionId,
            CancellationToken cancellationToken = default)
        {
            var started = DateTimeOffset.UtcNow;
            if (candidate.SourcePath is null)
            {
                return new IPhoneTransferResult(
                    candidate.CandidateId,
                    Success: false,
                    StagingPath: null,
                    BytesExpected: null,
                    BytesWritten: 0,
                    StartedAtUtc: started,
                    FinishedAtUtc: DateTimeOffset.UtcNow,
                    ErrorCode: IPhoneTransferErrorCodes.SourceUnavailable,
                    ErrorMessage: "Fake source was unavailable.");
            }

            TransferredSources.Add(candidate.SourcePath);

            if (failures.TryGetValue(candidate.SourcePath, out var failure))
            {
                return new IPhoneTransferResult(
                    candidate.CandidateId,
                    Success: false,
                    StagingPath: null,
                    BytesExpected: null,
                    BytesWritten: 0,
                    StartedAtUtc: started,
                    FinishedAtUtc: DateTimeOffset.UtcNow,
                    ErrorCode: failure.Code,
                    ErrorMessage: failure.Message);
            }

            if (!sources.TryGetValue(candidate.SourcePath, out var bytes))
            {
                return new IPhoneTransferResult(
                    candidate.CandidateId,
                    Success: false,
                    StagingPath: null,
                    BytesExpected: null,
                    BytesWritten: 0,
                    StartedAtUtc: started,
                    FinishedAtUtc: DateTimeOffset.UtcNow,
                    ErrorCode: IPhoneTransferErrorCodes.SourceUnavailable,
                    ErrorMessage: "Fake source was unavailable.");
            }

            var stagingPath = new StagingPathService().GetCandidateStagingPath(libraryPaths, importSessionId, candidate.CandidateId, candidate.Extension);
            Directory.CreateDirectory(Path.GetDirectoryName(stagingPath)!);
            await File.WriteAllBytesAsync(stagingPath, bytes, cancellationToken);
            var expectedBytes = expectedSizes.TryGetValue(candidate.SourcePath, out var expected)
                ? expected
                : bytes.LongLength;
            return new IPhoneTransferResult(
                candidate.CandidateId,
                Success: true,
                StagingPath: stagingPath,
                BytesExpected: expectedBytes,
                BytesWritten: bytes.LongLength,
                StartedAtUtc: started,
                FinishedAtUtc: DateTimeOffset.UtcNow);
        }
    }
}
