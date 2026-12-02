using System.Windows;
using System.Windows.Markup;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// Numbers and times as Pearl's language writes them (T151; before, as Windows' regional settings, D20, T51): WPF's own
/// bindings (a StringFormat with a date) use en-US unless told otherwise, while code uses <see cref="PearlFormat"/>. Every
/// element takes the language's culture, once, after the language is applied at start, so a page and the code beside it
/// write "50 000" and "1,5" the same way. (Counts are bound through <see cref="PearlNumberConverter"/>, which follows a
/// language applied later too.)
/// </summary>
public static class RegionalSettings
{
    private static bool applied;

    /// <summary>The language every element starts with (after the language is applied, before any window; once per process).</summary>
    public static XmlLanguage? Language { get; private set; }

    public static void Apply()
    {
        if (applied)
        {
            return;
        }

        applied = true;
        Language = XmlLanguage.GetLanguage(PearlFormat.Culture.IetfLanguageTag);
        // Text runs inherit their element's language.
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(Language));
    }
}
