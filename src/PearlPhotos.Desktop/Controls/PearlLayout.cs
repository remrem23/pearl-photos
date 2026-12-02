using System.Windows;

namespace PearlPhotos.Desktop;

/// <summary>
/// T190: the main window is low (a laptop's 1280 x 720): set on the window, inherited by every element in it, so a page
/// can show its compact form (Duplicates' summary in one line, Trash without its two number cards) and keep room for
/// its list. See <see cref="MainWindow.LowWindowHeight"/>.
/// </summary>
public static class PearlLayout
{
    public static readonly DependencyProperty IsLowWindowProperty = DependencyProperty.RegisterAttached(
        "IsLowWindow", typeof(bool), typeof(PearlLayout), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsLowWindow(DependencyObject element) => (bool)element.GetValue(IsLowWindowProperty);

    public static void SetIsLowWindow(DependencyObject element, bool value) => element.SetValue(IsLowWindowProperty, value);

    /// <summary>
    /// The main window is narrow (a laptop's 1280): an open album's Filters is its icon, so the album's name keeps room.
    /// See <see cref="MainWindow.NarrowWindowWidth"/>.
    /// </summary>
    public static readonly DependencyProperty IsNarrowWindowProperty = DependencyProperty.RegisterAttached(
        "IsNarrowWindow", typeof(bool), typeof(PearlLayout), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsNarrowWindow(DependencyObject element) => (bool)element.GetValue(IsNarrowWindowProperty);

    public static void SetIsNarrowWindow(DependencyObject element, bool value) => element.SetValue(IsNarrowWindowProperty, value);
}
