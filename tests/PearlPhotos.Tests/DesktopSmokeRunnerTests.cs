using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

public sealed class DesktopSmokeRunnerTests
{
    [Fact]
    public async Task Smoke_runner_without_library_reports_onboarding_state_without_launching_window()
    {
        var settingsPath = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        var previous = Environment.GetEnvironmentVariable(PearlPhotos.Storage.AppSettingsService.SettingsPathEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(PearlPhotos.Storage.AppSettingsService.SettingsPathEnvironmentVariable, settingsPath);

            var result = await CaptureConsoleAsync(() => DesktopSmokeRunner.RunAsync(["--smoke-exit"]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Desktop smoke onboarding state:", result.StandardOutput);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PearlPhotos.Storage.AppSettingsService.SettingsPathEnvironmentVariable, previous);
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settingsPath)!);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Smoke_runner_loads_library_catalog_without_launching_window()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "smoke1.png"));

            var viewModel = new LibraryShellViewModel(confirmationService: new AcceptConfirmationService());
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            await viewModel.ImportFolderAsync();

            var result = await CaptureConsoleAsync(() => DesktopSmokeRunner.RunAsync(["--library", root, "--smoke-exit"]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Desktop smoke loaded library:", result.StandardOutput);
            Assert.Contains("Dashboard state: Library dashboard loaded", result.StandardOutput);
            Assert.Contains("Asset count: 1", result.StandardOutput);
            Assert.Contains("Timeline group count: 1", result.StandardOutput);
            Assert.Contains("First asset details loaded: smoke1.png", result.StandardOutput);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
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

    private sealed class AcceptConfirmationService : IUserConfirmationService
    {
        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null) => true;
    }
}
