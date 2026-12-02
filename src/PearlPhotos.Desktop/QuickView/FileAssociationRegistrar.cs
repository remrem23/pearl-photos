using System.IO;
using PearlPhotos.Core.Localization;
using System.Runtime.InteropServices;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>What Windows knows about Pearl for opening photos (Settings → General → Open photos with Pearl).</summary>
public sealed record FileAssociationStatus(bool IsRegistered, string? RegisteredExecutable)
{
    /// <summary>Registered, but for another copy of Pearl (the portable folder moved).</summary>
    public bool PointsElsewhere(string executable)
        => IsRegistered && !string.Equals(RegisteredExecutable, executable, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Registers Pearl for the current user (HKCU, no administrator rights) as an app that opens photos and videos: a
/// ProgID for each, an "Open with" entry for every extension, and Capabilities + RegisteredApplications so Pearl is
/// listed in Windows' "Default apps". Pearl never makes itself the default (Windows does not allow apps to): the user
/// chooses it there. Remove takes all of it away again and leaves no key behind; another app's values on the same
/// extension keys are never touched.
/// </summary>
public sealed class FileAssociationRegistrar
{
    public const string PhotoProgId = "PearlPhotos.Photo";
    public const string VideoProgId = "PearlPhotos.Video";
    public const string RegisteredApplicationName = "Pearl Photos";
    public const string CapabilitiesPath = @"Software\PearlPhotos\Capabilities";
    private const string OwnKeyPath = @"Software\PearlPhotos";
    private const string ClassesPath = @"Software\Classes";
    private const string RegisteredApplicationsPath = @"Software\RegisteredApplications";

    /// <summary>One change of the registration at a time in this process (Settings and the start-up check, T91).</summary>
    private static readonly object RegistryGate = new();

    private readonly IRegistryStore store;
    private readonly Action notifyShell;
    private readonly Func<string, bool> fileExists;

    /// <param name="notifyShell">Tells Explorer the associations changed; a no-op for test stores.</param>
    /// <param name="fileExists">Whether a registered Pearl is still there (tests).</param>
    public FileAssociationRegistrar(IRegistryStore store, Action? notifyShell = null, Func<string, bool>? fileExists = null)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.notifyShell = notifyShell ?? (() => { });
        this.fileExists = fileExists ?? File.Exists;
    }

    /// <summary>The real registration of this user: HKCU, and Explorer is told when it changes.</summary>
    public static FileAssociationRegistrar ForCurrentUser() => new(RegistryKeyStore.CurrentUser(), NotifyExplorer);

    public static IReadOnlyList<string> PhotoExtensions => QuickViewFormats.PhotoExtensions.Concat(QuickViewFormats.RawExtensions).ToArray();

    public static IReadOnlyList<string> VideoExtensions => QuickViewFormats.VideoExtensions;

    /// <summary>The ms-settings page of Pearl in "Default apps", where the user can choose Pearl for each type.</summary>
    public static string DefaultAppsUri => "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(RegisteredApplicationName);

    public FileAssociationStatus GetStatus()
    {
        var command = store.GetString(ProgIdPath(PhotoProgId) + @"\shell\open\command", "");
        var registered = command is not null && store.HasValue(RegisteredApplicationsPath, RegisteredApplicationName);
        return new FileAssociationStatus(registered, registered ? ExecutableFromCommand(command!) : null);
    }

    /// <param name="includeVideos">False for the first-run question (T110): photos only, videos keep their program.</param>
    public void Register(string executable, bool includeVideos = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        lock (RegistryGate)
        {
            RegisterCore(Path.GetFullPath(executable), includeVideos);
        }
    }

    private void RegisterCore(string executable, bool includeVideos = true)
    {
        var command = $"\"{executable}\" \"%1\"";
        var icon = $"\"{executable}\",0";

        foreach (var (progId, typeName) in new[] { (PhotoProgId, Strings.QuickView_PhotoTypeName), (VideoProgId, Strings.QuickView_VideoTypeName) }.Where(item => includeVideos || item.Item1 != VideoProgId))
        {
            var key = ProgIdPath(progId);
            store.SetString(key, "", typeName);
            store.SetString(key, "FriendlyTypeName", typeName);
            store.SetString(key + @"\DefaultIcon", "", icon);
            store.SetString(key + @"\shell\open", "FriendlyAppName", RegisteredApplicationName);
            store.SetString(key + @"\shell\open\command", "", command);
            store.SetString(key + @"\Application", "ApplicationName", RegisteredApplicationName);
            store.SetString(key + @"\Application", "ApplicationCompany", RegisteredApplicationName);
        }

        var application = ApplicationPath(executable);
        store.SetString(application, "FriendlyAppName", RegisteredApplicationName);
        store.SetString(application + @"\DefaultIcon", "", icon);
        store.SetString(application + @"\shell\open\command", "", command);

        store.SetString(CapabilitiesPath, "ApplicationName", RegisteredApplicationName);
        store.SetString(CapabilitiesPath, "ApplicationDescription", Strings.QuickView_ApplicationDescription);
        store.SetString(CapabilitiesPath, "ApplicationIcon", icon);
        foreach (var (extension, progId) in Extensions().Where(item => includeVideos || item.ProgId != VideoProgId))
        {
            store.SetString(ExtensionPath(extension) + @"\OpenWithProgids", progId, "");
            store.SetString(application + @"\SupportedTypes", extension, "");
            store.SetString(CapabilitiesPath + @"\FileAssociations", extension, progId);
        }

        store.SetString(RegisteredApplicationsPath, RegisteredApplicationName, CapabilitiesPath);
        notifyShell();
    }

    /// <summary>Takes away everything <see cref="Register"/> wrote, for any copy of Pearl, and the keys it leaves empty.</summary>
    public void Remove()
    {
        lock (RegistryGate)
        {
            RemoveCore();
        }
    }

    private void RemoveCore()
    {
        var registered = GetStatus().RegisteredExecutable;
        store.DeleteTree(ProgIdPath(PhotoProgId));
        store.DeleteTree(ProgIdPath(VideoProgId));
        foreach (var name in new[] { registered, Environment.ProcessPath }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            store.DeleteTree(ApplicationPath(name));
        }

        store.DeleteTree(CapabilitiesPath);
        store.DeleteValue(RegisteredApplicationsPath, RegisteredApplicationName);
        foreach (var (extension, progId) in Extensions())
        {
            store.DeleteValue(ExtensionPath(extension) + @"\OpenWithProgids", progId);
            DeleteIfEmpty(ExtensionPath(extension) + @"\OpenWithProgids");
            DeleteIfEmpty(ExtensionPath(extension));
        }

        // Keys that only Pearl's entries filled; a key with anything else in it (always so for the real HKCU's
        // Software and Software\Classes) stays.
        foreach (var key in new[] { OwnKeyPath, RegisteredApplicationsPath, ClassesPath + @"\Applications", ClassesPath, "Software" })
        {
            DeleteIfEmpty(key);
        }

        notifyShell();
    }

    /// <summary>
    /// After a portable Pearl moved: the registration follows it to the new folder, but only when the user had
    /// registered it (Settings), Windows has it for another path, and no Pearl is there any more. A copy started next to
    /// a Pearl that is still there (a test copy, an older one) leaves its registration alone (T91). True when it was
    /// updated.
    /// </summary>
    public bool FollowMovedExecutable(bool userRegistered, string executable)
    {
        if (!userRegistered)
        {
            return false;
        }

        lock (RegistryGate)
        {
            var status = GetStatus();
            if (!status.PointsElsewhere(Path.GetFullPath(executable))
                || status.RegisteredExecutable is { } registered && fileExists(registered))
            {
                return false;
            }

            RemoveCore();
            RegisterCore(Path.GetFullPath(executable));
            return true;
        }
    }

    private void DeleteIfEmpty(string key)
    {
        if (store.KeyExists(key) && store.IsEmpty(key))
        {
            store.DeleteTree(key);
        }
    }

    private static IEnumerable<(string Extension, string ProgId)> Extensions()
        => PhotoExtensions.Select(extension => (extension, PhotoProgId))
            .Concat(VideoExtensions.Select(extension => (extension, VideoProgId)));

    private static string ProgIdPath(string progId) => $@"{ClassesPath}\{progId}";

    private static string ExtensionPath(string extension) => $@"{ClassesPath}\{extension}";

    private static string ApplicationPath(string executable) => $@"{ClassesPath}\Applications\{Path.GetFileName(executable)}";

    internal static string? ExecutableFromCommand(string command)
    {
        var text = command.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }

        var space = text.IndexOf(' ');
        return space > 0 ? text[..space] : text;
    }

    private static void NotifyExplorer() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
