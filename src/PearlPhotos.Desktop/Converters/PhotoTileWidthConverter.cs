using System.Globalization;
using System.Windows.Data;

namespace PearlPhotos.Desktop;

public sealed class PhotoTileWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var available = value is double width && !double.IsNaN(width) && width > 0
            ? width
            : 720d;
        const double gap = 14d;
        const double min = 184d;
        const double max = 314d;
        var columns = Math.Max(1, (int)Math.Floor((available + gap) / (min + gap)));
        var candidate = Math.Floor((available - (columns - 1) * gap) / columns);
        var tileWidth = Math.Max(min, Math.Min(max, candidate));
        return string.Equals(parameter?.ToString(), "Height", StringComparison.OrdinalIgnoreCase)
            ? Math.Round(tileWidth * 0.67)
            : tileWidth;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
