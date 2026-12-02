using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PearlPhotos.Desktop;

/// <summary>
/// T186: the width of the row of fixed tiles that fits in a width ("250,16": tiles 250 wide, each with a 16 px gap on its
/// right): the Albums page's header ends where the cards end, its New album button above the last card, not at the
/// window's edge.
/// </summary>
public sealed class TileRowWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double available || double.IsNaN(available) || available <= 0
            || parameter is not string spec || spec.Split(',') is not [var tileText, var gapText]
            || !double.TryParse(tileText, NumberStyles.Float, CultureInfo.InvariantCulture, out var tile)
            || !double.TryParse(gapText, NumberStyles.Float, CultureInfo.InvariantCulture, out var gap))
        {
            return DependencyProperty.UnsetValue;
        }

        var tiles = Math.Max(1, Math.Floor(available / tile));
        return Math.Clamp(tiles * tile - gap, 0, available);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
