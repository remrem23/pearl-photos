using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// Settings → Library → Library location: open another Pearl library or make a new one (T47), through the same open
/// path as the first start (<see cref="OpenLibraryCoreAsync"/>, <see cref="DesktopLibraryCoordinator.OpenOrCreateLibraryAsync"/>).
/// The library that was open is closed cleanly (background work and the health check stopped, its session lock
/// released) and left exactly as it was. Also: closing Pearl, with the weekly automatic catalog backup (T28).
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const string AutomaticBackupSetting = "AutomaticBackup";
    public static string SwitchLibraryReassurance => Strings.Library_SwitchReassurance;

    private ICommand? openAnotherLibraryCommand;
    private ICommand? createNewLibraryCommand;
    private bool settingsAutomaticCatalogBackup = true;
    private bool isNewEmptyLibrary;

    public ICommand OpenAnotherLibraryCommand
        => openAnotherLibraryCommand ??= new AsyncRelayCommand(OpenAnotherLibraryAsync, () => !IsBusy && LibraryWriteInProgress is null);

    public ICommand CreateNewLibraryCommand
        => createNewLibraryCommand ??= new AsyncRelayCommand(CreateNewLibraryAsync, () => !IsBusy && LibraryWriteInProgress is null);

    /// <summary>The last switch started from Settings (awaited by tests).</summary>
    internal Task LibrarySwitch { get; private set; } = Task.CompletedTask;

    /// <summary>What the automatic backup did when Pearl last closed in this process (null before that).</summary>
    internal AutomaticBackupOutcome? LastAutomaticBackup { get; private set; }

    /// <summary>Settings → Backups: "Automatic backup: weekly, when Pearl closes", saved at once.</summary>
    public bool SettingsAutomaticCatalogBackup
    {
        get => settingsAutomaticCatalogBackup;
        set
        {
            if (SetProperty(ref settingsAutomaticCatalogBackup, value))
            {
                healthMonitor?.SetAutomaticBackups(value);
                SaveUserSetting(AutomaticBackupSetting, settings => settings with { AutomaticCatalogBackup = value });
            }
        }
    }

    public bool IsAutomaticBackupSaved => savedSettingKey == AutomaticBackupSetting;

    public Task OpenAnotherLibraryAsync()
    {
        var selected = folderPickerService.PickFolder(ParentOfCurrentLibrary(), Strings.Library_PickExistingLibrary);
        return string.IsNullOrWhiteSpace(selected) ? Task.CompletedTask : LibrarySwitch = SwitchToLibraryAsync(selected, create: false);
    }

    public Task CreateNewLibraryAsync()
    {
        var selected = folderPickerService.PickFolder(ParentOfCurrentLibrary(), Strings.Library_PickNewLibraryFolder);
        return string.IsNullOrWhiteSpace(selected) ? Task.CompletedTask : LibrarySwitch = SwitchToLibraryAsync(selected, create: true);
    }

    /// <summary>
    /// Checks the chosen folder, asks, then closes the open library and opens (or makes) the chosen one. When the chosen
    /// library cannot be opened, the previous one is opened again.
    /// </summary>
    internal async Task SwitchToLibraryAsync(string folderPath, bool create)
    {
        if (LibraryWriteInProgress is { } writing)
        {
            ShowSwitchNotice(PearlText.Format(Strings.Library_SwitchWaitForWork, writing));
            return;
        }

        var current = currentPaths;
        var check = LibraryLocationPolicy.Check(folderPath, await CurrentLibraryFolderRootsAsync(current).ConfigureAwait(true));
        if (current is not null && string.Equals(check.Path, Path.TrimEndingDirectorySeparator(Path.GetFullPath(current.Root)), StringComparison.OrdinalIgnoreCase))
        {
            ShowSwitchNotice(Strings.Library_SwitchAlreadyOpen);
            return;
        }

        if (check.IsRefused)
        {
            ShowSwitchNotice(check.Problem!);
            return;
        }

        if (!create && !check.IsLibrary)
        {
            ShowSwitchNotice(Strings.Library_SwitchNotALibrary);
            return;
        }

        if (!ConfirmLibraryLocation(check))
        {
            return;
        }

        var name = Path.GetFileName(check.Path);
        // One sentence per case (Russian word order): "Pearl closes "A" and opens the library "B"." or "Opens the library "B"."
        var closingName = current is null ? null : Path.GetFileName(current.Root);
        var (title, opening, verb) = check.IsLibrary
            ? (PearlText.Format(Strings.Library_SwitchOpenTitle, name),
                closingName is null
                    ? PearlText.Format(Strings.Library_SwitchOpens, name)
                    : PearlText.Format(Strings.Library_SwitchClosesAndOpens, closingName, name),
                Strings.Library_SwitchOpenButton)
            : (PearlText.Format(Strings.Library_SwitchCreateTitle, name),
                closingName is null
                    ? PearlText.Format(Strings.Library_SwitchMakes, name)
                    : PearlText.Format(Strings.Library_SwitchClosesAndMakes, closingName, name),
                Strings.Library_SwitchCreateButton);
        if (!confirmationService.Confirm(
                title,
                opening,
                verb,
                ConfirmationKind.Normal,
                PearlIconKind.FolderOpen,
                [
                    new ConfirmationLine(PearlIconKind.Folder, ShortenPathMiddle(check.Path, 60), check.Path),
                    new ConfirmationLine(PearlIconKind.Privacy, SwitchLibraryReassurance)
                ]))
        {
            ShowSwitchNotice(Strings.Library_SwitchNothingChanged);
            return;
        }

        await SwitchCoreAsync(check.Path, current?.Root, created: !check.IsLibrary).ConfigureAwait(true);
    }

    /// <summary>
    /// Closing Pearl (the window is already gone): background work stops, the weekly automatic catalog backup runs when
    /// it is due and turned on, then the library's session ends. Never throws: a failed backup is recorded for Library
    /// Health and closing goes on.
    /// </summary>
    /// <param name="sessionEnding">
    /// T132: Windows is ending the session and gives a few seconds: the iPhone helper gets a moment (Windows ends it with
    /// Pearl's job), the weekly backup waits for the next close, and the library's session is closed first of all.
    /// </param>
    /// <summary>T137: Pearl begins to close; the reason is kept with the library's session for the next start.</summary>
    public void NoteClosing(string reason) => coordinator.NoteSessionClosing(reason);

    public async Task ExitAsync(bool sessionEnding = false)
    {
        StopUpdateChecks();
        // T171: a download of the new version stops with Pearl, without a question; what came stays for the next Install.
        CancelUpdateDownload();
        var paths = currentPaths;
        iphoneThumbnails?.Dispose();
        iphoneThumbnails = null;
        // T92 (T85 review, 8): an iPhone import, scan or check stops with Pearl, the way Stop stops it (the helper
        // finishes the item it is on; what it copied stays). A helper still running when Pearl's process ends is ended
        // by Windows (Pearl's job), so none reads on for hours without a window.
        iphoneImportStop?.Cancel();
        iphoneScanCancellation?.Cancel();
        iphoneCheckStop?.Cancel();
        await HelperJob.WaitForHelpersAsync(sessionEnding ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(5)).ConfigureAwait(true);
        try
        {
            await StopLibraryServicesAsync().ConfigureAwait(true);
            // T137: nothing writes the catalog any more: the close is recorded now, not after the weekly catalog copy.
            coordinator.NoteSessionWorkStopped();
            if (paths is not null && !sessionEnding)
            {
                LastAutomaticBackup = await coordinator.RunAutomaticCatalogBackupAsync(paths, appSettings.AutomaticCatalogBackup).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (paths is not null)
            {
                await AutomaticCatalogBackup.RecordFailureAsync(paths, ex.Message).ConfigureAwait(true);
            }
        }
        finally
        {
            coordinator.CloseLibrarySession();
        }
    }

    private async Task SwitchCoreAsync(string target, string? previous, bool created)
    {
        try
        {
            EnterBusy();
            SettingsNotice = "";
            // The open library goes first: background work, reading the iPhone, the health check and its session (the lock)
            // end.
            iphoneThumbnails?.Dispose();
            iphoneThumbnails = null;
            await StopIPhoneCheckAndWaitAsync().ConfigureAwait(true);
            await StopLibraryServicesAsync().ConfigureAwait(true);
            coordinator.CloseLibrarySession();
            try
            {
                await OpenLibraryCoreAsync(target, saveLastLibrary: true, CancellationToken.None).ConfigureAwait(true);
                // A new library opens on its empty state, whose button adds the first folder.
                isNewEmptyLibrary = created;
                RaiseCatalogEmptyState();
                StatusMessage = created
                    ? $"New library created in {target}. Add a folder to start."
                    : $"Opened library: {target}.";
            }
            catch (Exception ex) when (previous is not null && ex is not OutOfMemoryException)
            {
                var reason = ex is LibraryLockException ? Strings.Library_SwitchOpenElsewhere : ex.Message;
                await OpenLibraryCoreAsync(previous, saveLastLibrary: true, CancellationToken.None).ConfigureAwait(true);
                ShowSwitchNotice(PearlText.Format(Strings.Library_SwitchFailedReopened, target, reason));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowSwitchNotice(PearlText.Format(Strings.Library_SwitchFailed, ex.Message));
        }
        finally
        {
            LeaveBusy();
        }
    }

    private async Task<IReadOnlyList<string>> CurrentLibraryFolderRootsAsync(LibraryPaths? paths)
    {
        if (paths is null)
        {
            return [];
        }

        try
        {
            return (await coordinator.GetLibraryFoldersAsync(paths, includeInactive: true).ConfigureAwait(true))
                .Where(folder => folder.Kind != LibraryFolderKind.InternalOriginals)
                .Select(folder => new LibraryFolderRowViewModel(folder, paths.Root).AbsoluteRootPath)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return [];
        }
    }

    private string? ParentOfCurrentLibrary()
        => currentPaths is { } paths ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(paths.Root)) : null;

    /// <summary>
    /// What writes to the open library's catalog right now and is not stopped by closing it: a folder being added, an
    /// iPhone import. Switching and restoring wait for it (T91): it used to go on writing into the closed catalog, or
    /// into the one restored under it. Null when nothing does.
    /// </summary>
    internal string? LibraryWriteInProgress
        => IsLibraryIndexing ? Strings.Library_WritingFolderAdded
            : IsIPhoneImportInProgress ? Strings.Library_WritingIPhoneImport
            : IsIPhoneScanInProgress ? Strings.Library_WritingIPhoneRead
            : null;

    /// <summary>Switch and restore are open again, or closed, as work that writes to the library starts and ends.</summary>
    private void RaiseLibraryLifecycleCommands()
    {
        foreach (var command in new[] { openAnotherLibraryCommand, createNewLibraryCommand, restoreBackupCommand, restoreLatestBackupCommand })
        {
            switch (command)
            {
                case AsyncRelayCommand asyncCommand:
                    asyncCommand.RaiseCanExecuteChanged();
                    break;
                case RelayCommand relayCommand:
                    relayCommand.RaiseCanExecuteChanged();
                    break;
            }
        }
    }

    /// <summary>Reading the iPhone in the background stops and is waited for: its next steps would write to the library.</summary>
    private async Task StopIPhoneCheckAndWaitAsync()
    {
        iphoneCheckStop?.Cancel();
        try
        {
            await iphoneCheckTask.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ShowSwitchNotice(string message)
    {
        SettingsNotice = message;
        StatusMessage = message;
    }
}
