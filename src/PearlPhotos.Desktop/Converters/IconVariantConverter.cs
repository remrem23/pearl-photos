using System.Globalization;
using System.Windows.Data;

namespace PearlPhotos.Desktop;

/// <summary>
/// A state flag to an icon variant: <c>true</c> draws the solid (Fill) icon, <c>false</c> the line (Regular) icon.
/// Used for the favorite heart: <c>Variant="{Binding IsFavorite, Converter={StaticResource FillWhenTrue}}"</c>.
/// </summary>
public sealed class IconVariantConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? PearlIconVariant.Fill : PearlIconVariant.Regular;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
