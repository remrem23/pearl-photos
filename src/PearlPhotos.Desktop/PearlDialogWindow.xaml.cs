using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PearlPhotos.Desktop;

/// <summary>
/// The Pearl dialog (T66): every question Pearl asks before it acts, over the main window, in the theme. The main button
/// names the action; Esc and Cancel close it. For a removal the button is the danger one and Cancel has the focus, so
/// Enter never deletes; otherwise Enter presses the action.
/// </summary>
public partial class PearlDialogWindow : Window
{
    public PearlDialogWindow(PearlDialogViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
        if (viewModel.IsDestructive)
        {
            ConfirmButton.Style = (Style)FindResource("PearlDangerSolidButtonStyle");
            ConfirmButton.IsDefault = false;
        }
    }

    public PearlDialogViewModel ViewModel { get; }

    /// <summary>True once the main button was pressed (by click or Enter); Esc, Cancel and the close button leave it false.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>
    /// The dialog's keys: Esc cancels; Enter presses the focused button, or the main button when no button has the focus —
    /// except for a removal, where the focus starts on Cancel and Enter only presses the action once it is focused.
    /// </summary>
    internal bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.Escape:
                Answer(false);
                return true;
            case Key.Enter:
                var focused = FocusManager.GetFocusedElement(this);
                Answer(focused == ConfirmButton || (focused is not Button && !ViewModel.IsDestructive));
                return true;
            default:
                return false;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && HandleKey(e.Key))
        {
            e.Handled = true;
        }
    }

    private void Answer(bool confirmed)
    {
        Confirmed = confirmed;
        Close();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsDestructive)
        {
            CancelButton.Focus();
        }
        else
        {
            ConfirmButton.Focus();
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => Answer(true);

    private void Cancel_Click(object sender, RoutedEventArgs e) => Answer(false);

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }
}
