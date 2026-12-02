using System.Windows;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

public partial class AlbumRenameWindow : Window
{
    private readonly AlbumRenameViewModel viewModel;
    private readonly Func<string, Task<string?>> save;

    public AlbumRenameWindow(AlbumRenameViewModel viewModel, Func<string, Task<string?>> save)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        this.save = save;
        DataContext = viewModel;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        NameTextBox.Focus();
        NameTextBox.SelectAll();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!viewModel.CanSave)
        {
            return;
        }

        viewModel.IsSaving = true;
        string? error;
        try
        {
            error = await save(viewModel.TrimmedName).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            viewModel.IsSaving = false;
        }

        if (error is null)
        {
            DialogResult = true;
            return;
        }

        viewModel.ShowSaveError(error);
        NameTextBox.Focus();
        NameTextBox.SelectAll();
    }

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
