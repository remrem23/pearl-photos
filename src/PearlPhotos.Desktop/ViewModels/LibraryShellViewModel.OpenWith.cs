using System.IO;
using System.Windows.Input;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.QuickView;

namespace PearlPhotos.Desktop;

/// <summary>
/// Settings → General → Open photos with Pearl (T57a): register Pearl in Windows' "Open with" and "Default apps" for the
/// current user, open Windows' default apps page at Pearl (only Windows can make Pearl the default), or remove it all.
/// The registrar is in memory unless the app hands it the real one, so tests and the design capture never touch the
/// owner's file associations.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const string OpenWithSetting = "OpenWith";

    private FileAssociationRegistrar fileAssociations = new(new InMemoryRegistryStore());
    private FileAssociationStatus openWithStatus = new(false, null);
    private string openWithNotice = "";

    /// <summary>Where the registration is written: the interactive app passes HKCU (<see cref="FileAssociationRegistrar.ForCurrentUser"/>).</summary>
    public FileAssociationRegistrar FileAssociations
    {
        get => fileAssociations;
        set
        {
            fileAssociations = value ?? throw new ArgumentNullException(nameof(value));
            RefreshOpenWithStatus();
        }
    }

    /// <summary>Opens a Windows Settings page (ms-settings:); a no-op unless the interactive app sets it.</summary>
    public Action<string> OpenWindowsSettings { get; set; } = _ => { };

    /// <summary>The program Windows should start; the running Pearl unless a test says otherwise.</summary>
    public string OpenWithExecutable { get; set; } = Environment.ProcessPath ?? "PearlPhotos.Desktop.exe";

    public ICommand RegisterOpenWithCommand { get; private set; } = null!;

    public ICommand OpenDefaultAppsCommand { get; private set; } = null!;

    public ICommand RemoveOpenWithCommand { get; private set; } = null!;

    public bool IsOpenWithRegistered => openWithStatus.IsRegistered;

    public bool IsOpenWithSaved => savedSettingKey == OpenWithSetting;

    public string OpenWithStatusText => !openWithStatus.IsRegistered
        ? Strings.QuickView_OpenWithNotRegistered
        : openWithStatus.PointsElsewhere(OpenWithExecutable)
            ? Strings.QuickView_OpenWithElsewhere
            : Strings.QuickView_OpenWithRegistered;

    public string OpenWithNotice
    {
        get => openWithNotice;
        private set
        {
            if (SetProperty(ref openWithNotice, value))
            {
                OnPropertyChanged(nameof(HasOpenWithNotice));
            }
        }
    }

    public bool HasOpenWithNotice => OpenWithNotice.Length > 0;

    private void InitializeOpenWithCommands()
    {
        RegisterOpenWithCommand = new RelayCommand(RegisterOpenWith, () => !IsOpenWithRegistered || openWithStatus.PointsElsewhere(OpenWithExecutable));
        OpenDefaultAppsCommand = new RelayCommand(OpenDefaultApps, () => IsOpenWithRegistered);
        RemoveOpenWithCommand = new RelayCommand(RemoveOpenWith, () => IsOpenWithRegistered);
        RefreshOpenWithStatus();
    }

    /// <summary>
    /// T110: asks "Open photos with Pearl Photos?" and says whether the answer was yes. Null (tests, the design capture,
    /// the smoke runs): never asked. The interactive app sets it to a Pearl dialog with "Not now".
    /// </summary>
    public Func<bool>? AskToOpenPhotosWithPearl { get; set; }

    /// <summary>After a library is open: the question once, unless it was asked before or Pearl is registered already.</summary>
    internal async Task AskToOpenPhotosOnceAsync()
    {
        if (AskToOpenPhotosWithPearl is not { } ask || IsOpenWithRegistered)
        {
            return;
        }

        var stored = await appSettingsService.LoadAsync().ConfigureAwait(true);
        if (stored.OpenWithAsked)
        {
            return;
        }

        if (ask())
        {
            if (!await OpenPhotosWithPearl.SayYesAsync(FileAssociations, OpenWithExecutable, OpenWindowsSettings, appSettingsService).ConfigureAwait(true))
            {
                OpenWithNotice = Strings.OpenWith_RegisterFailedTryAgain;
            }
        }
        else
        {
            await OpenPhotosWithPearl.SayNotNowAsync(appSettingsService).ConfigureAwait(true);
        }

        appSettings = await appSettingsService.LoadAsync().ConfigureAwait(true);
        RefreshOpenWithStatus();
    }

    private void RegisterOpenWith()
    {
        try
        {
            FileAssociations.Remove();
            FileAssociations.Register(OpenWithExecutable);
            OpenWithNotice = "";
            SaveUserSetting(OpenWithSetting, settings => settings with { OpenWithRegistered = true });
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            OpenWithNotice = PearlText.Format(Strings.QuickView_RegisterFailed, ex.Message);
        }

        RefreshOpenWithStatus();
    }

    private void OpenDefaultApps()
    {
        try
        {
            OpenWindowsSettings(FileAssociationRegistrar.DefaultAppsUri);
            OpenWithNotice = "";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            OpenWithNotice = PearlText.Format(Strings.QuickView_DefaultAppsFailed, ex.Message);
        }
    }

    private void RemoveOpenWith()
    {
        try
        {
            FileAssociations.Remove();
            OpenWithNotice = "";
            SaveUserSetting(OpenWithSetting, settings => settings with { OpenWithRegistered = false });
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            OpenWithNotice = PearlText.Format(Strings.QuickView_UnregisterFailed, ex.Message);
        }

        RefreshOpenWithStatus();
    }

    private void RefreshOpenWithStatus()
    {
        try
        {
            openWithStatus = FileAssociations.GetStatus();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            openWithStatus = new FileAssociationStatus(false, null);
        }

        OnPropertyChanged(nameof(IsOpenWithRegistered));
        OnPropertyChanged(nameof(OpenWithStatusText));
        (RegisterOpenWithCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (OpenDefaultAppsCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (RemoveOpenWithCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }
}
