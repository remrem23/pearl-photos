using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

/// <summary>
/// The frame of an import page (Folder Import, iPhone Import): the page header with an "Import history" link on the
/// right, one main card whose content (this control's Content) changes with the page's state, and an action bar pinned
/// under it. The bar holds a status line on the left (<see cref="BarStatus"/>: a summary, or why the main button cannot
/// be used yet) and the buttons on the right (<see cref="BarActions"/>: secondary ones, then the one primary button).
/// Its look is the ImportPageLayout style in Themes/PearlComponents.xaml.
/// </summary>
public sealed class ImportPageLayout : ContentControl
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(PearlIconKind), typeof(ImportPageLayout), new FrameworkPropertyMetadata(PearlIconKind.FolderImport));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ImportPageLayout), new FrameworkPropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(ImportPageLayout), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty HistoryCommandProperty = DependencyProperty.Register(
        nameof(HistoryCommand), typeof(ICommand), typeof(ImportPageLayout), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty HistoryCommandParameterProperty = DependencyProperty.Register(
        nameof(HistoryCommandParameter), typeof(object), typeof(ImportPageLayout), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty BarStatusProperty = DependencyProperty.Register(
        nameof(BarStatus), typeof(object), typeof(ImportPageLayout), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty BarActionsProperty = DependencyProperty.Register(
        nameof(BarActions), typeof(object), typeof(ImportPageLayout), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty IsBarVisibleProperty = DependencyProperty.Register(
        nameof(IsBarVisible), typeof(bool), typeof(ImportPageLayout), new FrameworkPropertyMetadata(true));

    public static readonly DependencyProperty ShowcaseProperty = DependencyProperty.Register(
        nameof(Showcase), typeof(object), typeof(ImportPageLayout), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty IsCardFilledProperty = DependencyProperty.Register(
        nameof(IsCardFilled), typeof(bool), typeof(ImportPageLayout), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty IsDropHighlightedProperty = DependencyProperty.Register(
        nameof(IsDropHighlighted), typeof(bool), typeof(ImportPageLayout), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty IsHeaderVisibleProperty = DependencyProperty.Register(
        nameof(IsHeaderVisible), typeof(bool), typeof(ImportPageLayout), new FrameworkPropertyMetadata(true));

    static ImportPageLayout()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(ImportPageLayout), new FrameworkPropertyMetadata(typeof(ImportPageLayout)));
        FocusableProperty.OverrideMetadata(typeof(ImportPageLayout), new FrameworkPropertyMetadata(false));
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

    /// <summary>One line under the title: what the page does, with the page's one safety sentence.</summary>
    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    /// <summary>Opens the import history (the header link is hidden without a command).</summary>
    public ICommand? HistoryCommand
    {
        get => (ICommand?)GetValue(HistoryCommandProperty);
        set => SetValue(HistoryCommandProperty, value);
    }

    public object? HistoryCommandParameter
    {
        get => GetValue(HistoryCommandParameterProperty);
        set => SetValue(HistoryCommandParameterProperty, value);
    }

    /// <summary>The left of the action bar: a summary, progress words, or why the primary button is not available.</summary>
    public object? BarStatus
    {
        get => GetValue(BarStatusProperty);
        set => SetValue(BarStatusProperty, value);
    }

    /// <summary>The right of the action bar: secondary buttons, then the one primary button.</summary>
    public object? BarActions
    {
        get => GetValue(BarActionsProperty);
        set => SetValue(BarActionsProperty, value);
    }

    /// <summary>
    /// False in states whose actions belong to the card itself (nothing chosen yet, a result, an error): the bar is for a
    /// decision being made or work going on.
    /// </summary>
    public bool IsBarVisible
    {
        get => (bool)GetValue(IsBarVisibleProperty);
        set => SetValue(IsBarVisibleProperty, value);
    }

    /// <summary>
    /// Above the card, on every state: what the page is about (iPhone Import's device: its picture, name, status, numbers
    /// and safety line). It brings its own spacing to the card. Folder Import has none.
    /// </summary>
    public object? Showcase
    {
        get => GetValue(ShowcaseProperty);
        set => SetValue(ShowcaseProperty, value);
    }

    /// <summary>
    /// True while the card holds a list that scrolls by itself (iPhone Import's grid): the card fills the page's height
    /// instead of growing with its content, so the list gets a height and virtualizes.
    /// </summary>
    public bool IsCardFilled
    {
        get => (bool)GetValue(IsCardFilledProperty);
        set => SetValue(IsCardFilledProperty, value);
    }

    /// <summary>
    /// False where the showcase says what the page is and links to the history itself (iPhone Import's picker, T68): the
    /// page's title gives its height to the list.
    /// </summary>
    public bool IsHeaderVisible
    {
        get => (bool)GetValue(IsHeaderVisibleProperty);
        set => SetValue(IsHeaderVisibleProperty, value);
    }

    /// <summary>A folder is being dragged over the page: the card lights up (it takes the drop).</summary>
    public bool IsDropHighlighted
    {
        get => (bool)GetValue(IsDropHighlightedProperty);
        set => SetValue(IsDropHighlightedProperty, value);
    }
}
