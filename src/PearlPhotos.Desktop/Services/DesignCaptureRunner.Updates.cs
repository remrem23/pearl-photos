using System.IO;
using System.Windows;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// T119 (update-*): the one question about updates on Home, Settings → General → Updates (T153) with the switch on and
    /// when Pearl last checked, and a newer version's strip. No request is made: the newer version is written into the capture's own
    /// temporary settings, and the daily check is off in captures.
    /// </summary>
    private static async Task CaptureUpdatesAsync(MainWindow window, LibraryShellViewModel viewModel, string outputDirectory)
    {
        await viewModel.SaveUpdateSettingsAsync(settings => settings with
        {
            UpdateCheckConsent = null,
            UpdateLastCheckedUtc = null,
            UpdateAvailable = null,
            UpdateSkippedVersion = null
        }).ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveUpdate(window, viewModel, outputDirectory, "update-question.png", $"card {viewModel.IsUpdateConsentCardVisible}");

        // "Yes, check": the card goes; Settings → General → Updates shows the switch on and the last check (T153: reached
        // as Privacy's "Update settings" link reaches it).
        await viewModel.SaveUpdateSettingsAsync(settings => settings with
        {
            UpdateCheckConsent = true,
            UpdateLastCheckedUtc = DateTimeOffset.UtcNow.AddMinutes(-42)
        }).ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        await viewModel.SettingsPageLoad.ConfigureAwait(true);
        viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsPrivacySection);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveUpdate(window, viewModel, outputDirectory, "update-privacy-link.png", "Privacy's link to General → Updates");
        viewModel.OpenUpdateSettings();
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        window.ScrollSettingsToUpdates();
        window.UpdateLayout();
        SaveUpdate(window, viewModel, outputDirectory, "update-settings-general.png",
            $"switch {viewModel.SettingsCheckForUpdates}, {viewModel.UpdateInstalledVersionText}, {viewModel.UpdateLastCheckedText}");

        // A newer version is out: the strip on Home (and the tray's line).
        var next = PearlVersion.TryParse(PearlRelease.Version, out var current) && current.IsPreRelease && int.TryParse(current.PreRelease[^1], out var beta)
            ? $"{current.Major}.{current.Minor}.{current.Patch}-{string.Join('.', current.PreRelease.Take(current.PreRelease.Count - 1))}.{beta + 1}"
            : "0.9.1";
        await viewModel.SaveUpdateSettingsAsync(settings => settings with
        {
            UpdateAvailable = new UpdateOffer
            {
                Version = next,
                PageUrl = $"https://github.com/{UpdateChecker.ReleasesRepository}/releases/tag/v{next}",
                SetupName = $"PearlPhotos-{next}-setup.exe",
                SetupUrl = $"https://github.com/{UpdateChecker.ReleasesRepository}/releases/download/v{next}/PearlPhotos-{next}-setup.exe",
                SetupSha256Url = $"https://github.com/{UpdateChecker.ReleasesRepository}/releases/download/v{next}/PearlPhotos-{next}-setup.exe.sha256"
            }
        }).ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveUpdate(window, viewModel, outputDirectory, "update-available.png", $"strip '{viewModel.UpdateAvailableText}', tray '{viewModel.UpdateTrayText}'");

        // T171: a slow download (~100 KB/s, as the owner had it): how far, how fast, the time left, Cancel, the browser.
        var speed = new UpdateDownloadSpeed();
        for (var second = 0; second <= 6; second++)
        {
            speed.Add(TimeSpan.FromSeconds(second), (12L * 1024 * 1024) + (second * 100L * 1024));
        }

        viewModel.ShowDownloadForCapture((12L * 1024 * 1024) + (600L * 1024), 96L * 1024 * 1024, speed);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        SaveUpdate(window, viewModel, outputDirectory, "update-downloading.png", $"'{viewModel.UpdateDownloadText}', slow {viewModel.IsUpdateDownloadSlow}, tray '{viewModel.UpdateTrayDownloadText}'");
        viewModel.EndDownloadForCapture();

        // As it was: the capture's settings answer "no" again.
        await viewModel.SaveUpdateSettingsAsync(settings => settings with { UpdateCheckConsent = false, UpdateAvailable = null }).ConfigureAwait(true);
    }

    private static void SaveUpdate(Window window, LibraryShellViewModel viewModel, string outputDirectory, string name, string state)
    {
        _ = viewModel;
        Save(window, Path.Combine(outputDirectory, name));
        Console.WriteLine($"Design capture saved: {name}  {state}");
    }
}
