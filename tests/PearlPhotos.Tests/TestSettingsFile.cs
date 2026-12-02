using System.Runtime.CompilerServices;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T123: the tests never read or write this computer's real %LOCALAPPDATA%\Pearl Photos\settings.json (a person's own
/// Pearl may be installed here). A view model made without its own settings file uses one per test run under the test
/// temp folder, as run-local-verification.ps1 already does; a run that names a file (PEARL_PHOTOS_SETTINGS_PATH) keeps it.
/// </summary>
internal static class TestSettingsFile
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppSettingsService.SettingsPathEnvironmentVariable)))
        {
            var folder = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "settings-" + Environment.ProcessId);
            Directory.CreateDirectory(folder);
            Environment.SetEnvironmentVariable(AppSettingsService.SettingsPathEnvironmentVariable, Path.Combine(folder, "settings.json"));
        }
    }
}
