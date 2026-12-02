using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.QuickView;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// "Open photos with Pearl Photos?" (T110, D32): asked once after the first library, or answered on the installer's
/// last page (--open-photos-with-pearl). Yes registers Pearl for photos (not videos) for this Windows user, as Settings →
/// General → Register does, and opens Windows' Default apps page at Pearl, where the person confirms ("Set default").
/// Either answer is remembered, so it is never asked again.
/// </summary>
public static class OpenPhotosWithPearl
{
    public const string StartupFlag = "--open-photos-with-pearl";

    /// <summary>The uninstaller (T111): takes away the registration of this copy of Pearl, not of another copy.</summary>
    public const string RemoveFlag = "--remove-open-with";

    /// <summary>
    /// Uninstall: removes Pearl's registration when it is for <paramref name="executable"/> (this installed copy). A
    /// registration of another copy (a portable one, a developer build) is left alone. True when it was removed.
    /// </summary>
    public static bool RemoveIfThisCopy(FileAssociationRegistrar registrar, string executable)
    {
        var status = registrar.GetStatus();
        if (!status.IsRegistered || status.RegisteredExecutable is not { } registered
            || !string.Equals(Path.GetFullPath(registered), Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase))
        {
            PearlLog.Info("open-with", $"Uninstall: the registration is not for {executable}; left as it is.");
            return false;
        }

        registrar.Remove();
        PearlLog.Info("open-with", $"Uninstall: registration of {executable} removed.");
        return true;
    }

    public static string Title => Strings.OpenWith_AskTitle;

    public static string Message => Strings.OpenWith_AskMessage;

    public static string YesText => Strings.OpenWith_AskYes;

    public static string NotNowText => Strings.OpenWith_AskNotNow;

    /// <summary>Yes: registers Pearl for photos, opens the Default apps page, and remembers that it was asked.</summary>
    public static async Task<bool> SayYesAsync(FileAssociationRegistrar registrar, string executable, Action<string> openWindowsSettings, IAppSettingsService settings)
    {
        try
        {
            registrar.Remove();
            registrar.Register(executable, includeVideos: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            PearlLog.Warning("open-with", "Windows did not let Pearl register for photos.", ex);
            await RememberAsync(settings, registered: false).ConfigureAwait(false);
            return false;
        }

        await RememberAsync(settings, registered: true).ConfigureAwait(false);
        PearlLog.Info("open-with", $"Registered for photos: {executable}; Default apps page opened.");
        try
        {
            openWindowsSettings(FileAssociationRegistrar.DefaultAppsUri);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            PearlLog.Warning("open-with", "Windows' Default apps page did not open.", ex);
        }

        return true;
    }

    /// <summary>Not now: nothing is registered; only that it was asked.</summary>
    public static async Task SayNotNowAsync(IAppSettingsService settings)
    {
        await RememberAsync(settings, registered: null).ConfigureAwait(false);
        PearlLog.Info("open-with", "Asked to open photos with Pearl: not now.");
    }

    private static async Task RememberAsync(IAppSettingsService settings, bool? registered)
    {
        var stored = await settings.LoadAsync().ConfigureAwait(false);
        await settings.SaveAsync(stored with { OpenWithAsked = true, OpenWithRegistered = registered ?? stored.OpenWithRegistered }).ConfigureAwait(false);
    }
}
