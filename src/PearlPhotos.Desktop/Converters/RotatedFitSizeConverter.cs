using System.Globalization;
using System.Windows.Data;

namespace PearlPhotos.Desktop;

/// <summary>
/// Size limit for an element that is turned by a layout rotation afterwards. Values: available width, available
/// height, rotation in degrees; parameter "Width" or "Height". A quarter turn swaps the limits so the turned
/// element still fits the available area.
/// </summary>
public sealed class RotatedFitSizeConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var width = values.Length > 0 ? AsSize(values[0]) : double.PositiveInfinity;
        var height = values.Length > 1 ? AsSize(values[1]) : double.PositiveInfinity;
        var degrees = values.Length > 2 && values[2] is int rotation ? ((rotation % 360) + 360) % 360 : 0;
        if (degrees is 90 or 270)
        {
            (width, height) = (height, width);
        }

        return string.Equals(parameter?.ToString(), "Height", StringComparison.OrdinalIgnoreCase) ? height : width;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static double AsSize(object value)
        => value is double size && !double.IsNaN(size) && size > 0 ? size : double.PositiveInfinity;
}
