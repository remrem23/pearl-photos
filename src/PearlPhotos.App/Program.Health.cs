using System.Diagnostics;
using PearlPhotos.Core;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.App;

/// <summary>Library health, catalog recovery and repair commands.</summary>
public static partial class Program
{
    private static async Task<int?> TryRunHealthCommandAsync(string[] args)
    {
        var command = args[0];
        var flags = args.Skip(1).Where(arg => arg.StartsWith("--", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var positional = args.Skip(1).Where(arg => !arg.StartsWith("--", StringComparison.Ordinal)).ToList();
        switch (command)
        {
            case "--library-health-report" when positional.Count == 1:
                return await LibraryHealthReportAsync(positional[0], flags.Contains("--deep"), flags.Contains("--hash-originals")).ConfigureAwait(false);
            case "--repair-safe" when positional.Count == 1:
                return await RepairSafeAsync(positional[0], flags.Contains("--confirm"), flags.Contains("--deep")).ConfigureAwait(false);
            case "--recovery-status" when positional.Count == 1:
                return await RecoveryStatusAsync(positional[0]).ConfigureAwait(false);
            case "--restore-latest-backup" when positional.Count == 1:
                return await RestoreLatestBackupAsync(positional[0], flags.Contains("--confirm"), flags.Contains("--even-if-healthy")).ConfigureAwait(false);
            case "--open-library-check" when positional.Count == 1:
                return await OpenLibraryCheckAsync(positional[0]).ConfigureAwait(false);
            case "--simulate-crashed-session" when positional.Count == 1:
                return SimulateCrashedSession(positional[0]);
            case "--staging-report" when positional.Count == 1:
                return await StagingReportAsync(positional[0], flags.Contains("--clean-safe")).ConfigureAwait(false);
            case "--recover-imports" when positional.Count == 1:
                return await RecoverImportsAsync(positional[0]).ConfigureAwait(false);
            case "--relink-library-folder" when positional.Count == 3:
                return await RelinkLibraryFolderAsync(positional[0], positional[1], positional[2], flags.Contains("--confirm"), flags.Contains("--confirm-low-confidence")).ConfigureAwait(false);
            case "--export-catalog-manifest" when positional.Count == 2:
                return await ExportCatalogManifestAsync(positional[0], positional[1], flags.Contains("--include-paths")).ConfigureAwait(false);
            case "--health-benchmark" when positional.Count == 1:
                return await HealthBenchmarkAsync(positional[0]).ConfigureAwait(false);
            case "--restore-backup" when positional.Count == 2:
                return await RestoreBackupAsync(positional[0], positional[1], flags.Contains("--yes")).ConfigureAwait(false);
            case "--list-missing" when positional.Count == 1:
                return await ListMissingAsync(positional[0]).ConfigureAwait(false);
            case "--remove-missing" when positional.Count == 1:
                return await RemoveMissingAsync(positional[0], flags.Contains("--yes")).ConfigureAwait(false);
            case "--library-health-report" or "--repair-safe" or "--recovery-status" or "--restore-latest-backup" or "--open-library-check"
                or "--simulate-crashed-session" or "--staging-report" or "--recover-imports" or "--relink-library-folder"
                or "--export-catalog-manifest" or "--health-benchmark" or "--list-missing" or "--remove-missing" or "--restore-backup":
                Console.Error.WriteLine("Usage:");
                Console.Error.WriteLine("  --library-health-report <library-path> [--deep] [--hash-originals]");
                Console.Error.WriteLine("  --repair-safe <library-path> [--deep] [--confirm]");
                Console.Error.WriteLine("  --recovery-status <library-path>");
                Console.Error.WriteLine("  --restore-latest-backup <library-path> --confirm [--even-if-healthy]");
                Console.Error.WriteLine("  --open-library-check <library-path>");
                Console.Error.WriteLine("  --simulate-crashed-session <library-path>");
                Console.Error.WriteLine("  --staging-report <library-path> [--clean-safe]");
                Console.Error.WriteLine("  --recover-imports <library-path>");
                Console.Error.WriteLine("  --relink-library-folder <library-path> <folder-id> <new-folder-path> [--confirm] [--confirm-low-confidence]");
                Console.Error.WriteLine("  --export-catalog-manifest <library-path> <output.json> [--include-paths]");
                Console.Error.WriteLine("  --health-benchmark <library-path>");
                Console.Error.WriteLine("  --restore-backup <library-path> <backup-file> --yes");
                Console.Error.WriteLine("  --list-missing <library-path>");
                Console.Error.WriteLine("  --remove-missing <library-path> --yes");
                return 2;
            default:
                return null;
        }
    }

    private static async Task<int> LibraryHealthReportAsync(string rootPath, bool deep, bool hashOriginals)
    {
        var paths = await OpenExistingLibraryAsync(rootPath).ConfigureAwait(false);
        var options = (deep ? LibraryHealthOptions.Deep : LibraryHealthOptions.Quick) with { VerifyManagedOriginalHashes = hashOriginals };
        // The same service the app runs through its LibraryHealthMonitor. The CLI only reads: it does not store the
        // result in the catalog (the app does), so it stays safe to run on a real library.
        var report = await new LibraryHealthReportService().RunAsync(paths, options).ConfigureAwait(false);
        PrintHealthReport(report);
        return report.Overall == HealthStatus.Blocked ? 3 : 0;
    }

    private static void PrintHealthReport(LibraryHealthReport report)
    {
        var status = LibraryHealthStatusBuilder.Build(report, isChecking: false, BackgroundWorkCounts.None, DateTimeOffset.UtcNow);
        Console.WriteLine($"Status: {status.State} | {status.Headline}");
        foreach (var area in status.Areas)
        {
            Console.WriteLine($"Area {area.Title}: {area.State} | {area.Sentence}");
        }

        Console.WriteLine($"Library health: {report.OverallLabel}");
        Console.WriteLine($"Overall status: {report.Overall}");
        Console.WriteLine($"Depth: {report.Depth}");
        Console.WriteLine($"Checked at UTC: {report.CheckedAtUtc:O}");
        Console.WriteLine($"Elapsed ms: {report.Elapsed.TotalMilliseconds:0}");
        foreach (var category in report.Categories)
        {
            Console.WriteLine($"Category {category.Key}: {category.Status} | {category.Title} | {category.Summary}");
            foreach (var detail in category.Details)
            {
                Console.WriteLine($"  - {detail}");
            }
        }

        foreach (var action in SafeRepairService.Plan(report))
        {
            Console.WriteLine($"Safe repair available: {action.Kind} ({action.Count}) {action.Description}");
        }
    }

    private static async Task<int> RepairSafeAsync(string rootPath, bool confirm, bool deep)
    {
        var paths = await OpenExistingLibraryAsync(rootPath).ConfigureAwait(false);
        var report = await new LibraryHealthReportService().RunAsync(paths, deep ? LibraryHealthOptions.Deep : LibraryHealthOptions.Quick).ConfigureAwait(false);
        var plan = SafeRepairService.Plan(report);
        Console.WriteLine("Safe repairs never change, move or delete original photos or videos.");
        if (plan.Count == 0)
        {
            Console.WriteLine("Safe repairs planned: 0");
            return 0;
        }

        Console.WriteLine($"Safe repairs planned: {plan.Count}");
        foreach (var action in plan)
        {
            Console.WriteLine($"Plan: {action.Kind} ({action.Count}) {action.Description}");
        }

        if (!confirm)
        {
            Console.WriteLine("Nothing was changed. Run again with --confirm to apply these repairs.");
            return 0;
        }

        var result = await SafeRepairService.WithLibraryWriteLock(paths, "CLI safe repair")
            .ApplyAsync(paths, plan.Select(action => action.Kind).ToList())
            .ConfigureAwait(false);
        foreach (var outcome in result.Outcomes)
        {
            Console.WriteLine(outcome.Succeeded
                ? $"Repaired: {outcome.Kind}: {outcome.Summary}"
                : $"Repair failed: {outcome.Kind}: {outcome.Error}");
        }

        return result.Succeeded ? 0 : 1;
    }

    private static async Task<int> RecoveryStatusAsync(string rootPath)
    {
        // Read-only: nothing is created, migrated or repaired.
        var paths = LibraryPaths.FromRoot(rootPath);
        Console.WriteLine($"Library: {paths.Root}");
        Console.WriteLine($"Open in another Pearl Photos window: {LibrarySessionService.IsOpenElsewhere(paths)}");
        var database = await new DatabaseHealthChecker().QuickCheckAsync(paths.DatabaseFile, runQuickCheck: true).ConfigureAwait(false);
        Console.WriteLine($"Catalog status: {database.Status}");
        Console.WriteLine($"Catalog summary: {database.Summary}");
        foreach (var detail in database.Details)
        {
            Console.WriteLine($"  - {detail}");
        }

        var backups = new CatalogBackupService();
        var list = backups.List(paths);
        Console.WriteLine($"Catalog backups: {list.Count}");
        foreach (var backup in list)
        {
            var validation = await backups.ValidateAsync(backup.Path).ConfigureAwait(false);
            Console.WriteLine($"Backup: {backup.FileName} | {backup.Kind} | {backup.CreatedAtUtc:O} | {(validation.IsValid ? $"valid (schema v{validation.SchemaVersion})" : "invalid: " + validation.Problem)}");
        }

        var recoveryRoot = CatalogRecoveryService.GetRecoveryRoot(paths);
        var recoveries = Directory.Exists(recoveryRoot) ? Directory.GetDirectories(recoveryRoot).Order(StringComparer.Ordinal).ToList() : [];
        Console.WriteLine($"Preserved damaged catalogs: {recoveries.Count}");
        foreach (var folder in recoveries)
        {
            Console.WriteLine($"Recovery folder: {folder}");
        }

        return database.IsHealthy ? 0 : 3;
    }

    private static async Task<int> RestoreLatestBackupAsync(string rootPath, bool confirm, bool evenIfHealthy)
    {
        var paths = LibraryPaths.FromRoot(rootPath);
        if (LibrarySessionService.IsOpenElsewhere(paths))
        {
            Console.Error.WriteLine("This library is open in Pearl Photos. Close it first; nothing was changed.");
            return 1;
        }

        var assessment = await new CatalogRecoveryService().AssessAsync(paths, PreviousShutdown.Abnormal).ConfigureAwait(false);
        if (assessment.State == LibraryOpenState.Ready && !evenIfHealthy)
        {
            Console.WriteLine("The catalog is healthy; nothing was restored. Use --even-if-healthy to replace it with the latest backup anyway.");
            return 0;
        }

        var latest = await new CatalogBackupService().FindLatestValidAsync(paths).ConfigureAwait(false);
        if (latest is null)
        {
            Console.Error.WriteLine("No valid catalog backup was found. The catalog was left untouched.");
            return 3;
        }

        Console.WriteLine($"Catalog status: {assessment.Database.Status} ({assessment.Reason})");
        Console.WriteLine($"Latest valid backup: {latest.Value.Backup.FileName} ({latest.Value.Backup.CreatedAtUtc:O}, schema v{latest.Value.Validation.SchemaVersion})");
        if (!confirm)
        {
            Console.WriteLine("Nothing was changed. Run again with --confirm to restore this backup. The current catalog is kept in Database/Recovery.");
            return 0;
        }

        var result = await WithLibraryWriteLockAsync(
                paths,
                "CLI catalog recovery",
                () => new CatalogRecoveryService().RestoreAsync(paths, latest.Value.Backup, latest.Value.Validation, assessment.Reason))
            .ConfigureAwait(false);
        Console.WriteLine($"Recovered from: {result.BackupCreatedAtUtc:O}");
        Console.WriteLine($"Original damaged catalog preserved at: {result.PreservedCatalogPath ?? "(there was no catalog file)"}");
        Console.WriteLine($"Recovery folder: {result.RecoveryFolder}");
        return 0;
    }

    /// <summary>Does what the desktop does when it opens a library: session, crash check, migrations, startup recovery.</summary>
    private static async Task<int> OpenLibraryCheckAsync(string rootPath)
    {
        var paths = LibraryPaths.FromRoot(rootPath);
        using var session = new LibrarySessionService().Begin(paths);
        Console.WriteLine($"Previous shutdown: {session.PreviousShutdown}");
        var assessment = await new CatalogRecoveryService().AssessAsync(paths, session.PreviousShutdown).ConfigureAwait(false);
        Console.WriteLine($"Open state: {assessment.State}");
        Console.WriteLine($"Catalog status: {assessment.Database.Status}");
        if (assessment.State != LibraryOpenState.Ready)
        {
            Console.WriteLine($"Library needs attention: {assessment.Reason}");
            return 3;
        }

        await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
        var report = await new LibraryStartupRecoveryService(writeGate: (write, _) => WithLibraryWriteLockAsync(paths, "CLI startup recovery", write))
            .RunAsync(paths, session.PreviousShutdown)
            .ConfigureAwait(false);
        PrintStartupRecovery(report);
        session.CloseCleanly();
        return 0;
    }

    private static void PrintStartupRecovery(LibraryStartupRecoveryReport report)
    {
        var imports = report.Imports;
        Console.WriteLine($"Imports completed from destination: {imports.CompletedFromDestination}");
        Console.WriteLine($"Imports completed from staging: {imports.CompletedFromStaging}");
        Console.WriteLine($"Imports already committed: {imports.AlreadyCommitted}");
        Console.WriteLine($"Import items closed as interrupted: {imports.MarkedInterrupted}");
        Console.WriteLine($"Import conflicts left untouched: {imports.Conflicts}");
        Console.WriteLine($"Import sessions closed: {imports.SessionsClosed}");
        Console.WriteLine($"Thumbnails requeued: {report.ThumbnailsRequeued}");
        Console.WriteLine($"Jobs requeued: {report.JobsRequeued}");
        PrintStaging(report.Staging);
    }

    /// <summary>QA helper: opens a session and exits without recording a normal close, like a crash.</summary>
    private static int SimulateCrashedSession(string rootPath)
    {
        var paths = LibraryPaths.FromRoot(rootPath);
        var session = new LibrarySessionService().Begin(paths);
        session.Abandon();
        Console.WriteLine("Session left open (simulated crash).");
        return 0;
    }

    private static async Task<int> StagingReportAsync(string rootPath, bool cleanSafe)
    {
        var paths = await OpenExistingLibraryAsync(rootPath).ConfigureAwait(false);
        var service = new StagingRecoveryService();
        PrintStaging(await service.ScanAsync(paths).ConfigureAwait(false));
        if (cleanSafe)
        {
            var removed = await WithLibraryWriteLockAsync(paths, "CLI staging cleanup", () => service.CleanSafeAsync(paths)).ConfigureAwait(false);
            Console.WriteLine($"Staging files removed: {removed}");
        }

        return 0;
    }

    private static void PrintStaging(StagingReport report)
    {
        Console.WriteLine($"Staging active: {report.Count(StagingEntryKind.Active)}");
        Console.WriteLine($"Staging interrupted: {report.Count(StagingEntryKind.Interrupted)}");
        Console.WriteLine($"Staging safe to clean: {report.Count(StagingEntryKind.SafeToClean)}");
        Console.WriteLine($"Staging unknown (never removed): {report.Count(StagingEntryKind.Unknown)}");
    }

    private static async Task<int> RecoverImportsAsync(string rootPath)
    {
        var paths = await OpenExistingLibraryAsync(rootPath).ConfigureAwait(false);
        var report = await WithLibraryWriteLockAsync(paths, "CLI import recovery", () => new ImportRecoveryService().RecoverAsync(paths)).ConfigureAwait(false);
        Console.WriteLine($"Imports completed from destination: {report.CompletedFromDestination}");
        Console.WriteLine($"Imports completed from staging: {report.CompletedFromStaging}");
        Console.WriteLine($"Imports already committed: {report.AlreadyCommitted}");
        Console.WriteLine($"Import items closed as interrupted: {report.MarkedInterrupted}");
        Console.WriteLine($"Import conflicts left untouched: {report.Conflicts}");
        Console.WriteLine($"Import sessions closed: {report.SessionsClosed}");
        return 0;
    }

    private static async Task<int> RelinkLibraryFolderAsync(string rootPath, string folderId, string newPath, bool confirm, bool confirmLowConfidence)
    {
        var paths = await OpenExistingLibraryAsync(rootPath).ConfigureAwait(false);
        var validator = new LibraryRootRelinkValidator();
        var assessment = await validator.AssessAsync(paths, folderId, newPath).ConfigureAwait(false);
        Console.WriteLine($"Relink confidence: {assessment.Confidence}");
        Console.WriteLine($"Checked files: {assessment.Sampled}; same path: {assessment.PathMatches}; same size: {assessment.SizeMatches}; hashes checked: {assessment.HashChecked}; hashes matching: {assessment.HashMatches}");
        Console.WriteLine(assessment.Reason);
        if (!confirm || assessment.Confidence == RelinkConfidence.None)
        {
            Console.WriteLine("Nothing was changed.");
            return assessment.Confidence == RelinkConfidence.None ? 3 : 0;
        }

        try
        {
            var (folder, _) = await WithLibraryWriteLockAsync(
                    paths,
                    "CLI library folder relink",
                    () => validator.RelinkAsync(paths, folderId, newPath, confirmLowConfidence))
                .ConfigureAwait(false);
            Console.WriteLine($"Library folder relinked: {folder.DisplayName}");
            var result = await new LibraryRootReconciler(writeGate: (write, _) => WithLibraryWriteLockAsync(paths, "CLI library folder relink", write))
                .ReconcileAsync(paths, folder.Id)
                .ConfigureAwait(false);
            Console.WriteLine($"Files seen: {result.FilesSeen}; restored: {result.Restored}; missing: {result.Missing}; added: {result.Added}");
            return 0;
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 3;
        }
    }

    private static async Task<int> ExportCatalogManifestAsync(string rootPath, string outputPath, bool includePaths)
    {
        var paths = await OpenExistingLibraryAsync(rootPath).ConfigureAwait(false);
        var written = await new CatalogManifestExporter().ExportAsync(paths, outputPath, includePaths).ConfigureAwait(false);
        Console.WriteLine($"Catalog manifest exported: {written}");
        Console.WriteLine(includePaths ? "Folder paths: included (explicitly requested)" : "Folder paths: not included");
        return 0;
    }

    /// <summary>
    /// Restores a chosen catalog backup (the same service as Settings → Backups → Restore…): the current catalog is kept
    /// first as a "Before restore" backup. Refused while Pearl has the library open. No photo or other file changes.
    /// </summary>
    private static async Task<int> RestoreBackupAsync(string rootPath, string backupFile, bool confirmed)
    {
        var paths = LibraryPaths.FromRoot(rootPath);
        var backup = Path.IsPathRooted(backupFile) ? backupFile : Path.Combine(paths.DatabaseBackups, backupFile);
        if (!File.Exists(backup))
        {
            Console.Error.WriteLine($"Backup not found: {backup}");
            return 2;
        }

        if (LibrarySessionService.IsOpenElsewhere(paths))
        {
            Console.Error.WriteLine("Pearl has this library open. Close it, then restore. Nothing was changed.");
            return 3;
        }

        Console.WriteLine($"Backup: {Path.GetFileName(backup)}");
        if (!confirmed)
        {
            Console.WriteLine("Nothing was changed. Run again with --yes to restore it (the current catalog is kept first as a Before restore backup).");
            return 0;
        }

        await using var handle = await new LibraryLockService()
            .AcquireAsync(paths, LibraryLockMode.Write, LibraryLockOptions.Default(LibraryLockMode.Write) with { Owner = "CLI restore backup", Timeout = TimeSpan.FromSeconds(10), AllowWait = true })
            .ConfigureAwait(false);
        var restore = await new CatalogRecoveryService().RestoreChosenAsync(paths, backup).ConfigureAwait(false);
        Console.WriteLine($"Restored: {Path.GetFileName(restore.Result.RestoredBackupPath)}");
        Console.WriteLine($"Current catalog kept first as: {restore.BeforeRestore.FileName}");
        Console.WriteLine("Only the catalog changed; no photo or other file was touched.");
        return 0;
    }

    /// <summary>Records whose file is gone while their folder is there (read only).</summary>
    private static async Task<int> ListMissingAsync(string rootPath)
    {
        var paths = await OpenExistingLibraryAsync(rootPath).ConfigureAwait(false);
        var items = await new MissingItemsService(paths).FindAsync().ConfigureAwait(false);
        Console.WriteLine($"Missing items: {items.Count}");
        foreach (var item in items)
        {
            Console.WriteLine($"Missing: {item.AssetId} | {MissingItemsService.Describe(item)}");
        }

        Console.WriteLine("Records in folders or drives that can't be reached right now are not listed: they are unavailable, not missing.");
        return 0;
    }

    /// <summary>Removes every listed record, after a catalog backup (Before cleanup). No file on disk is touched.</summary>
    private static async Task<int> RemoveMissingAsync(string rootPath, bool confirmed)
    {
        var paths = await OpenExistingLibraryAsync(rootPath).ConfigureAwait(false);
        var items = await new MissingItemsService(paths).FindAsync().ConfigureAwait(false);
        Console.WriteLine($"Missing items: {items.Count}");
        if (!confirmed || items.Count == 0)
        {
            foreach (var item in items)
            {
                Console.WriteLine($"Would remove: {MissingItemsService.Describe(item)}");
            }

            Console.WriteLine(items.Count == 0 ? "Nothing to remove." : "Nothing was removed. Run again with --yes to remove these records (only Pearl's records; no file on disk is touched).");
            return 0;
        }

        var result = await new MissingItemsService(paths, async (write, token) =>
            {
                await using var handle = await new LibraryLockService()
                    .AcquireAsync(paths, LibraryLockMode.Write, LibraryLockOptions.Default(LibraryLockMode.Write) with { Owner = "CLI remove missing", Timeout = TimeSpan.FromSeconds(10), AllowWait = true }, token)
                    .ConfigureAwait(false);
                await write().ConfigureAwait(false);
            })
            .RemoveAsync(items.Select(item => item.AssetId).ToList())
            .ConfigureAwait(false);
        Console.WriteLine($"Catalog backup first: {result.BackupPath}");
        Console.WriteLine($"Removed: {result.Removed.Count}");
        Console.WriteLine($"Kept (file back or not checkable): {result.Skipped}");
        Console.WriteLine("Only Pearl's records were removed. No file on disk was touched.");
        return 0;
    }

    /// <summary>Times the checks on the given library. Synthetic libraries give synthetic numbers.</summary>
    private static async Task<int> HealthBenchmarkAsync(string rootPath)
    {
        var paths = await OpenExistingLibraryAsync(rootPath).ConfigureAwait(false);
        var assets = await new CatalogHealthQueries(paths).CountAsync("assets").ConfigureAwait(false);
        Console.WriteLine($"Assets: {assets}");

        var stopwatch = Stopwatch.StartNew();
        await new CatalogRecoveryService().AssessAsync(paths, PreviousShutdown.Clean).ConfigureAwait(false);
        Console.WriteLine($"Startup check (clean shutdown) ms: {stopwatch.Elapsed.TotalMilliseconds:0}");

        stopwatch.Restart();
        await new CatalogRecoveryService().AssessAsync(paths, PreviousShutdown.Abnormal).ConfigureAwait(false);
        Console.WriteLine($"Startup check (after crash, quick_check) ms: {stopwatch.Elapsed.TotalMilliseconds:0}");

        stopwatch.Restart();
        await WithLibraryWriteLockAsync(paths, "CLI health benchmark", () => new LibraryStartupRecoveryService().RunAsync(paths, PreviousShutdown.Clean)).ConfigureAwait(false);
        Console.WriteLine($"Startup recovery ms: {stopwatch.Elapsed.TotalMilliseconds:0}");

        var quick = await new LibraryHealthReportService().RunAsync(paths, LibraryHealthOptions.Quick).ConfigureAwait(false);
        Console.WriteLine($"Quick health ms: {quick.Elapsed.TotalMilliseconds:0}");

        // What the app adds around a check: the background counts (read when the library opens and as work moves) and
        // the status model built from the report.
        stopwatch.Restart();
        var background = await new CatalogHealthQueries(paths).CountBackgroundWorkAsync().ConfigureAwait(false);
        Console.WriteLine($"Background work counts ms: {stopwatch.Elapsed.TotalMilliseconds:0}");
        stopwatch.Restart();
        LibraryHealthStatusBuilder.Build(quick, isChecking: false, background, DateTimeOffset.UtcNow);
        Console.WriteLine($"Status model ms: {stopwatch.Elapsed.TotalMilliseconds:0}");
        var deep = await new LibraryHealthReportService().RunAsync(paths, LibraryHealthOptions.Deep).ConfigureAwait(false);
        Console.WriteLine($"Full health ms: {deep.Elapsed.TotalMilliseconds:0}");
        return 0;
    }

    /// <summary>Opens an existing library (never creates an empty catalog over missing data) and applies migrations.</summary>
    private static async Task<LibraryPaths> OpenExistingLibraryAsync(string rootPath)
    {
        var paths = LibraryPaths.FromRoot(rootPath);
        if (!Directory.Exists(paths.Root))
        {
            throw new DirectoryNotFoundException($"Library folder was not found: {paths.Root}");
        }

        return await EnsureDatabaseAsync(rootPath).ConfigureAwait(false);
    }
}
