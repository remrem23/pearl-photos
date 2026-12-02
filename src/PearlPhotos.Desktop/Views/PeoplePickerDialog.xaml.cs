using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop.Views;

/// <summary>
/// T206: choose a person by name ("Merge with…", "This is…"). With <c>allowNew</c>, the search's words can make a new
/// person ("New person “Anna”", or one without a name yet).
/// </summary>
public partial class PeoplePickerDialog : Window
{
    private readonly IReadOnlyList<PersonCardViewModel> people;

    public PeoplePickerDialog(string title, IReadOnlyList<PersonSummary> people, bool allowNew)
    {
        InitializeComponent();
        DialogTitle.Text = title;
        Title = title;
        this.people = people.Select(person => new PersonCardViewModel(person)).ToList();
        PeopleList.ItemsSource = this.people;
        NewPersonButton.Visibility = allowNew ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => SearchBox.Focus();
    }

    /// <summary>The person chosen (null: a new one, or nothing).</summary>
    public string? ChosenPersonId { get; private set; }

    /// <summary>A new person's name ("" when none was written).</summary>
    public string? NewName { get; private set; }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        var text = SearchBox.Text.Trim();
        SearchHint.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        PeopleList.ItemsSource = text.Length == 0
            ? people
            : people.Where(person => person.DisplayName.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        NewPersonText.Text = text.Length == 0 ? Strings.People_NewPersonNoName : PearlText.Format(Strings.People_NewPersonNamed, text);
    }

    private void Choose()
    {
        if (PeopleList.SelectedItem is PersonCardViewModel person)
        {
            ChosenPersonId = person.PersonId;
            DialogResult = true;
        }
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e) => Choose();

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Choose();
            e.Handled = true;
        }
    }

    private void NewPerson_Click(object sender, RoutedEventArgs e)
    {
        NewName = SearchBox.Text.Trim();
        DialogResult = true;
    }

    private void Title_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
