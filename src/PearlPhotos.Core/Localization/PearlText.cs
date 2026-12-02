using System.Globalization;

namespace PearlPhotos.Core.Localization;

/// <summary>
/// Words with a number (T86): one resource holds every form of the phrase, separated by "|", and the number picks one
/// by the language's rule. English has two forms ("{0:N0} photo|{0:N0} photos"); Russian three: one, few, many
/// ("{0:N0} снимок|{0:N0} снимка|{0:N0} снимков" for 1, 2 and 5). {0} is the number; {1} and on are the other values.
/// </summary>
public static class PearlText
{
    /// <summary>The phrase for this number, its form chosen by the current language.</summary>
    public static string Plural(string forms, long count, params object?[] values)
    {
        var form = PickForm(forms, count, PearlLanguage.Current);
        if (values.Length == 0)
        {
            return string.Format(PearlFormat.Culture, form, count);
        }

        var arguments = new object?[values.Length + 1];
        arguments[0] = count;
        Array.Copy(values, 0, arguments, 1, values.Length);
        return string.Format(PearlFormat.Culture, form, arguments);
    }

    /// <summary>A resource with its values, numbers written as Pearl's language writes them (T151, <see cref="PearlFormat"/>).</summary>
    public static string Format(string format, params object?[] values)
        => string.Format(PearlFormat.Culture, format, values);

    /// <summary>The form for this number: 0 one, 1 few (Russian) or other (English), 2 many (Russian).</summary>
    public static int FormIndex(long count, CultureInfo language)
    {
        var n = Math.Abs(count);
        if (!string.Equals(language.TwoLetterISOLanguageName, "ru", StringComparison.OrdinalIgnoreCase))
        {
            return n == 1 ? 0 : 1;
        }

        var lastTwo = n % 100;
        var last = n % 10;
        if (last == 1 && lastTwo != 11)
        {
            return 0;
        }

        return last is >= 2 and <= 4 && lastTwo is < 12 or > 14 ? 1 : 2;
    }

    internal static string PickForm(string forms, long count, CultureInfo language)
    {
        var parts = forms.Split('|');
        var index = FormIndex(count, language);
        return parts[Math.Min(index, parts.Length - 1)];
    }

    /// <summary>
    /// A date in the current language: "4 November 2026", "4 ноября 2026". In Russian a name that begins it is written
    /// with a capital ("Ноябрь 2026", "Среда, 4 ноября"), as a title or a header would be.
    /// </summary>
    public static string Date(DateTime value, string format)
        => Capitalize(value.ToString(format, PearlLanguage.DateCulture));

    /// <inheritdoc cref="Date(DateTime, string)" />
    public static string Date(DateTimeOffset value, string format)
        => Capitalize(value.ToString(format, PearlLanguage.DateCulture));

    /// <summary>"Ноябрь 2026", "November 2026": a month and its year, as a header.</summary>
    public static string MonthYear(int year, int month) => Date(new DateTime(year, month, 1), "MMMM yyyy");

    private static string Capitalize(string text)
        => text.Length > 0 && char.IsLower(text[0])
            ? char.ToUpper(text[0], PearlLanguage.DateCulture) + text[1..]
            : text;
}
