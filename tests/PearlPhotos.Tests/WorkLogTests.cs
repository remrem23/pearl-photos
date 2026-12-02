using System.IO.Compression;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WorkLogCollection
{
    public const string Name = "Pearl's work log";
}

/// <summary>T110 (D32, D33): the work log, Report a problem and the first-run "Open photos with Pearl Photos?".</summary>
[Collection(WorkLogCollection.Name)]
public sealed class WorkLogTests
{
    [Fact]
    public void The_day_file_gets_info_warnings_with_their_stack_and_feedback()
    {
        WithLogFolder(folder =>
        {
            PearlLog.Started("Pearl Photos");
            PearlLog.Info("import", "Folder added: 3 new.");
            PearlLog.Warning("background", "Background metadata jobs failed.", Thrown(new IOException("The disk is busy.")));
            PearlLog.Feedback("The grid went white after I searched.\nSecond line.", "All Photos");
            PearlLog.Flush();

            var file = Path.Combine(folder, PearlLog.FileName(DateTimeOffset.Now));
            Assert.Equal(file, PearlLog.CurrentFile);
            var text = File.ReadAllText(file);
            Assert.Contains($"INFO  start: Pearl Photos {PearlRelease.Version} (Beta)", text, StringComparison.Ordinal);
            Assert.Contains("INFO  import: Folder added: 3 new.", text, StringComparison.Ordinal);
            Assert.Contains("WARN  background: Background metadata jobs failed.", text, StringComparison.Ordinal);
            Assert.Contains("    System.IO.IOException: The disk is busy.", text, StringComparison.Ordinal);
            Assert.Contains("    at PearlPhotos.Tests.WorkLogTests.Thrown", text, StringComparison.Ordinal);
            Assert.Contains($"FEEDBACK feedback: section=All Photos; version={PearlRelease.Version}", text, StringComparison.Ordinal);
            Assert.Contains("    The grid went white after I searched.", text, StringComparison.Ordinal);
            Assert.Contains("    Second line.", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Warnings_and_errors_recorded_in_the_catalog_reach_the_log_and_the_library_folder_takes_it()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            PearlLog.UseLibrary(paths.Root);
            // The asset is not in the catalog, so the catalog refuses the batch: the work log has it anyway (written first).
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => new DiagnosticEventRepository(paths).AddRangeAsync(
            [
                new DiagnosticEvent(AssetId.New().Value, DiagnosticSeverity.Info, "Import", "ImportStarted", "Not in the log.", DateTimeOffset.UtcNow),
                new DiagnosticEvent(AssetId.New().Value, DiagnosticSeverity.Warning, "Thumbnails", "ThumbnailFailed", "A preview failed.", DateTimeOffset.UtcNow, AssetId: "abc"),
                new DiagnosticEvent(AssetId.New().Value, DiagnosticSeverity.Error, "Import", "ImportFailed", "Copy failed.", DateTimeOffset.UtcNow)
            ]));
            PearlLog.Flush();

            var text = File.ReadAllText(Path.Combine(paths.Logs, PearlLog.FileName(DateTimeOffset.Now)));
            Assert.Contains("WARN  Thumbnails: ThumbnailFailed: A preview failed. (asset abc)", text, StringComparison.Ordinal);
            Assert.Contains("ERROR Import: ImportFailed: Copy failed.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Not in the log.", text, StringComparison.Ordinal);
        }
        finally
        {
            PearlLog.UseLibrary(null);
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Files_older_than_14_days_and_beyond_50_MB_are_deleted_but_never_today()
    {
        WithLogFolder(folder =>
        {
            var today = DateTimeOffset.Now;
            File.WriteAllText(Path.Combine(folder, PearlLog.FileName(today.AddDays(-20))), "old");
            File.WriteAllText(Path.Combine(folder, PearlLog.FileName(today.AddDays(-15))), "old");
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "not a log");
            var big = new string('x', 26 * 1024 * 1024);
            File.WriteAllText(Path.Combine(folder, PearlLog.FileName(today.AddDays(-3))), big);
            File.WriteAllText(Path.Combine(folder, PearlLog.FileName(today.AddDays(-2))), big);
            File.WriteAllText(Path.Combine(folder, PearlLog.FileName(today.AddDays(-1))), "yesterday");
            var oldReport = Path.Combine(folder, "Pearl-report-2020-01-01-1000.zip");
            File.WriteAllText(oldReport, "zip");
            File.SetLastWriteTime(oldReport, DateTime.Now.AddDays(-20));

            PearlLog.Prune(folder);

            var left = Directory.GetFiles(folder).Select(Path.GetFileName).ToList();
            Assert.DoesNotContain(PearlLog.FileName(today.AddDays(-20)), left);
            Assert.DoesNotContain(PearlLog.FileName(today.AddDays(-15)), left);
            Assert.DoesNotContain(PearlLog.FileName(today.AddDays(-3)), left);
            Assert.Contains(PearlLog.FileName(today.AddDays(-2)), left);
            Assert.Contains(PearlLog.FileName(today.AddDays(-1)), left);
            Assert.Contains("notes.txt", left);
            Assert.DoesNotContain("Pearl-report-2020-01-01-1000.zip", left);
        });
    }

    [Fact]
    public void A_log_folder_that_cannot_be_written_never_stops_Pearl()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var computer = PearlLog.ComputerFolderOverride;
        try
        {
            // A file where the folder should be: neither the library's nor the computer's folder can be made.
            Directory.CreateDirectory(Path.GetDirectoryName(root)!);
            File.WriteAllText(root, "a file, not a folder");
            PearlLog.FolderOverride = Path.Combine(root, "Logs");
            PearlLog.ComputerFolderOverride = Path.Combine(root, "Computer");
            var dropped = PearlLog.Dropped;

            PearlLog.Error("test", "Nowhere to write this.", new InvalidOperationException("x"));
            PearlLog.Flush();

            Assert.True(PearlLog.Dropped > dropped);
        }
        finally
        {
            PearlLog.FolderOverride = null;
            PearlLog.ComputerFolderOverride = computer;
            File.Delete(root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task The_problem_report_zip_has_the_logs_the_notes_the_crash_logs_and_the_diagnostic_report()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            PearlLog.UseLibrary(paths.Root);
            var service = new ProblemReportService(() => paths, async _ => await new DiagnosticService().ExportReportAsync(paths, new DiagnosticExportOptions()));
            PearlLog.Info("library", "Opened for the test.");
            await service.SaveFeedbackAsync("Import stopped at 40 %.", "Import from folder");
            Directory.CreateDirectory(Path.Combine(paths.Logs, "DesktopCrashes"));
            File.WriteAllText(Path.Combine(paths.Logs, "DesktopCrashes", "desktop-crash-20261105-010000-000.log"), "event_code=Test");
            File.WriteAllText(Path.Combine(paths.Logs, PearlLog.FileName(DateTimeOffset.Now.AddDays(-30))), "too old for the report");

            var zipPath = await service.BuildReportAsync();

            Assert.Equal(paths.Logs, Path.GetDirectoryName(zipPath));
            Assert.Matches(@"^Pearl-report-\d{4}-\d{2}-\d{2}-\d{4}(-\d+)?\.zip$", Path.GetFileName(zipPath));
            using var zip = ZipFile.OpenRead(zipPath);
            var names = zip.Entries.Select(entry => entry.FullName).ToList();
            Assert.Contains($"logs/library/{PearlLog.FileName(DateTimeOffset.Now)}", names);
            Assert.DoesNotContain($"logs/library/{PearlLog.FileName(DateTimeOffset.Now.AddDays(-30))}", names);
            Assert.Contains("crashes/library/desktop-crash-20261105-010000-000.log", names);
            Assert.Contains(names, name => name.StartsWith("diagnostic-report/", StringComparison.Ordinal));
            Assert.Contains("README.txt", names);
            using var feedback = new StreamReader(zip.GetEntry("feedback.txt")!.Open());
            var notes = await feedback.ReadToEndAsync();
            Assert.Contains("section=Import from folder", notes, StringComparison.Ordinal);
            Assert.Contains("    Import stopped at 40 %.", notes, StringComparison.Ordinal);
        }
        finally
        {
            PearlLog.UseLibrary(null);
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Without_a_library_the_report_goes_to_the_computer_log_folder()
    {
        var zipPath = await new ProblemReportService(() => null).BuildReportAsync();
        try
        {
            Assert.Equal(PearlLog.ComputerFolder, Path.GetDirectoryName(zipPath));
            using var zip = ZipFile.OpenRead(zipPath);
            Assert.Contains("README.txt", zip.Entries.Select(entry => entry.FullName));
        }
        finally
        {
            File.Delete(zipPath);
        }
    }

    private static void WithLogFolder(Action<string> test)
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(folder);
        try
        {
            PearlLog.Flush();
            PearlLog.FolderOverride = folder;
            test(folder);
        }
        finally
        {
            PearlLog.Flush();
            PearlLog.FolderOverride = null;
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    private static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }
}
