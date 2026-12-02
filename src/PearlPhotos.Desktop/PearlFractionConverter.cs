using System.Globalization;
using System.Windows.Data;

namespace PearlPhotos.Desktop;

/// <summary>
/// T155: a part of a height, at most a cap: "0.22|320" is 22 % of the value, never more than 320. iPhone Import's help
/// takes at most a part of the page, so on a 720 px screen the iPhone's line and the list keep their room.
/// </summary>
public sealed class PearlFractionConverter : IValueConverter
{
    public static PearlFractionConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var parts = (parameter as string ?? "1").Split('|');
        var fraction = double.Parse(parts[0], CultureInfo.InvariantCulture);
        var cap = parts.Length > 1 ? double.Parse(parts[1], CultureInfo.InvariantCulture) : double.PositiveInfinity;
        return value is double height && height > 0 ? Math.Min(cap, height * fraction) : cap;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
