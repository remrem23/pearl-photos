using System.Windows;

namespace PearlPhotos.Desktop;

/// <summary>
/// Attached settings of a photo tile (the tile button's template reads them).
/// </summary>
public static class PhotoTile
{
    /// <summary>
    /// The tile is a compact grid tile: smaller corner radius, mat inset, check circle and insets, and an icon-only media
    /// badge. Inherited, so the tile's check button sees it too. Home's tiles and large grid tiles leave it false.
    /// </summary>
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.RegisterAttached(
        "IsCompact",
        typeof(bool),
        typeof(PhotoTile),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>
    /// Shows the tile as if the mouse were over it. Only the design capture and tests set it (a mouse cannot be faked
    /// off screen); the app itself uses IsMouseOver. Inherited, so it can be set on the tile's ContentPresenter.
    /// </summary>
    public static readonly DependencyProperty ShowHoverStateProperty = DependencyProperty.RegisterAttached(
        "ShowHoverState",
        typeof(bool),
        typeof(PhotoTile),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsCompact(DependencyObject element) => (bool)element.GetValue(IsCompactProperty);

    public static void SetIsCompact(DependencyObject element, bool value) => element.SetValue(IsCompactProperty, value);

    public static bool GetShowHoverState(DependencyObject element) => (bool)element.GetValue(ShowHoverStateProperty);

    public static void SetShowHoverState(DependencyObject element, bool value) => element.SetValue(ShowHoverStateProperty, value);
}
