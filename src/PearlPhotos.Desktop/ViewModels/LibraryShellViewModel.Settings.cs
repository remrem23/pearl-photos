using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// Settings (T26): one page, six sections. Every setting is saved the moment it changes (a short "Saved" beside it);
/// what the page shows is what the settings file holds. Paths, storage, folders and backups are read again whenever the
/// page opens.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const string ThemeSetting = "Theme";
    public const string LanguageSetting = "Language";
    public const string TileCornersSetting = "TileCorners";
    public const string SkipDuplicatesSetting = "SkipDuplicates";
    public const string ImportFolderSetting = "ImportFolder";

    /// <summary>The local User Guide, shipped next to the app.</summary>
    public static string UserGuidePath => Path.Combine(AppContext.BaseDirectory, "Docs", "User Guide.md");

    public static string OnboardingPrivacyMessage => Strings.Settings_OnboardingPrivacyMessage;

    private readonly SemaphoreSlim settingsSaveGate = new(1, 1);
    private bool isApplyingAppSettings;
    private string savedSettingKey = "";
    private AppTheme selectedTheme = AppTheme.Light;
    private UiLanguage selectedUiLanguage = UiLanguage.Auto;
    private int savedSettingVersion;
    private string settingsNotice = "";
    private ICommand? dismissSettingsNoticeCommand;
    private string storageMediaText = "—";
    private string storageTotalText = "—";
    private string storageCatalogText = "—";
    private string storageThumbnailsText = "—";
    private string storageFreeSpaceText = "—";
    private string storageFreeSpaceDetail = "";
    private string importFolderName = Strings.Settings_NoImportFolder;
    private string importFolderPath = "";

    public ObservableCollection<SettingsDataLocationRow> SettingsDataLocations { get; } = [];

    /// <summary>The last save: awaited by tests (a change, then the file).</summary>
    public Task SettingsSave { get; private set; } = Task.CompletedTask;

    /// <summary>The last folder action (Remove): awaited by tests.</summary>
    public Task SettingsWork { get; private set; } = Task.CompletedTask;

    /// <summary>The page's last refresh when it opened: awaited by tests.</summary>
    public Task SettingsPageLoad { get; private set; } = Task.CompletedTask;

    public ICommand ShowLibraryInExplorerCommand { get; private set; } = null!;

    public ICommand OpenDataLocationCommand { get; private set; } = null!;

    public ICommand CopyDataLocationCommand { get; private set; } = null!;

    public ICommand OpenBackupsFolderCommand { get; private set; } = null!;

    public ICommand OpenUserGuideCommand { get; private set; } = null!;

    public ICommand UseFolderForImportsCommand { get; private set; } = null!;

    public ICommand RemoveFolderCommand { get; private set; } = null!;

    public ICommand OpenFolderInExplorerCommand { get; private set; } = null!;

    public ICommand SetThemeCommand { get; private set; } = null!;

    public ICommand SetTileCornersCommand { get; private set; } = null!;

    public ICommand SetUiLanguageCommand { get; private set; } = null!;

    /// <summary>
    /// General: the language (T86). Saved as soon as it changes; Pearl speaks it from its next start, so the page says so
    /// while the choice differs from the language this run speaks.
    /// </summary>
    public UiLanguage SelectedUiLanguage
    {
        get => selectedUiLanguage;
        set
        {
            if (SetProperty(ref selectedUiLanguage, value))
            {
                OnPropertyChanged(nameof(IsAutoUiLanguage));
                OnPropertyChanged(nameof(IsEnglishUiLanguage));
                OnPropertyChanged(nameof(IsRussianUiLanguage));
                OnPropertyChanged(nameof(IsUiLanguageRestartNeeded));
                SaveUserSetting(LanguageSetting, settings => settings with { UiLanguage = value });
            }
        }
    }

    public bool IsAutoUiLanguage => SelectedUiLanguage == UiLanguage.Auto;

    public bool IsEnglishUiLanguage => SelectedUiLanguage == UiLanguage.English;

    public bool IsRussianUiLanguage => SelectedUiLanguage == UiLanguage.Russian;

    public bool IsUiLanguageSaved => savedSettingKey == LanguageSetting;

    /// <summary>The chosen language is not the one Pearl speaks now: it comes with the next start.</summary>
    public bool IsUiLanguageRestartNeeded => !Equals(PearlLanguage.ResolveOnThisWindows(SelectedUiLanguage), PearlLanguage.Current);

    /// <summary>General: the theme (T14c, D15). Every window follows at once; saved as soon as it changes.</summary>
    public AppTheme SelectedTheme
    {
        get => selectedTheme;
        set
        {
            if (SetProperty(ref selectedTheme, value))
            {
                OnPropertyChanged(nameof(IsLightTheme));
                OnPropertyChanged(nameof(IsDarkTheme));
                OnPropertyChanged(nameof(IsMatchWindowsTheme));
                ThemeManager.Current?.Apply(value);
                SaveUserSetting(ThemeSetting, settings => settings with { Theme = value });
            }
        }
    }

    public bool IsLightTheme => SelectedTheme == AppTheme.Light;

    public bool IsDarkTheme => SelectedTheme == AppTheme.Dark;

    public bool IsMatchWindowsTheme => SelectedTheme == AppTheme.MatchWindows;

    public bool IsThemeSaved => savedSettingKey == ThemeSetting;

    public bool IsRoundedTileCorners => SelectedThumbnailCornerStyle == ThumbnailCornerStyle.Rounded;

    public bool IsSquareTileCorners => SelectedThumbnailCornerStyle == ThumbnailCornerStyle.Square;

    public bool IsTileCornersSaved => savedSettingKey == TileCornersSetting;

    public bool IsSkipDuplicatesSaved => savedSettingKey == SkipDuplicatesSetting;

    public bool IsImportFolderSaved => savedSettingKey == ImportFolderSetting;

    /// <summary>A problem or a result to tell on the page (the window has no status bar): a setting not saved, a folder not there.</summary>
    public string SettingsNotice
    {
        get => settingsNotice;
        private set
        {
            if (SetProperty(ref settingsNotice, value))
            {
                OnPropertyChanged(nameof(HasSettingsNotice));
            }
        }
    }

    public bool HasSettingsNotice => !string.IsNullOrWhiteSpace(SettingsNotice);

    /// <summary>The × on the page's notice (T115).</summary>
    public ICommand DismissSettingsNoticeCommand => dismissSettingsNoticeCommand ??= new RelayCommand(_ => SettingsNotice = "");

    public string StorageMediaText
    {
        get => storageMediaText;
        private set => SetProperty(ref storageMediaText, value);
    }

    public string StorageCatalogText
    {
        get => storageCatalogText;
        private set => SetProperty(ref storageCatalogText, value);
    }

    public string StorageThumbnailsText
    {
        get => storageThumbnailsText;
        private set => SetProperty(ref storageThumbnailsText, value);
    }

    public string StorageFreeSpaceText
    {
        get => storageFreeSpaceText;
        private set => SetProperty(ref storageFreeSpaceText, value);
    }

    public string StorageFreeSpaceDetail
    {
        get => storageFreeSpaceDetail;
        private set => SetProperty(ref storageFreeSpaceDetail, value);
    }

    /// <summary>Import: the folder iPhone imports copy into (the library folder marked "Used for imports").</summary>
    public string ImportFolderName
    {
        get => importFolderName;
        private set => SetProperty(ref importFolderName, value);
    }

    public string ImportFolderPath
    {
        get => importFolderPath;
        private set
        {
            if (SetProperty(ref importFolderPath, value))
            {
                OnPropertyChanged(nameof(HasImportFolder));
                OnPropertyChanged(nameof(HasNoImportFolder));
            }
        }
    }

    public bool HasImportFolder => !string.IsNullOrWhiteSpace(ImportFolderPath);

    public bool HasNoImportFolder => !HasImportFolder;

    public bool HasDatabaseBackups => DatabaseBackups.Count > 0;

    public bool HasNoDatabaseBackups => !HasDatabaseBackups;

    public bool HasManifestExportPath => !string.IsNullOrWhiteSpace(ManifestExportPath);

    private void InitializeSettingsCommands()
    {
        ShowLibraryInExplorerCommand = new RelayCommand(_ => OpenFolderSafely(currentPaths?.Root), () => HasLibrary);
        OpenDataLocationCommand = new RelayCommand(parameter => OpenFolderSafely(parameter?.ToString()), () => HasLibrary);
        CopyDataLocationCommand = new RelayCommand(parameter => CopyPathSafely(parameter?.ToString()), () => HasLibrary);
        OpenBackupsFolderCommand = new RelayCommand(_ => OpenBackupsFolder(), () => HasLibrary);
        OpenUserGuideCommand = new RelayCommand(_ => OpenUserGuide());
        UseFolderForImportsCommand = new RelayCommand(parameter =>
        {
            if (parameter is LibraryFolderRowViewModel row && row.IsActive && !row.IsDefaultImportDestination)
            {
                SelectedLibraryFolder = row;
                SettingsSave = SetDefaultSelectedLibraryFolderAsync();
            }
        }, () => HasLibrary && !IsBusy);
        RemoveFolderCommand = new RelayCommand(parameter =>
        {
            if (parameter is LibraryFolderRowViewModel row && row.CanRemove)
            {
                SelectedLibraryFolder = row;
                SettingsWork = RemoveSelectedLibraryFolderAsync();
            }
        }, () => HasLibrary && !IsBusy);
        OpenFolderInExplorerCommand = new RelayCommand(parameter =>
        {
            if (parameter is LibraryFolderRowViewModel row)
            {
                OpenFolderSafely(row.AbsoluteRootPath);
            }
        }, () => HasLibrary);
        SetThemeCommand = new RelayCommand(parameter =>
        {
            if (Enum.TryParse<AppTheme>(parameter?.ToString(), out var theme))
            {
                SelectedTheme = theme;
            }
        });
        SetUiLanguageCommand = new RelayCommand(parameter =>
        {
            if (Enum.TryParse<UiLanguage>(parameter?.ToString(), out var language))
            {
                SelectedUiLanguage = language;
            }
        });
        SetTileCornersCommand = new RelayCommand(parameter =>
        {
            if (Enum.TryParse<ThumbnailCornerStyle>(parameter?.ToString(), out var style))
            {
                SelectedThumbnailCornerStyle = style;
            }
        });
        DatabaseBackups.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasDatabaseBackups));
            OnPropertyChanged(nameof(HasNoDatabaseBackups));
        };
    }

    /// <summary>
    /// A setting the user changed: saved now, on top of what the file holds (so values saved elsewhere, such as the
    /// viewer's details panel, stay), then read back and shown with "Saved". Applying stored values is not a change.
    /// </summary>
    private void SaveUserSetting(string key, Func<AppSettings, AppSettings> change)
    {
        if (isApplyingAppSettings)
        {
            return;
        }

        SettingsSave = SaveUserSettingAsync(key, change);
    }

    private async Task SaveUserSettingAsync(string key, Func<AppSettings, AppSettings> change)
    {
        DismissErrorNotice();
        await settingsSaveGate.WaitAsync().ConfigureAwait(true);
        try
        {
            var stored = await appSettingsService.LoadAsync().ConfigureAwait(true);
            await appSettingsService.SaveAsync(change(stored)).ConfigureAwait(true);
            ApplyAppSettings(await appSettingsService.LoadAsync().ConfigureAwait(true));
            SettingsNotice = "";
            ShowSettingSaved(key);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not saved: the page goes back to what is stored, and says why.
            ApplyAppSettings(appSettings);
            SettingsNotice = PearlText.Format(Strings.Settings_ChangeNotSaved, Reason(ex));
        }
        finally
        {
            settingsSaveGate.Release();
        }
    }

    private void ShowSettingSaved(string key)
    {
        var version = ++savedSettingVersion;
        SetSavedSettingKey(key);
        _ = HideSettingSavedAsync(version);
    }

    private async Task HideSettingSavedAsync(int version)
    {
        await Task.Delay(TimeSpan.FromSeconds(2.5)).ConfigureAwait(true);
        if (version == savedSettingVersion)
        {
            SetSavedSettingKey("");
        }
    }

    private void SetSavedSettingKey(string key)
    {
        savedSettingKey = key;
        OnPropertyChanged(nameof(IsThemeSaved));
        OnPropertyChanged(nameof(IsUiLanguageSaved));
        OnPropertyChanged(nameof(IsTileCornersSaved));
        OnPropertyChanged(nameof(IsSkipDuplicatesSaved));
        OnPropertyChanged(nameof(IsImportFolderSaved));
        OnPropertyChanged(nameof(IsAutomaticBackupSaved));
        OnPropertyChanged(nameof(IsOpenWithSaved));
        OnPropertyChanged(nameof(IsCloseBehaviorSaved));
        OnPropertyChanged(nameof(IsUpdateCheckSaved));
        OnPropertyChanged(nameof(IsPeoplePauseOnBatterySaved));
    }

    /// <summary>Photos and videos, the catalog and the thumbnails: the library's size, everywhere it is shown (T51).</summary>
    internal static long LibraryTotalBytes(LibraryStorageSummary storage)
        => storage.MediaFilesSizeBytes + storage.DatabaseSizeBytes + (storage.ThumbnailCacheSizeBytes ?? 0);

    /// <summary>Settings → Storage's title: the library's size in all, which its parts add up to.</summary>
    public string StorageTotalText
    {
        get => storageTotalText;
        private set
        {
            if (SetProperty(ref storageTotalText, value))
            {
                OnPropertyChanged(nameof(StorageTitle));
            }
        }
    }

    public string StorageTitle => storageTotalText == "—" ? Strings.Storage_Title : PearlText.Format(Strings.Storage_TitleTotal, storageTotalText);

    /// <summary>The storage card in plain words, and every place Pearl keeps something, named.</summary>
    private void ApplySettingsStorage(LibraryPaths paths, LibraryStorageSummary storage)
    {
        StorageMediaText = DesktopMetadataFormatter.FormatFileSize(storage.MediaFilesSizeBytes);
        StorageCatalogText = DesktopMetadataFormatter.FormatFileSize(storage.DatabaseSizeBytes);
        StorageThumbnailsText = FormatOptionalBytes(storage.ThumbnailCacheSizeBytes);
        StorageTotalText = DesktopMetadataFormatter.FormatFileSize(LibraryTotalBytes(storage));
        StorageFreeSpaceText = "—";
        StorageFreeSpaceDetail = "";
        try
        {
            var driveRoot = Path.GetPathRoot(Path.GetFullPath(paths.Root));
            if (!string.IsNullOrWhiteSpace(driveRoot) && new DriveInfo(driveRoot) is { IsReady: true, TotalSize: > 0 } drive)
            {
                StorageFreeSpaceText = DesktopMetadataFormatter.FormatFileSize(drive.AvailableFreeSpace);
                StorageFreeSpaceDetail = PearlText.Format(Strings.Storage_FreeSpaceDetail, DesktopMetadataFormatter.FormatFileSize(drive.TotalSize), driveRoot.TrimEnd('\\'));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The drive's free space is informational.
        }

        OnPropertyChanged(nameof(HealthStorageLine));
        SettingsDataLocations.Clear();
        foreach (var row in new[]
                 {
                     new SettingsDataLocationRow(Strings.Settings_LocationLibrary, Strings.Settings_LocationLibraryText, paths.Root),
                     new SettingsDataLocationRow(Strings.Settings_LocationCatalog, Strings.Settings_LocationCatalogText, paths.Database),
                     new SettingsDataLocationRow(Strings.Settings_LocationBackups, Strings.Settings_LocationBackupsText, paths.DatabaseBackups),
                     new SettingsDataLocationRow(Strings.Settings_LocationOriginals, Strings.Settings_LocationOriginalsText, paths.Originals),
                     new SettingsDataLocationRow(Strings.Settings_LocationThumbnails, Strings.Settings_LocationThumbnailsText, paths.ThumbnailCache),
                     new SettingsDataLocationRow(Strings.Settings_LocationCache, Strings.Settings_LocationCacheText, paths.Cache),
                     new SettingsDataLocationRow(Strings.Settings_LocationSidecars, Strings.Settings_LocationSidecarsText, paths.Sidecars),
                     new SettingsDataLocationRow(Strings.Settings_LocationLogs, Strings.Settings_LocationLogsText, paths.Logs)
                 })
        {
            SettingsDataLocations.Add(row);
        }
    }

    private void ApplyImportFolder(IEnumerable<LibraryFolder> folders)
    {
        var destination = folders.FirstOrDefault(folder => folder.IsActive && folder.IsDefaultImportDestination);
        ImportFolderName = destination?.DisplayName ?? Strings.Settings_NoImportFolder;
        ImportFolderPath = destination?.RootPath ?? "";
    }

    /// <summary>
    /// The Settings buttons that need an open library (T115: they were made before the library opened and never asked
    /// again, so "Show in Explorer" by the library location stayed pale for good).
    /// </summary>
    private void RaiseSettingsCommands()
    {
        foreach (var command in new[]
                 {
                     ShowLibraryInExplorerCommand, OpenDataLocationCommand, CopyDataLocationCommand, OpenBackupsFolderCommand,
                     UseFolderForImportsCommand, RemoveFolderCommand, OpenFolderInExplorerCommand, openDiagnosticReportFolderCommand
                 }.OfType<RelayCommand>())
        {
            command.RaiseCanExecuteChanged();
        }
    }

    private void OpenFolderSafely(string? path)
    {
        DismissErrorNotice();
        try
        {
            folderActionService.OpenFolder(path ?? "");
            SettingsNotice = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SettingsNotice = PearlText.Format(Strings.Settings_CouldNotOpenFolder, ex.Message);
        }
    }

    private void CopyPathSafely(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            folderActionService.CopyText(path);
            SettingsNotice = PearlText.Format(Strings.Settings_PathCopied, path);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            SettingsNotice = PearlText.Format(Strings.Settings_CouldNotCopyPath, ex.Message);
        }
    }

    private void OpenBackupsFolder()
    {
        // Part of every library's layout (Database/Backups): opened, never created here.
        if (currentPaths is { } paths)
        {
            OpenFolderSafely(paths.DatabaseBackups);
        }
    }

    private void OpenUserGuide()
    {
        try
        {
            folderActionService.OpenDocument(UserGuidePath);
            SettingsNotice = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SettingsNotice = PearlText.Format(Strings.Settings_CouldNotOpenGuide, ex.Message);
        }
    }
}

/// <summary>One place Pearl keeps something: its name, what it holds, and its path (open in Explorer, copy).</summary>
public sealed record SettingsDataLocationRow(string Label, string Description, string Path)
{
    /// <summary>The path as shown: its end kept (the folder's own name), the middle shortened.</summary>
    public string ShortPath => LibraryShellViewModel.ShortenPathMiddle(Path, 72);
}
