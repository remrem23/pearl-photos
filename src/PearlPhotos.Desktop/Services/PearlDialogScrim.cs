using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PearlPhotos.Desktop;

/// <summary>
/// Pearl's dialogs over the main window (T66): the window owns the dialog and its page is dimmed while the dialog is open
/// (DialogScrimBrush of the theme), so the question stands in front and the page steps back. With no main window on
/// screen the dialog opens in the middle of the screen, without a dimmed page.
/// </summary>
public static class PearlDialogScrim
{
    public static bool? ShowModal(Window dialog)
    {
        var owner = Application.Current?.MainWindow is { IsVisible: true } main && !ReferenceEquals(main, dialog) ? main : null;
        dialog.Owner = owner;
        if (owner is null)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        var page = owner?.Content as UIElement;
        var layer = page is null ? null : AdornerLayer.GetAdornerLayer(page);
        var scrim = layer is null ? null : new ScrimAdorner(page!, owner!.TryFindResource("DialogScrimBrush") as Brush);
        if (scrim is not null)
        {
            layer!.Add(scrim);
        }

        try
        {
            return dialog.ShowDialog();
        }
        finally
        {
            if (scrim is not null)
            {
                layer!.Remove(scrim);
            }
        }
    }

    private sealed class ScrimAdorner(UIElement page, Brush? brush) : Adorner(page)
    {
        protected override void OnRender(DrawingContext drawingContext)
        {
            if (brush is not null)
            {
                drawingContext.DrawRectangle(brush, null, new Rect(AdornedElement.RenderSize));
            }
        }
    }
}
