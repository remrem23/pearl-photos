using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

/// <summary>Whether Windows uses its dark mode for apps, and when that changes.</summary>
public interface ISystemThemeSource
{
    bool AppsUseDarkTheme { get; }

    event EventHandler? Changed;
}

/// <summary>Windows' own setting (Settings → Personalization → Colors → "Choose your app mode").</summary>
public sealed class WindowsSystemThemeSource : ISystemThemeSource, IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public WindowsSystemThemeSource()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public event EventHandler? Changed;

    public bool AppsUseDarkTheme
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>
/// The app's theme, on the fly (T14b): Light, Dark, or Match Windows (it follows Windows' app mode as it changes). A theme
/// is a palette (a resource dictionary with the same keys as Pearl Light); switching replaces the palette in the
/// application's resources, and everything that refers to its keys with DynamicResource follows at once, in every open
/// window. The title bar goes dark with the dark palette (Pearl Dark, T14c). Photo overlays are the same in every theme.
/// </summary>
public sealed class ThemeManager
{
    // Made when used: the pack scheme exists only once WPF's Application does.
    public static Uri LightPalette => new("pack://application:,,,/PearlPhotos.Desktop;component/Themes/PearlGlassBrushes.xaml");
    public static Uri DarkPalette => new("pack://application:,,,/PearlPhotos.Desktop;component/Themes/PearlDarkBrushes.xaml");

    private readonly ResourceDictionary resources;
    private readonly ISystemThemeSource system;
    // The thread that made the manager (the app's UI thread): Windows' change arrives on its own thread and is applied here.
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private ResourceDictionary? lightPalette;
    private ResourceDictionary? darkPalette;

    // Every window that has loaded (main window, viewer, dialogs), held weakly: its title bar follows the theme from the
    // moment it shows, and again whenever the theme changes.
    private static readonly List<WeakReference<Window>> LoadedWindows = [];

    static ThemeManager()
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, args) =>
        {
            if (sender is not Window window)
            {
                return;
            }

            lock (LoadedWindows)
            {
                LoadedWindows.RemoveAll(entry => !entry.TryGetTarget(out _));
                LoadedWindows.Add(new WeakReference<Window>(window));
            }

            if (Current is { } current && current.dispatcher == window.Dispatcher)
            {
                SetDarkTitleBar(window, current.IsDark);
            }
        }));
    }

    public ThemeManager(ResourceDictionary resources, ISystemThemeSource system)
    {
        this.resources = resources ?? throw new ArgumentNullException(nameof(resources));
        this.system = system ?? throw new ArgumentNullException(nameof(system));
        system.Changed += (_, _) => RunOnUi(() =>
        {
            if ((ForcedChoice ?? Choice) == AppTheme.MatchWindows)
            {
                ApplyPalette();
            }
        });
    }

    /// <summary>The app's theme manager (null in tests that do not make one).</summary>
    public static ThemeManager? Current { get; private set; }

    /// <summary>Tests use their own manager (or none).</summary>
    internal static void UseForTests(ThemeManager? manager) => Current = manager;

    /// <summary>The theme chosen (Settings → General).</summary>
    public AppTheme Choice { get; private set; } = AppTheme.Light;

    /// <summary>A theme that wins over the chosen one (the design capture of each theme); null: the chosen one.</summary>
    public AppTheme? ForcedChoice { get; set; }

    /// <summary>The palette drawn now.</summary>
    public bool IsDark { get; private set; }

    /// <summary>The palette changed (after every open window has it).</summary>
    public event EventHandler? Changed;

    /// <summary>The app's manager over its resources, following Windows' app mode.</summary>
    public static ThemeManager Install(Application application)
    {
        var manager = new ThemeManager(
            application.Resources,
            new WindowsSystemThemeSource());
        Current = manager;
        return manager;
    }

    /// <summary>Uses this theme from now on: the palette is replaced at once, in every open window.</summary>
    public void Apply(AppTheme choice)
    {
        Choice = choice;
        ApplyPalette();
    }

    /// <summary>The palette that a choice draws now (Match Windows: Windows' app mode).</summary>
    public bool WantsDark(AppTheme choice)
        => choice == AppTheme.Dark || (choice == AppTheme.MatchWindows && system.AppsUseDarkTheme);

    private void ApplyPalette()
    {
        var dark = WantsDark(ForcedChoice ?? Choice);
        var palette = dark ? darkPalette ??= Load(DarkPalette) : lightPalette ??= FindOrLoadLight();
        var index = PaletteIndex();
        if (index >= 0 && !ReferenceEquals(resources.MergedDictionaries[index], palette))
        {
            resources.MergedDictionaries[index] = palette;
        }
        else if (index < 0)
        {
            resources.MergedDictionaries.Insert(0, palette);
        }

        var changed = IsDark != dark;
        IsDark = dark;
        // The open windows of this manager's thread (the app's UI thread; a test's own thread in tests).
        foreach (var window in OpenWindows())
        {
            SetDarkTitleBar(window, dark);
            PearlIcon.RefreshThemedLookups(window);
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private List<Window> OpenWindows()
    {
        var windows = new List<Window>();
        lock (LoadedWindows)
        {
            LoadedWindows.RemoveAll(entry => !entry.TryGetTarget(out _));
            foreach (var entry in LoadedWindows)
            {
                if (entry.TryGetTarget(out var window) && window.Dispatcher == dispatcher)
                {
                    windows.Add(window);
                }
            }
        }

        if (Application.Current is { } application && application.Dispatcher == dispatcher)
        {
            windows.AddRange(application.Windows.Cast<Window>().Where(window => !windows.Contains(window)));
        }

        return windows;
    }

    /// <summary>Whether a window's title bar is dark now (DWMWA_USE_IMMERSIVE_DARK_MODE), for tests.</summary>
    public static bool IsTitleBarDark(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        return handle != IntPtr.Zero && DwmGetWindowAttribute(handle, DwmUseImmersiveDarkMode, out var value, sizeof(int)) == 0 && value != 0;
    }

    private int PaletteIndex()
    {
        for (var index = 0; index < resources.MergedDictionaries.Count; index++)
        {
            var dictionary = resources.MergedDictionaries[index];
            if (ReferenceEquals(dictionary, lightPalette) || ReferenceEquals(dictionary, darkPalette) || IsPalette(dictionary.Source))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool IsPalette(Uri? source)
        => source is not null && (source.OriginalString.EndsWith("PearlGlassBrushes.xaml", StringComparison.OrdinalIgnoreCase)
                                  || source.OriginalString.EndsWith("PearlDarkBrushes.xaml", StringComparison.OrdinalIgnoreCase));

    private ResourceDictionary FindOrLoadLight()
    {
        foreach (var dictionary in resources.MergedDictionaries)
        {
            if (dictionary.Source is { } source && source.OriginalString.EndsWith("PearlGlassBrushes.xaml", StringComparison.OrdinalIgnoreCase))
            {
                return dictionary;
            }
        }

        return Load(LightPalette);
    }

    private static ResourceDictionary Load(Uri source) => new() { Source = source };

    private void RunOnUi(Action action)
    {
        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    /// <summary>A dark title bar for the dark palette (Windows 10 2004 and later; older ones ignore it).</summary>
    public static void SetDarkTitleBar(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var value = dark ? 1 : 0;
        if (DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref value, sizeof(int)) != 0)
        {
            DwmSetWindowAttribute(handle, DwmUseImmersiveDarkModeBefore20H1, ref value, sizeof(int));
        }
    }

    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeBefore20H1 = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
