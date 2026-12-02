using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop.Views;

/// <summary>T206: "Name and birthday" for a person (the birthday only on their page).</summary>
public partial class PeopleNameDialog : Window
{
    public PeopleNameDialog(string? name, DateOnly? birthDate, bool askBirthDate)
    {
        InitializeComponent();
        NameBox.Text = name ?? "";
        BirthPicker.SelectedDate = birthDate?.ToDateTime(TimeOnly.MinValue);
        BirthPart.Visibility = askBirthDate ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    /// <summary>The name written (null: none).</summary>
    public string? PersonName => string.IsNullOrWhiteSpace(NameBox.Text) ? null : NameBox.Text.Trim();

    public DateOnly? BirthDate => BirthPicker.SelectedDate is { } date ? DateOnly.FromDateTime(date) : null;

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Title_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
