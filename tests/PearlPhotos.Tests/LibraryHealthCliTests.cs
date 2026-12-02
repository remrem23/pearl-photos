using System.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using AppProgram = PearlPhotos.App.Program;

namespace PearlPhotos.Tests;

/// <summary>Library health and recovery through the command line, including a real second process.</summary>
public sealed class LibraryHealthCliTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task Second_process_cannot_open_a_library_that_is_open_and_sees_a_crash_as_abnormal()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            using (var held = new LibrarySessionService().Begin(paths))
            {
                var refused = await RunAppProcessAsync("--open-library-check", paths.Root);
                Assert.NotEqual(0, refused.ExitCode);
                Assert.Contains("already open in another Pearl Photos window", refused.StandardError, StringComparison.Ordinal);
                held.CloseCleanly();
            }

            var clean = await RunAppProcessAsync("--open-library-check", paths.Root);
            Assert.Equal(0, clean.ExitCode);
            Assert.Contains("Previous shutdown: Clean", clean.StandardOutput, StringComparison.Ordinal);

            Assert.Equal(0, (await RunAppProcessAsync("--simulate-crashed-session", paths.Root)).ExitCode);
            var afterCrash = await RunAppProcessAsync("--open-library-check", paths.Root);
            Assert.Equal(0, afterCrash.ExitCode);
            Assert.Contains("Previous shutdown: Abnormal", afterCrash.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Open state: Ready", afterCrash.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Cli_recovery_reports_damage_restores_only_with_confirmation_and_keeps_the_damaged_catalog()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);
            await using (var stream = new FileStream(paths.DatabaseFile, FileMode.Open, FileAccess.ReadWrite))
            {
                stream.SetLength(stream.Length / 2);
            }

            var status = await CaptureConsoleAsync(() => AppProgram.Main(["--recovery-status", paths.Root]));
            Assert.Equal(3, status.ExitCode);
            Assert.Contains("Catalog status: Truncated", status.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("valid (schema v", status.StandardOutput, StringComparison.Ordinal);

            var dryRun = await CaptureConsoleAsync(() => AppProgram.Main(["--restore-latest-backup", paths.Root]));
            Assert.Equal(0, dryRun.ExitCode);
            Assert.Contains("Nothing was changed", dryRun.StandardOutput, StringComparison.Ordinal);
            Assert.Equal(DatabaseHealthStatus.Truncated, (await new DatabaseHealthChecker().QuickCheckAsync(paths.DatabaseFile)).Status);

            var restored = await CaptureConsoleAsync(() => AppProgram.Main(["--restore-latest-backup", paths.Root, "--confirm"]));
            Assert.Equal(0, restored.ExitCode);
            Assert.Contains("Recovered from:", restored.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Original damaged catalog preserved at:", restored.StandardOutput, StringComparison.Ordinal);
            Assert.Equal(DatabaseHealthStatus.Healthy, (await new DatabaseHealthChecker().QuickCheckAsync(paths.DatabaseFile, runQuickCheck: true)).Status);

            var healthyAgain = await CaptureConsoleAsync(() => AppProgram.Main(["--restore-latest-backup", paths.Root, "--confirm"]));
            Assert.Contains("The catalog is healthy; nothing was restored", healthyAgain.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Cli_health_report_and_safe_repair_show_the_plan_before_changing_anything()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            Directory.CreateDirectory(Path.Combine(paths.ThumbnailCache, "zz"));
            var orphan = Path.Combine(paths.ThumbnailCache, "zz", "0123456789abcdef0123456789abcdef_0123456789ab.jpg");
            await File.WriteAllBytesAsync(orphan, [0xFF, 0xD8, 0xFF]);

            var report = await CaptureConsoleAsync(() => AppProgram.Main(["--library-health-report", paths.Root, "--deep"]));
            Assert.Equal(0, report.ExitCode);
            Assert.Contains("Library health:", report.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Category database: Healthy", report.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("Safe repair available: RemoveOrphanThumbnails", report.StandardOutput, StringComparison.Ordinal);

            var plan = await CaptureConsoleAsync(() => AppProgram.Main(["--repair-safe", paths.Root, "--deep"]));
            Assert.Contains("Nothing was changed", plan.StandardOutput, StringComparison.Ordinal);
            Assert.True(File.Exists(orphan));

            var applied = await CaptureConsoleAsync(() => AppProgram.Main(["--repair-safe", paths.Root, "--deep", "--confirm"]));
            Assert.Equal(0, applied.ExitCode);
            Assert.Contains("Repaired: RemoveOrphanThumbnails", applied.StandardOutput, StringComparison.Ordinal);
            Assert.False(File.Exists(orphan));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Cli_refuses_to_create_an_empty_catalog_over_a_library_that_had_one()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            await new CatalogBackupService().CreateAsync(paths, CatalogBackupKind.Manual);
            File.Delete(paths.DatabaseFile);

            var result = await CaptureConsoleAsync(() => AppProgram.Main(["--library-summary", paths.Root]));

            Assert.Equal(2, result.ExitCode);
            Assert.Contains("--recovery-status", result.StandardError, StringComparison.Ordinal);
            Assert.False(File.Exists(paths.DatabaseFile));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> RunAppProcessAsync(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "PearlPhotos.App.dll"));
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start PearlPhotos.App.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
        return (process.ExitCode, await output, await error);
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
}
