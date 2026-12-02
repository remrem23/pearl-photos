using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PearlPhotos.Desktop.Views;

/// <summary>
/// Similar photos (T160): the keys go to the screen's model; comparing two, both shots share one zoom and one shift (the
/// wheel over a shot, the slider, dragging), drawn here as one transform on each.
/// </summary>
public partial class SimilarPhotosView : UserControl
{
    private SimilarPhotosViewModel? model;
    private Point? dragFrom;

    public SimilarPhotosView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as SimilarPhotosViewModel);
        IsVisibleChanged += (_, _) => FocusWhenShown();
        LeftPane.SizeChanged += (_, _) => ApplyZoom();
        RightPane.SizeChanged += (_, _) => ApplyZoom();
    }

    private void Attach(SimilarPhotosViewModel? next)
    {
        if (model is not null)
        {
            model.PropertyChanged -= Model_PropertyChanged;
        }

        model = next;
        if (model is not null)
        {
            model.PropertyChanged += Model_PropertyChanged;
        }

        ApplyCompare();
    }

    private void Model_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SimilarPhotosViewModel.IsCompare):
                ApplyCompare();
                break;
            case nameof(SimilarPhotosViewModel.Zoom) or nameof(SimilarPhotosViewModel.PanX) or nameof(SimilarPhotosViewModel.PanY):
                ApplyZoom();
                break;
            case nameof(SimilarPhotosViewModel.Mode):
                FocusWhenShown();
                break;
        }
    }

    private void FocusWhenShown()
    {
        if (IsVisible && model?.IsGroup == true)
        {
            Dispatcher.BeginInvoke(() => Focus(), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void ApplyCompare()
    {
        var compare = model?.IsCompare == true;
        ContenderColumn.Width = compare ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        // T169: the 2 px between the two panes is split between them, so both are the same width.
        LeftPane.Margin = compare ? new Thickness(0, 0, 1, 0) : new Thickness(0);
        RightPane.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        ApplyZoom();
    }

    /// <summary>One zoom and one shift for both shots: shifted by a part of their size, then scaled about the middle.</summary>
    private void ApplyZoom()
    {
        var compare = model?.IsCompare == true;
        var zoom = compare ? model!.Zoom : 1;
        Place(LeftImage, LeftPane, zoom, compare ? model!.PanX : 0, compare ? model!.PanY : 0);
        Place(RightImage, RightPane, zoom, compare ? model!.PanX : 0, compare ? model!.PanY : 0);
    }

    private static void Place(UIElement image, FrameworkElement pane, double zoom, double panX, double panY)
    {
        if (zoom <= 1.0001 && panX == 0 && panY == 0)
        {
            image.RenderTransform = System.Windows.Media.Transform.Identity;
            return;
        }

        var group = new TransformGroup();
        group.Children.Add(new TranslateTransform(panX * pane.ActualWidth, panY * pane.ActualHeight));
        group.Children.Add(new ScaleTransform(zoom, zoom));
        image.RenderTransform = group;
    }

    private void SimilarView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (model is null || !IsVisible)
        {
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (model.HandleKey(key, Keyboard.Modifiers.HasFlag(ModifierKeys.Control)))
        {
            e.Handled = true;
        }
    }

    private void Pane_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (model?.IsCompare != true)
        {
            return;
        }

        model.Zoom *= e.Delta > 0 ? 1.15 : 1 / 1.15;
        e.Handled = true;
    }

    private void Pane_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (model?.IsCompare != true || model.Zoom <= 1.0001 || sender is not IInputElement pane)
        {
            Focus();
            return;
        }

        dragFrom = e.GetPosition(this);
        pane.CaptureMouse();
        e.Handled = true;
    }

    private void Pane_MouseMove(object sender, MouseEventArgs e)
    {
        if (dragFrom is not { } from || model is null || sender is not FrameworkElement pane || pane.ActualWidth < 1)
        {
            return;
        }

        var now = e.GetPosition(this);
        model.PanBy((now.X - from.X) / (pane.ActualWidth * model.Zoom), (now.Y - from.Y) / (pane.ActualHeight * model.Zoom));
        dragFrom = now;
    }

    private void Pane_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (dragFrom is null)
        {
            return;
        }

        dragFrom = null;
        (sender as IInputElement)?.ReleaseMouseCapture();
    }
}
