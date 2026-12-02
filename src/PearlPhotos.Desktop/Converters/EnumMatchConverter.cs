using System.Globalization;
using System.Windows.Data;

namespace PearlPhotos.Desktop;

/// <summary>
/// T179: a radio option shows whether an enum value is the chosen one (the converter's parameter): ticking it chooses that
/// value; unticking it changes nothing (the other option's ticking does). One source for the choice, no group logic.
/// </summary>
public sealed class EnumMatchConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is not null && value.Equals(parameter);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? parameter : Binding.DoNothing;
}
