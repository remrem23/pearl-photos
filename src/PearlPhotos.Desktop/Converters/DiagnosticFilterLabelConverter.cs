using System.Globalization;
using System.Windows.Data;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// The event log's filter (T86): the list holds the values code compares ("All", "Warnings", "Errors"); the drop-down
/// shows them in Pearl's language.
/// </summary>
public sealed class DiagnosticFilterLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value?.ToString() switch
        {
            "All" => Strings.Diagnostics_FilterAll,
            "Warnings" => Strings.Diagnostics_FilterWarnings,
            "Errors" => Strings.Diagnostics_FilterErrors,
            var other => other ?? ""
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
