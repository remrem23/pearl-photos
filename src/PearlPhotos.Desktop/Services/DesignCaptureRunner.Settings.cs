using System.IO;
using System.Windows;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    private static readonly string[] SettingsSections =
    [
        LibraryShellViewModel.SettingsGeneralSection,
        LibraryShellViewModel.SettingsLibrarySection,
        LibraryShellViewModel.SettingsImportSection,
        LibraryShellViewModel.SettingsPrivacySection,
        LibraryShellViewModel.SettingsAdvancedSection
    ];

    /// <summary>
    /// Settings (settings-*, T26): each of the five sections (Backups is a page of its own, D45) and a setting just saved ("Saved" beside it). The capture's
    /// own temporary settings file and library only.
    /// </summary>
    private static async Task CaptureSettingsAsync(MainWindow window, LibraryShellViewModel viewModel, string outputDirectory)
    {
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        await viewModel.SettingsPageLoad.ConfigureAwait(true);
        if (viewModel.CurrentLibraryPath is { } library
            && !new CatalogBackupService().List(LibraryPaths.FromRoot(library)).Any(file => file.Kind == CatalogBackupKind.Automatic))
        {
            // The list shows each kind: an automatic backup (the weekly one Pearl makes when it closes) and a manual one.
            await new CatalogBackupService().CreateAsync(LibraryPaths.FromRoot(library), CatalogBackupKind.Automatic).ConfigureAwait(true);
            await Task.Delay(1100).ConfigureAwait(true);
        }

        if (!viewModel.DatabaseBackups.Any(backup => backup.Kind == "Manual"))
        {
            // The Backups section with a backup in its list (of the temporary library's catalog).
            await ExecuteAsync(viewModel, viewModel.BackupDatabaseCommand).ConfigureAwait(true);
        }

        if (viewModel.CurrentLibraryPath is { } memoryLibrary)
        {
            // iPhones Pearl remembers (T73b): a pretend one, with a few pretend files, so the list has a row.
            var store = new IPhoneMemoryStore(LibraryPaths.FromRoot(memoryLibrary));
            if ((await store.ListDevicesAsync().ConfigureAwait(true)).Count == 0)
            {
                var seen = DateTimeOffset.UtcNow.AddHours(-3);
                var device = await store.BeginVisitAsync("iphone-0123456789ab", "Design capture iPhone", "iPhone15,2", seen).ConfigureAwait(true);
                var files = Enumerable.Range(1, 1240)
                    .Select(number => new IPhoneFileFacts("Internal Storage/202610__", $"IMG_{number:0000}.HEIC", 2_000_000 + number, seen.AddMinutes(-number)))
                    .ToList();
                await store.SaveFolderAsync(device.Id, "Internal Storage/202610__", files, files.Count, seen).ConfigureAwait(true);
            }
        }

        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        await viewModel.SettingsPageLoad.ConfigureAwait(true);
        await viewModel.RefreshKnownIPhonesAsync().ConfigureAwait(true);

        foreach (var section in SettingsSections)
        {
            viewModel.SettingsSectionCommand.Execute(section);
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            var name = $"settings-{section.ToLowerInvariant()}.png";
            Save(window, Path.Combine(outputDirectory, name));
            Console.WriteLine($"Design capture saved: {name}  title '{viewModel.SettingsSectionTitle}'");
        }

        // A setting changed: saved at once, "Saved" beside it; then back as it was.
        viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsGeneralSection);
        var corners = viewModel.SelectedThumbnailCornerStyle;
        viewModel.SelectedThumbnailCornerStyle = corners == ThumbnailCornerStyle.Rounded ? ThumbnailCornerStyle.Square : ThumbnailCornerStyle.Rounded;
        await viewModel.SettingsSave.ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        Save(window, Path.Combine(outputDirectory, "settings-general-saved.png"));
        Console.WriteLine($"Design capture saved: settings-general-saved.png  saved {viewModel.IsTileCornersSaved}");
        viewModel.SelectedThumbnailCornerStyle = corners;
        await viewModel.SettingsSave.ConfigureAwait(true);

        // Open photos with Pearl (T57a) once registered: in memory only, the capture never touches Windows' registration.
        viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsGeneralSection);
        viewModel.RegisterOpenWithCommand.Execute(null);
        await viewModel.SettingsSave.ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        Save(window, Path.Combine(outputDirectory, "settings-general-open-with.png"));
        Console.WriteLine($"Design capture saved: settings-general-open-with.png  registered {viewModel.IsOpenWithRegistered}");
        viewModel.RemoveOpenWithCommand.Execute(null);
        await viewModel.SettingsSave.ConfigureAwait(true);

        // Restore… on a backup (T50): the confirmation, what happens and that the catalog of now is kept first.
        if (viewModel.DatabaseBackups.FirstOrDefault() is { } backup)
        {
            var restore = new RestoreBackupDialogViewModel(backup.BackupFilePath, backup.CreatedAtUtc, backup.Kind, backup.Size, DateTimeOffset.Now);
            SaveDialog(new RestoreBackupWindow(restore), Path.Combine(outputDirectory, "settings-restore-dialog.png"));
            Console.WriteLine($"Design capture saved: settings-restore-dialog.png  '{restore.BackupLine}'");
        }

        await CaptureLibrarySwitchAsync(window, viewModel, outputDirectory).ConfigureAwait(true);
    }

    /// <summary>
    /// Switching library (library-*, T47): a refused folder (other files in it), then Create new library in an empty
    /// folder of the capture's work folder (its empty state with Add folder…), then back to the capture's library.
    /// </summary>
    private static async Task CaptureLibrarySwitchAsync(MainWindow window, LibraryShellViewModel viewModel, string outputDirectory)
    {
        if (viewModel.CurrentLibraryPath is not { } original)
        {
            return;
        }

        var workFolder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(original))!;
        var withFiles = Directory.CreateDirectory(Path.Combine(workFolder, "Not a library")).FullName;
        File.WriteAllText(Path.Combine(withFiles, "notes.txt"), "Design capture: a folder with other files.");
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsLibrarySection);
        await viewModel.SwitchToLibraryAsync(withFiles, create: true).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        Save(window, Path.Combine(outputDirectory, "library-switch-refused.png"));
        Console.WriteLine($"Design capture saved: library-switch-refused.png  notice '{viewModel.SettingsNotice}'");

        var fresh = Path.Combine(workFolder, "New library " + Guid.NewGuid().ToString("N")[..6]);
        await viewModel.SwitchToLibraryAsync(fresh, create: true).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        Save(window, Path.Combine(outputDirectory, "library-new-empty.png"));
        Console.WriteLine($"Design capture saved: library-new-empty.png  '{viewModel.CatalogEmptyTitle}' / '{viewModel.CatalogEmptyActionText}'");
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsLibrarySection);
        await viewModel.SettingsPageLoad.ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        Save(window, Path.Combine(outputDirectory, "settings-library-new.png"));
        Console.WriteLine("Design capture saved: settings-library-new.png");

        await viewModel.SwitchToLibraryAsync(original, create: false).ConfigureAwait(true);
        await WaitForIdleAsync(viewModel).ConfigureAwait(true);
        Console.WriteLine($"Design capture: back on {viewModel.CurrentLibraryPath}");
    }

    /// <summary>
    /// The first run (first-run-*, T26): Welcome, Choose Library, Privacy, Start, with no theme step and no diagnostics
    /// switch. A window of its own on a settings file and a library made inside the capture's work folder.
    /// </summary>
    private static async Task CaptureFirstRunAsync(string? captureRoot, string outputDirectory)
    {
        if (captureRoot is null)
        {
            Console.WriteLine("First run capture skipped: not the capture's temporary library.");
            return;
        }

        var work = Path.Combine(captureRoot, "First run");
        Directory.CreateDirectory(work);
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(work, "settings.json")));
        var window = new MainWindow
        {
            DataContext = viewModel,
            Width = CaptureWidth,
            Height = CaptureHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            ShowActivated = false
        };
        window.Show();
        try
        {
            await viewModel.StartAsync(null).ConfigureAwait(true);
            viewModel.OnboardingLibraryPath = Path.Combine(work, "Pearl Library");
            for (var step = 0; step < 4 && viewModel.IsOnboardingVisible; step++)
            {
                await WaitForIdleAsync(viewModel).ConfigureAwait(true);
                var name = $"first-run-{step + 1}-{viewModel.OnboardingStepLabel.ToLowerInvariant().Replace(' ', '-')}.png";
                Save(window, Path.Combine(outputDirectory, name));
                Console.WriteLine($"Design capture saved: {name}");
                if (step < 3)
                {
                    await ExecuteAsync(viewModel, viewModel.OnboardingContinueCommand).ConfigureAwait(true);
                }
            }
        }
        finally
        {
            window.Close();
        }

        await CaptureLibraryNeededAsync(work, outputDirectory).ConfigureAwait(true);
    }

    /// <summary>
    /// The screen asking for a library after the first run (first-run-library-needed, T53): the same words and check as
    /// the library step, with a folder that has other files in it (refused, so nothing is opened).
    /// </summary>
    private static async Task CaptureLibraryNeededAsync(string work, string outputDirectory)
    {
        var settingsPath = Path.Combine(work, "settings-library-needed.json");
        await new AppSettingsService(settingsPath).SaveAsync(new AppSettings { OnboardingCompleted = true }).ConfigureAwait(true);
        var notEmpty = Path.Combine(work, "Holiday photos");
        Directory.CreateDirectory(notEmpty);
        File.WriteAllText(Path.Combine(notEmpty, "notes.txt"), "Not a library.");
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsPath));
        var window = new MainWindow
        {
            DataContext = viewModel,
            Width = CaptureWidth,
            Height = CaptureHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            ShowActivated = false
        };
        window.Show();
        try
        {
            await viewModel.StartAsync(null).ConfigureAwait(true);
            viewModel.OnboardingLibraryPath = notEmpty;
            await WaitForIdleAsync(viewModel).ConfigureAwait(true);
            Save(window, Path.Combine(outputDirectory, "first-run-library-needed.png"));
            Console.WriteLine($"Design capture saved: first-run-library-needed.png  welcome {viewModel.WelcomeVisible}, refused {viewModel.IsOnboardingLocationRefused}");
        }
        finally
        {
            window.Close();
        }
    }
}
