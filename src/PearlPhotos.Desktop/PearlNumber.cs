using System.Globalization;
using System.Windows.Data;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T150: a count written as Pearl's language writes it: "1 500" in Russian, "1,500" in English. Read at the moment it
/// is written, so a language applied after the window was made is followed. (WPF's own StringFormat={}{0:N0} uses the
/// element's language, fixed when Pearl starts.) T151: one place for every page, <see cref="PearlFormat"/>.
/// </summary>
public static class PearlNumber
{
    public static CultureInfo Culture => PearlFormat.Culture;

    public static string Format(long value) => PearlFormat.Number(value);
}

/// <summary>Binds a count to text through <see cref="PearlNumber"/> (the left menu's counters, Home's and Trash's numbers).</summary>
public sealed class PearlNumberConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        int number => PearlNumber.Format(number),
        long number => PearlNumber.Format(number),
        _ => value?.ToString() ?? ""
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
