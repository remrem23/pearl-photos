using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class IPhoneSelectionH46Tests
{
    [Fact]
    public async Task Migration006_makes_existing_items_unselected_and_historical()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            await new LibraryManifestService().CreateManifestAsync(paths);
            var v5 = new LibraryDatabaseService(
                new SqliteConnectionFactory(),
                new DatabaseMigrationRunner([
                    new Migration001InitialSchema(),
                    new Migration002AllowDuplicateAssetHashes(),
                    new Migration003LivePhotos(),
                    new Migration004PerformanceIndexes(),
                    new Migration005LibraryFolders()
                ]));
            await v5.InitializeAsync(paths);
            await using (var connection = new SqliteConnectionFactory().CreateConnection(paths))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText =
                    """
                    INSERT INTO import_sessions(id, source_type, status, started_at_utc)
                    VALUES ('old-session', 'IPhone', 'Pending', '2026-01-01T00:00:00.0000000+00:00');
                    INSERT INTO import_session_items(id, session_id, source_name, status)
                    VALUES ('old-item', 'old-session', 'IMG_0001.JPG', 'Pending');
                    """;
                await command.ExecuteNonQueryAsync();
            }

            await new LibraryDatabaseService().InitializeAsync(paths);

            var item = await new ImportSessionItemRepository(paths).GetByIdAsync("old-item");
            var session = await new ImportSessionRepository(paths).GetByIdAsync("old-session");
            Assert.NotNull(item);
            Assert.False(item.IsSelected);
            Assert.Null(item.SelectedAtUtc);
            Assert.NotNull(session);
            Assert.False(session.IsActionable);
            Assert.Equal(LibraryDatabaseService.CurrentMigrations[^1].Version, await new LibraryDatabaseService().GetSchemaVersionAsync(paths));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Selection_repository_enforces_eligibility_and_persists_bulk_actions()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await AddSessionAsync(paths);
            await AddItemAsync(paths, sessionId, "new", IPhoneMediaPlanningStatus.New, IPhoneMediaAccessStatus.Readable);
            await AddItemAsync(paths, sessionId, "unknown", IPhoneMediaPlanningStatus.Unknown, IPhoneMediaAccessStatus.Unknown);
            await AddItemAsync(paths, sessionId, "likely", IPhoneMediaPlanningStatus.LikelyExisting, IPhoneMediaAccessStatus.Readable);
            await AddItemAsync(paths, sessionId, "unsupported", IPhoneMediaPlanningStatus.Unsupported, IPhoneMediaAccessStatus.Readable);
            await AddItemAsync(paths, sessionId, "inaccessible", IPhoneMediaPlanningStatus.New, IPhoneMediaAccessStatus.Inaccessible);
            var repository = new ImportSessionItemRepository(paths);

            Assert.All(await repository.ListBySessionIdAsync(sessionId), item => Assert.False(item.IsSelected));
            await repository.SetSelectionAsync(sessionId, "new", selected: true);
            Assert.True((await repository.GetByIdAsync("new"))!.IsSelected);
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SetSelectionAsync(sessionId, "unsupported", selected: true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SetSelectionAsync(sessionId, "inaccessible", selected: true));

            await repository.ClearSelectionAsync(sessionId);
            Assert.Equal(1, await repository.SelectEligibleAsync(sessionId, [IPhoneMediaPlanningStatus.New]));
            Assert.Equal(1, await repository.CountSelectedEligibleAsync(sessionId));
            await repository.ClearSelectionAsync(sessionId);
            Assert.Equal(2, await repository.SelectEligibleAsync(
                sessionId,
                [IPhoneMediaPlanningStatus.New, IPhoneMediaPlanningStatus.Unknown]));
            var selected = await repository.ListSelectedEligibleBySessionIdAsync(sessionId);
            Assert.Equal(["new", "unknown"], selected.Select(item => item.Id).Order().ToArray());
            await repository.ClearSelectionAsync(sessionId);
            Assert.Equal(0, await new ImportSessionItemRepository(paths).CountSelectedEligibleAsync(sessionId));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Import_gate_rejects_zero_foreign_ineligible_and_stale_selection_before_transfer()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await AddSessionAsync(paths);
            await AddItemAsync(paths, sessionId, "selected", IPhoneMediaPlanningStatus.New, IPhoneMediaAccessStatus.Readable, selected: true);
            await AddItemAsync(paths, sessionId, "unsupported", IPhoneMediaPlanningStatus.Unsupported, IPhoneMediaAccessStatus.Readable, selected: false);
            var otherSession = await AddSessionAsync(paths);
            await AddItemAsync(paths, otherSession, "foreign", IPhoneMediaPlanningStatus.New, IPhoneMediaAccessStatus.Readable, selected: true);
            var destination = TestLibraryFactory.CreateIPhoneDestination(paths);
            Directory.CreateDirectory(destination);
            var options = ImportOptions.Default with { DestinationFolderPath = destination };
            var gate = new IPhoneImportGate();

            await Assert.ThrowsAsync<IPhoneImportGateException>(() => gate.ValidateAsync(paths, Request(sessionId, [], options)));
            await Assert.ThrowsAsync<IPhoneImportGateException>(() => gate.ValidateAsync(paths, Request(sessionId, ["foreign"], options)));
            await Assert.ThrowsAsync<IPhoneImportGateException>(() => gate.ValidateAsync(paths, Request(sessionId, ["unsupported"], options)));
            await Assert.ThrowsAsync<IPhoneImportGateException>(() => gate.ValidateAsync(
                paths,
                Request(sessionId, ["selected"], options) with { ExpectedActiveSessionId = otherSession }));

            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Theory]
    [InlineData(IPhoneMediaScanStatuses.Failed, IPhoneScanTerminationReasons.EnumerationError)]
    [InlineData(IPhoneMediaScanStatuses.TimedOut, IPhoneScanTerminationReasons.TimedOut)]
    [InlineData(IPhoneMediaScanStatuses.Cancelled, IPhoneScanTerminationReasons.Cancelled)]
    public async Task Import_gate_rejects_non_importable_scan_states(string scanStatus, string terminationReason)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await AddSessionAsync(paths, scanStatus, terminationReason, actionable: false);
            await AddItemAsync(paths, sessionId, "selected", IPhoneMediaPlanningStatus.New, IPhoneMediaAccessStatus.Readable, selected: true);
            var destination = TestLibraryFactory.CreateIPhoneDestination(paths);
            Directory.CreateDirectory(destination);
            var options = ImportOptions.Default with { DestinationFolderPath = destination };

            await Assert.ThrowsAsync<IPhoneImportGateException>(() =>
                new IPhoneImportGate().ValidateAsync(paths, Request(sessionId, ["selected"], options)));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Partial_scan_requires_persisted_acknowledgement_and_explicit_request_acknowledgement()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await AddSessionAsync(
                paths,
                IPhoneMediaScanStatuses.Partial,
                IPhoneScanTerminationReasons.ExplicitItemLimit,
                actionable: false);
            await AddItemAsync(paths, sessionId, "selected", IPhoneMediaPlanningStatus.New, IPhoneMediaAccessStatus.Readable, selected: true);
            var destination = TestLibraryFactory.CreateIPhoneDestination(paths);
            Directory.CreateDirectory(destination);
            var options = ImportOptions.Default with { DestinationFolderPath = destination };
            var gate = new IPhoneImportGate();

            await Assert.ThrowsAsync<IPhoneImportGateException>(() =>
                gate.ValidateAsync(paths, Request(sessionId, ["selected"], options) with { AllowPartialScan = true }));

            var repository = new ImportSessionRepository(paths);
            var session = (await repository.GetByIdAsync(sessionId))!;
            await repository.UpdateAsync(session with { IsActionable = true, PartialImportAcknowledged = true });
            await Assert.ThrowsAsync<IPhoneImportGateException>(() => gate.ValidateAsync(paths, Request(sessionId, ["selected"], options)));
            var validated = await gate.ValidateAsync(
                paths,
                Request(sessionId, ["selected"], options) with { AllowPartialScan = true });
            Assert.Single(validated.Items);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Fresh_scan_invalidation_preserves_history_but_removes_actionability()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var first = await AddSessionAsync(paths);
            var second = await AddSessionAsync(paths);
            var repository = new ImportSessionRepository(paths);

            await repository.InvalidateActionableIPhoneSessionsAsync();

            Assert.False((await repository.GetByIdAsync(first))!.IsActionable);
            Assert.False((await repository.GetByIdAsync(second))!.IsActionable);
            Assert.NotNull(await repository.GetByIdAsync(first));
            Assert.NotNull(await repository.GetByIdAsync(second));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Ten_thousand_candidate_bulk_selection_is_one_bounded_repository_operation()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await AddSessionAsync(paths);
            await InsertItemsAsync(paths, sessionId, 10_000);
            var repository = new ImportSessionItemRepository(paths);
            var stopwatch = Stopwatch.StartNew();

            var changed = await repository.SelectEligibleAsync(sessionId, [IPhoneMediaPlanningStatus.New]);

            stopwatch.Stop();
            Assert.Equal(10_000, changed);
            Assert.Equal(10_000, await repository.CountSelectedEligibleAsync(sessionId));
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15), $"Bulk selection took {stopwatch.Elapsed}.");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Saved_session_cli_selection_commands_are_hardware_neutral()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessionId = await AddSessionAsync(paths);
            await AddItemAsync(paths, sessionId, "new", IPhoneMediaPlanningStatus.New, IPhoneMediaAccessStatus.Readable);
            await AddItemAsync(paths, sessionId, "unknown", IPhoneMediaPlanningStatus.Unknown, IPhoneMediaAccessStatus.Readable);

            var select = await CaptureConsoleAsync(() => PearlPhotos.App.Program.Main([
                "--iphone-select-eligible", paths.Root, sessionId, "--status", "new-unknown"]));
            var count = await CaptureConsoleAsync(() => PearlPhotos.App.Program.Main([
                "--iphone-selected-count", paths.Root, sessionId]));
            var list = await CaptureConsoleAsync(() => PearlPhotos.App.Program.Main([
                "--iphone-scan-items", paths.Root, sessionId, "--limit", "10"]));
            var clear = await CaptureConsoleAsync(() => PearlPhotos.App.Program.Main([
                "--iphone-clear-selection", paths.Root, sessionId]));

            Assert.Equal(0, select.ExitCode);
            Assert.Contains("Selected eligible iPhone items: 2", select.StandardOutput);
            Assert.Equal(0, count.ExitCode);
            Assert.Contains("Selected eligible iPhone items: 2", count.StandardOutput);
            Assert.Equal(0, list.ExitCode);
            Assert.Contains("selected=True", list.StandardOutput);
            Assert.Equal(0, clear.ExitCode);
            Assert.Equal(0, await new ImportSessionItemRepository(paths).CountSelectedEligibleAsync(sessionId));
            Assert.Empty(Directory.EnumerateFiles(paths.Staging, "*", SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(paths.Originals, "*", SearchOption.AllDirectories));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Default_test_and_smoke_scripts_do_not_query_physical_iphones_and_real_script_requires_opt_in()
    {
        var root = FindRepositoryRoot();
        var defaultScripts = new[]
        {
            "test.ps1",
            "smoke.ps1",
            "smoke-publish.ps1",
            "smoke-release.ps1"
        };
        var forbidden = new[]
        {
            "--detect-iphones",
            "--iphone-count-compare",
            "--iphone-wpd-scan",
            "--iphone-shell-dcim-count",
            "--iphone-photoimport-count",
            "--scan-iphone",
            "--import-iphone"
        };
        foreach (var scriptName in defaultScripts)
        {
            var text = SourceText.Read(Path.Combine(root, "scripts", scriptName));
            foreach (var command in forbidden)
            {
                Assert.DoesNotContain(command, text, StringComparison.Ordinal);
            }
        }

        var realScript = SourceText.Read(Path.Combine(root, "scripts", "test-iphone-wpd-real.ps1"));
        var guardIndex = realScript.IndexOf("if (-not $AllowRealDevice)", StringComparison.Ordinal);
        var queryIndex = realScript.IndexOf("--detect-iphones", StringComparison.Ordinal);
        Assert.Contains("[switch]$AllowRealDevice", realScript, StringComparison.Ordinal);
        Assert.True(guardIndex >= 0 && queryIndex > guardIndex, "The explicit real-device guard must run before any device command.");
    }

    private static IPhoneImportRequest Request(
        string sessionId,
        IReadOnlyList<string> itemIds,
        ImportOptions options)
        => new(
            sessionId,
            itemIds,
            options,
            ConfirmedDestinationFolderId: options.DestinationFolderId,
            ConfirmedDestinationFolderPath: options.DestinationFolderPath,
            ConfirmedSkipExactDuplicates: options.SkipExactDuplicates);

    private static async Task<string> AddSessionAsync(
        LibraryPaths paths,
        string scanStatus = IPhoneMediaScanStatuses.Completed,
        string terminationReason = IPhoneScanTerminationReasons.Exhausted,
        bool actionable = true)
    {
        var id = AssetId.New().Value;
        await new ImportSessionRepository(paths).AddAsync(new ImportSession(
            id,
            ImportSourceType.IPhone.ToString(),
            ImportSessionStatus.Pending,
            DateTimeOffset.UtcNow,
            SourceName: "Fake iPhone",
            SourcePath: "redacted-fake-device",
            ScanStatus: scanStatus,
            ScanTerminationReason: terminationReason,
            ScanBackend: "FakeWPD",
            IsActionable: actionable));
        return id;
    }

    private static Task AddItemAsync(
        LibraryPaths paths,
        string sessionId,
        string id,
        IPhoneMediaPlanningStatus planningStatus,
        IPhoneMediaAccessStatus accessStatus,
        bool selected = false)
        => new ImportSessionItemRepository(paths).AddAsync(new ImportSessionItem(
            id,
            sessionId,
            $"{id}.JPG",
            ImportItemStatus.Pending,
            SourcePath: $"device://{id}",
            IsSelected: selected,
            SelectedAtUtc: selected ? DateTimeOffset.UtcNow : null,
            PlanningStatus: planningStatus.ToString(),
            MediaType: MediaType.Photo.ToString(),
            FileSize: 128,
            AccessStatus: accessStatus.ToString()));

    private static async Task InsertItemsAsync(LibraryPaths paths, string sessionId, int count)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        for (var index = 0; index < count; index++)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText =
                """
                INSERT INTO import_session_items(
                    id, session_id, source_name, source_path, status, is_selected,
                    planning_status, media_type, file_size, access_status)
                VALUES ($id, $session_id, $source_name, $source_path, 'Pending', 0, 'New', 'Photo', 128, 'Readable');
                """;
            command.Parameters.AddWithValue("$id", $"item-{index:00000}");
            command.Parameters.AddWithValue("$session_id", sessionId);
            command.Parameters.AddWithValue("$source_name", $"IMG_{index:00000}.JPG");
            command.Parameters.AddWithValue("$source_path", $"device://item-{index:00000}");
            await command.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> CaptureConsoleAsync(Func<Task<int>> action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var standardOutput = new StringWriter(new StringBuilder());
        using var standardError = new StringWriter(new StringBuilder());
        try
        {
            Console.SetOut(standardOutput);
            Console.SetError(standardError);
            return (await action(), standardOutput.ToString(), standardError.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
