using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;
using AppProgram = PearlPhotos.App.Program;

namespace PearlPhotos.Tests;

public sealed class BackupAndHealthTests
{
    [Fact]
    public async Task BackupDatabase_creates_non_overwriting_sqlite_backup_and_updates_manifest()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await ImportOneImageAsync(paths, runThumbnailJobs: false);
            var service = new LibraryBackupService();

            var beforeStatus = await service.GetBackupStatusAsync(paths);
            var first = await service.BackupDatabaseAsync(paths);
            var second = await service.BackupDatabaseAsync(paths);
            var backups = await service.ListDatabaseBackupsAsync(paths);
            var afterStatus = await service.GetBackupStatusAsync(paths);
            var manifest = await new LibraryManifestService().ReadManifestAsync(paths);

            Assert.True(beforeStatus.BackupRecommended);
            Assert.True(Directory.Exists(paths.DatabaseBackups));
            Assert.True(File.Exists(first.BackupFilePath));
            Assert.True(File.Exists(second.BackupFilePath));
            Assert.NotEqual(first.BackupFilePath, second.BackupFilePath);
            Assert.True(first.SizeBytes > 0);
            Assert.True(second.SizeBytes > 0);
            Assert.True(backups.Count >= 2);
            Assert.False(afterStatus.BackupRecommended);
            Assert.NotNull(manifest?.LastBackupAtUtc);

            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = first.BackupFilePath,
                Pooling = false
            }.ToString());
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM schema_migrations;";
            Assert.True(Convert.ToInt32(await command.ExecuteScalarAsync()) > 0);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Refresh_and_export_manifest_update_counts_without_corrupting_current_manifest()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await ImportOneImageAsync(paths, runThumbnailJobs: false);
            var service = new LibraryBackupService();

            var refreshed = await service.RefreshManifestAsync(paths);
            var exportPath = await service.ExportManifestAsync(paths);
            var current = await new LibraryManifestService().ReadManifestAsync(paths);

            Assert.Equal(1, refreshed.AssetCount);
            Assert.Equal(1, current?.AssetCount);
            Assert.True(File.Exists(exportPath));
            var exported = await File.ReadAllTextAsync(exportPath);
            Assert.Contains("\"assets\": 1", exported);
            Assert.Contains("\"catalog_sha256\"", exported);
            Assert.DoesNotContain(paths.Root.Replace("\\", "\\\\"), exported);
            Assert.True(new LibraryManifestService().ValidateManifest(paths, current).IsValid);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Storage_summary_counts_the_library_and_its_folders()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await ImportOneImageAsync(paths, runThumbnailJobs: true);

            var summary = await new LibraryStorageSummaryService().GetStorageSummaryAsync(paths);

            Assert.Equal(1, summary.AssetCount);
            Assert.True(summary.DatabaseSizeBytes > 0);
            Assert.Equal(paths.DatabaseFile, summary.DatabaseFilePath);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Library_health_reports_a_missing_manifest_original_and_thumbnail()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await ImportOneImageAsync(paths, runThumbnailJobs: true);
            var healthy = await new LibraryHealthReportService().RunAsync(paths, LibraryHealthOptions.Deep);
            Assert.Equal(HealthStatus.Healthy, healthy.Category(LibraryHealthReportService.DatabaseKey)!.Status);
            Assert.Equal(HealthStatus.Healthy, healthy.Category(LibraryHealthReportService.ManagedKey)!.Status);
            Assert.Equal(HealthStatus.Healthy, healthy.Category(LibraryHealthReportService.CacheKey)!.Status);

            var details = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery())).Single();
            File.Delete(LibraryPathSafety.ResolveLibraryPath(paths, details.RelativeLibraryPath));
            File.Delete(LibraryPathSafety.ResolveLibraryPath(paths, details.SmallThumbnailPath!));
            File.Delete(paths.ManifestFile);

            var report = await new LibraryHealthReportService().RunAsync(paths, LibraryHealthOptions.Deep);

            var database = report.Category(LibraryHealthReportService.DatabaseKey)!;
            Assert.Equal(HealthStatus.Attention, database.Status);
            Assert.Contains(database.Details, detail => detail.Contains(LibraryPaths.ManifestFileName, StringComparison.Ordinal));
            Assert.Equal(HealthStatus.Attention, report.Category(LibraryHealthReportService.ManagedKey)!.Status);
            Assert.Equal(1, report.Category(LibraryHealthReportService.CacheKey)!.Count(HealthFacts.Missing));
            Assert.False(report.IsHealthy);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Library_health_reports_a_missing_catalog_as_blocked()
    {
        var paths = await new LibraryLayoutService().CreateLayoutAsync(TestLibraryFactory.CreateTempLibraryPath());
        try
        {
            var report = await new LibraryHealthReportService().RunAsync(paths);

            Assert.Equal(HealthStatus.Blocked, report.Overall);
            Assert.Equal(HealthStatus.Blocked, report.Category(LibraryHealthReportService.DatabaseKey)!.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Backup_and_health_write_diagnostics()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await ImportOneImageAsync(paths, runThumbnailJobs: false);
            await new LibraryBackupService().BackupDatabaseAsync(paths);
            await using (var monitor = new LibraryHealthMonitor(paths, new LibraryHealthMonitorOptions { LowPriority = false }))
            {
                Assert.NotNull(await monitor.CheckAsync(HealthCheckDepth.Quick));
            }

            var events = await new DiagnosticService().ListRecentAsync(paths, 50);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.DatabaseBackupCreated);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.LibraryHealthCheckCompleted);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task App_backup_and_health_commands_print_expected_output()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            try
            {
                Directory.Move(paths.Root, root);
            }
            catch
            {
                root = paths.Root;
            }

            await CaptureConsoleAsync(() => AppProgram.Main(["--init-db", root]));
            var statusBefore = await CaptureConsoleAsync(() => AppProgram.Main(["--backup-status", root]));
            var backup = await CaptureConsoleAsync(() => AppProgram.Main(["--backup-database", root]));
            var list = await CaptureConsoleAsync(() => AppProgram.Main(["--list-backups", root]));
            var export = await CaptureConsoleAsync(() => AppProgram.Main(["--export-manifest", root]));
            var pathsOutput = await CaptureConsoleAsync(() => AppProgram.Main(["--library-paths", root]));
            var health = await CaptureConsoleAsync(() => AppProgram.Main(["--library-health", root]));

            Assert.Equal(0, statusBefore.ExitCode);
            Assert.Contains("Backup recommended:", statusBefore.StandardOutput);
            Assert.Equal(0, backup.ExitCode);
            Assert.Contains("Database backup created:", backup.StandardOutput);
            Assert.Equal(0, list.ExitCode);
            Assert.Contains("Database backups:", list.StandardOutput);
            Assert.Equal(0, export.ExitCode);
            Assert.True(File.Exists(ReadOutputValue(export.StandardOutput, "Manifest exported:")));
            Assert.Equal(0, pathsOutput.ExitCode);
            Assert.Contains("Database backups:", pathsOutput.StandardOutput);
            Assert.Equal(0, health.ExitCode);
            // The same quick check as --library-health-report: one Library Health service.
            Assert.Contains("Library health:", health.StandardOutput);
            Assert.Contains("Status: ", health.StandardOutput);
            Assert.Contains("Area Catalog database: Healthy", health.StandardOutput);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private static async Task ImportOneImageAsync(LibraryPaths paths, bool runThumbnailJobs)
    {
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "backup-health.png"));
            await new FolderImportExecutor().PlanAndExecuteAsync(paths, source);
            if (runThumbnailJobs)
            {
                await ThumbnailDrain.RunAsync(paths);
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(source);
        }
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

    private static string ReadOutputValue(string output, string prefix)
        => output
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Single(line => line.StartsWith(prefix, StringComparison.Ordinal))
            [prefix.Length..]
            .Trim();
}
