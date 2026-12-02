using System.Windows;
using System.Windows.Controls;

namespace PearlPhotos.Desktop;

/// <summary>
/// The header every page starts with: the page's icon in a 40 px tile, the page title, an optional element next to the
/// title (the open album's "more" button), actions on the right (pill buttons, the grid toolbar) and a muted subtitle
/// under it all. Its look is the PageHeader style in Themes/PearlComponents.xaml.
/// </summary>
public sealed class PageHeader : Control
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(PearlIconKind), typeof(PageHeader), new FrameworkPropertyMetadata(PearlIconKind.Photos));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PageHeader), new FrameworkPropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(PageHeader), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty TitleAccessoryProperty = DependencyProperty.Register(
        nameof(TitleAccessory), typeof(object), typeof(PageHeader), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(
        nameof(Actions), typeof(object), typeof(PageHeader), new FrameworkPropertyMetadata(null));

    static PageHeader()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PageHeader), new FrameworkPropertyMetadata(typeof(PageHeader)));
        FocusableProperty.OverrideMetadata(typeof(PageHeader), new FrameworkPropertyMetadata(false));
    }

    public PearlIconKind Icon
    {
        get => (PearlIconKind)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>One line under the header (muted body text); hidden when empty.</summary>
    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    /// <summary>Shown right after the title, such as the open album's "more" button.</summary>
    public object? TitleAccessory
    {
        get => GetValue(TitleAccessoryProperty);
        set => SetValue(TitleAccessoryProperty, value);
    }

    /// <summary>The page's actions, on the right of the title row.</summary>
    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }
}
