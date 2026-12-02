using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

/// <summary>
/// T100 stage C (D29): the date of a DVD movie. A disc says nothing of when its tape was filmed, so the movie has no date
/// until the person gives one; it is kept in Pearl's catalog only (the files stay as they are). Clear takes it away.
/// </summary>
public partial class DvdDateWindow : Window
{
    public DvdDateWindow(DateTimeOffset? current)
    {
        InitializeComponent();
        DatePicker.SelectedDate = current?.LocalDateTime.Date;
        DatePicker.DisplayDate = current?.LocalDateTime.Date ?? new DateTime(1995, 1, 1);
        ClearButton.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The date chosen (noon local time, so no time zone moves it to another day); null to clear it.</summary>
    public DateTimeOffset? ChosenDate { get; private set; }

    /// <summary>Shows the dialog over Pearl's window; null when the person cancelled, else the chosen date (or clearing).</summary>
    public static (bool Changed, DateTimeOffset? Date) Ask(DateTimeOffset? current)
    {
        var dialog = new DvdDateWindow(current);
        return PearlDialogScrim.ShowModal(dialog) == true ? (true, dialog.ChosenDate) : (false, current);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (DatePicker.SelectedDate is not { } day)
        {
            DatePicker.Focus();
            return;
        }

        ChosenDate = new DateTimeOffset(day.Date.AddHours(12));
        DialogResult = true;
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        ChosenDate = null;
        DialogResult = true;
    }

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
