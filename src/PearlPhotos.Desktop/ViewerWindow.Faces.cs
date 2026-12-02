using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.Views;

namespace PearlPhotos.Desktop;

/// <summary>
/// T206 (mock T194 §7): a click on a face's frame corrects who it is: "This is…" (someone else, or a new person) or
/// "This is not Anna" (a lasting no). The same answers as the Review tab.
/// </summary>
public partial class ViewerWindow
{
    private void FaceFrame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement frame || frame.DataContext is not ViewerFaceViewModel face || ViewModel is not { } viewer)
        {
            return;
        }

        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = frame };
        var someone = new MenuItem { Header = Strings.People_ItsSomeone };
        someone.Click += async (_, _) =>
        {
            var people = await viewer.PeopleForChoiceAsync();
            var dialog = new PeoplePickerDialog(Strings.People_ItsTitle, people.Where(person => person.PersonId != face.Face.PersonId).ToList(), allowNew: true) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                Tell(await viewer.CorrectFaceAsync(face, dialog.ChosenPersonId, dialog.NewName, notThem: false));
            }
        };
        menu.Items.Add(someone);
        if (face.Face.PersonId is not null)
        {
            var notThem = new MenuItem { Header = PearlText.Format(Strings.People_NotThisPerson, face.Label) };
            notThem.Click += async (_, _) => Tell(await viewer.CorrectFaceAsync(face, null, null, notThem: true));
            menu.Items.Add(notThem);
        }

        if (face.Face.IsManual)
        {
            // T208: a face marked by hand can be taken back (one Pearl found cannot: "Not them" answers for it).
            var remove = new MenuItem { Header = Strings.Viewer_RemoveMarkedFace };
            remove.Click += async (_, _) => await viewer.RemoveMarkedFaceAsync(face);
            menu.Items.Add(new Separator());
            menu.Items.Add(remove);
        }

        menu.IsOpen = true;
    }

    private Point? markStart;

    /// <summary>T208: the frame drawn, as fractions of the photo (the layer is exactly the photo's size), kept inside it.</summary>
    internal static FaceBox MarkedBox(Point start, Point end, Size layer)
    {
        if (layer.Width <= 0 || layer.Height <= 0)
        {
            return new FaceBox(0, 0, 0, 0);
        }

        var left = Math.Clamp(Math.Min(start.X, end.X), 0, layer.Width);
        var top = Math.Clamp(Math.Min(start.Y, end.Y), 0, layer.Height);
        var right = Math.Clamp(Math.Max(start.X, end.X), 0, layer.Width);
        var bottom = Math.Clamp(Math.Max(start.Y, end.Y), 0, layer.Height);
        return new FaceBox(left / layer.Width, top / layer.Height, (right - left) / layer.Width, (bottom - top) / layer.Height);
    }

    private void MarkFaceLayer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        markStart = e.GetPosition(MarkFaceLayer);
        MarkFaceLayer.CaptureMouse();
        ShowMarkRect(markStart.Value, markStart.Value);
        e.Handled = true;
    }

    private void MarkFaceLayer_MouseMove(object sender, MouseEventArgs e)
    {
        if (markStart is { } start && e.LeftButton == MouseButtonState.Pressed)
        {
            ShowMarkRect(start, e.GetPosition(MarkFaceLayer));
            e.Handled = true;
        }
    }

    private async void MarkFaceLayer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (markStart is not { } start || ViewModel is not { } viewer)
        {
            return;
        }

        e.Handled = true;
        var end = e.GetPosition(MarkFaceLayer);
        markStart = null;
        MarkFaceLayer.ReleaseMouseCapture();
        var box = MarkedBox(start, end, new Size(MarkFaceLayer.ActualWidth, MarkFaceLayer.ActualHeight));
        // A click without a drag (or a sliver) draws nothing: draw again.
        if (box.Width * MarkFaceLayer.ActualWidth < 12 || box.Height * MarkFaceLayer.ActualHeight < 12)
        {
            MarkFaceRect.Visibility = Visibility.Collapsed;
            return;
        }

        var people = await viewer.PeopleForChoiceAsync();
        var dialog = new PeoplePickerDialog(Strings.People_WhoIsThis, people, allowNew: true) { Owner = this };
        var chosen = dialog.ShowDialog() == true;
        MarkFaceRect.Visibility = Visibility.Collapsed;
        if (!chosen)
        {
            // Cancelled: the frame can be drawn again (Esc leaves marking).
            return;
        }

        var name = people.FirstOrDefault(person => person.PersonId == dialog.ChosenPersonId)?.Name;
        await viewer.MarkFaceAsync(box, dialog.ChosenPersonId, dialog.NewName, name);
    }

    private void MarkFaceLayer_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (markStart is not null)
        {
            markStart = null;
            MarkFaceRect.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowMarkRect(Point start, Point end)
    {
        var size = new Size(MarkFaceLayer.ActualWidth, MarkFaceLayer.ActualHeight);
        var box = MarkedBox(start, end, size);
        Canvas.SetLeft(MarkFaceRect, box.X * size.Width);
        Canvas.SetTop(MarkFaceRect, box.Y * size.Height);
        MarkFaceRect.Width = box.Width * size.Width;
        MarkFaceRect.Height = box.Height * size.Height;
        MarkFaceRect.Visibility = Visibility.Visible;
    }

    private void CancelMarkFace()
    {
        markStart = null;
        if (MarkFaceLayer.IsMouseCaptured)
        {
            MarkFaceLayer.ReleaseMouseCapture();
        }

        MarkFaceRect.Visibility = Visibility.Collapsed;
        if (ViewModel is { } viewer)
        {
            viewer.IsMarkingFace = false;
        }
    }

    /// <summary>"That face is no longer on the photo": said plainly, not as an error.</summary>
    private void Tell(string? notice)
    {
        if (notice is null)
        {
            return;
        }

        new PearlDialogWindow(new PearlDialogViewModel(Strings.People_WhoIsThis, notice, Strings.Common_Close, ConfirmationKind.Info)) { Owner = this }.ShowDialog();
    }
}
