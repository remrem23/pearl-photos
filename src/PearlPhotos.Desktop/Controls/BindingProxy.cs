using System.Windows;

namespace PearlPhotos.Desktop;

/// <summary>
/// Makes the page's view model reachable from templates by a resource reference, so thousands of tile bindings do
/// not each walk up the element tree to find the window (RelativeSource AncestorType lookups).
/// </summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new BindingProxy();
}
