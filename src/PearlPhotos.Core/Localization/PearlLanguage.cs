using System.Globalization;

namespace PearlPhotos.Core.Localization;

/// <summary>Settings → General → Language (T86): Windows' language, or one chosen. It applies when Pearl next starts.</summary>
public enum UiLanguage
{
    Auto,
    English,
    Russian
}

/// <summary>
/// The language Pearl speaks (T86, D23): every word comes from <see cref="Strings"/>, in the language applied once at
/// start. Auto is Russian when Windows is in Russian, otherwise English. Numbers and times are written as the language
/// writes them (T151, <see cref="PearlFormat"/>; before, as Windows' regional settings, D20); dates and month names
/// follow the language (<see cref="DateCulture"/>).
/// </summary>
public static class PearlLanguage
{
    /// <summary>Windows' display language as Pearl found it, before any language was applied.</summary>
    private static readonly CultureInfo WindowsUiCulture = CultureInfo.CurrentUICulture;

    public static CultureInfo English { get; } = CultureInfo.GetCultureInfo("en-US");

    public static CultureInfo Russian { get; } = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>The language of every word Pearl shows.</summary>
    public static CultureInfo Current { get; private set; } = Resolve(UiLanguage.Auto, WindowsUiCulture);

    public static bool IsRussian => IsRussianCulture(Current);

    /// <summary>
    /// Dates and month names: Russian ones in Russian; in English the invariant culture, as Pearl always wrote them
    /// ("4 November 2026").
    /// </summary>
    public static CultureInfo DateCulture => IsRussian ? Russian : CultureInfo.InvariantCulture;

    /// <summary>What Auto means on this Windows.</summary>
    public static UiLanguage WindowsLanguage => IsRussianCulture(WindowsUiCulture) ? UiLanguage.Russian : UiLanguage.English;

    public static CultureInfo Resolve(UiLanguage choice, CultureInfo windowsUiCulture) => choice switch
    {
        UiLanguage.English => English,
        UiLanguage.Russian => Russian,
        _ => IsRussianCulture(windowsUiCulture) ? Russian : English
    };

    /// <summary>Pearl's language passed to the processes it starts (the iPhone helper): "English" or "Russian".</summary>
    public const string HelperLanguageVariable = "PEARL_PHOTOS_UI_LANGUAGE";

    /// <summary>The language a choice means on this Windows.</summary>
    public static CultureInfo ResolveOnThisWindows(UiLanguage choice) => Resolve(choice, WindowsUiCulture);

    /// <summary>Applies the language for this process: before any window, once at start (tests apply English).</summary>
    public static void Apply(UiLanguage choice)
    {
        var culture = Resolve(choice, WindowsUiCulture);
        Current = culture;
        Strings.Culture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
        Applied?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// A language was applied (at start; tests and the design capture apply one again): windows already open write their
    /// counts and check names again in it (T150).
    /// </summary>
    public static event EventHandler? Applied;

    private static bool IsRussianCulture(CultureInfo culture)
        => string.Equals(culture.TwoLetterISOLanguageName, "ru", StringComparison.OrdinalIgnoreCase);
}
