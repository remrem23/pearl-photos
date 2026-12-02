using System.Windows;
using System.Windows.Controls;

namespace PearlPhotos.Desktop;

/// <summary>
/// A menu item's header (T185): text goes through <see cref="TextTemplate"/> (the menu's colours), anything that is
/// already drawn — an icon with its text — is shown as it is. A text template given to such a header would show the
/// name of its type ("System.Windows.Controls.StackPanel"), as the "?" menu did after T175.
/// </summary>
public sealed class MenuHeaderTemplateSelector : DataTemplateSelector
{
    private DataTemplate? textTemplate;

    /// <summary>
    /// Sealed when given, as a template set directly in a style is: shared by every menu of every window, it must not
    /// belong to the thread that first drew it.
    /// </summary>
    public DataTemplate? TextTemplate
    {
        get => textTemplate;
        set
        {
            if (value is { IsSealed: false })
            {
                value.Seal();
            }

            textTemplate = value;
        }
    }

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
        => item is UIElement ? null : TextTemplate;
}
