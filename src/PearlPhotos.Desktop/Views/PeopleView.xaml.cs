using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop.Views;

/// <summary>
/// T206: the People pages. The list and a person's photos are rows (virtualized); how many cards and photos fit a row
/// follows the width. Favorites are reordered by dragging a card onto another; Review answers with its keys.
/// </summary>
public partial class PeopleView : UserControl
{
    /// <summary>A card's width with its gap; a photo's.</summary>
    public const double CardPitch = 160;
    public const double TilePitch = 130;

    private PeoplePageViewModel? page;
    private Point dragStart;
    private PersonCardViewModel? dragCard;

    public PeopleView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as PeoplePageViewModel);
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>Tests: dialogs answer by themselves (null: the real windows).</summary>
    internal static Func<PeopleNameRequest, (bool Ok, string? Name, DateOnly? Birth)>? AnswerName { get; set; }

    internal static Func<PeoplePickRequest, (bool Ok, string? PersonId, string? NewName)>? AnswerPick { get; set; }

    internal static Func<PeopleConfirmRequest, bool>? AnswerConfirm { get; set; }

    private void Attach(PeoplePageViewModel? next)
    {
        if (page is { } old)
        {
            old.NameRequested -= OnNameRequested;
            old.PickRequested -= OnPickRequested;
            old.ConfirmRequested -= OnConfirmRequested;
        }

        page = next;
        if (next is null)
        {
            return;
        }

        next.NameRequested += OnNameRequested;
        next.PickRequested += OnPickRequested;
        next.ConfirmRequested += OnConfirmRequested;
        UpdateColumns();
    }

    private void OnNameRequested(object? sender, PeopleNameRequest request)
    {
        var (ok, name, birth) = AnswerName?.Invoke(request) ?? Ask();
        if (ok && page is { } p)
        {
            _ = p.SaveNameAsync(request.PersonId, name, birth, request.AskBirthDate);
        }

        (bool, string?, DateOnly?) Ask()
        {
            var dialog = new PeopleNameDialog(request.Name, request.BirthDate, request.AskBirthDate) { Owner = Window.GetWindow(this) };
            return dialog.ShowDialog() == true ? (true, dialog.PersonName, dialog.BirthDate) : (false, null, null);
        }
    }

    private void OnPickRequested(object? sender, PeoplePickRequest request)
    {
        var (ok, personId, newName) = AnswerPick?.Invoke(request) ?? Ask();
        if (ok)
        {
            _ = request.Chosen(personId, newName);
        }

        (bool, string?, string?) Ask()
        {
            var dialog = new PeoplePickerDialog(request.Title, request.People, request.AllowNew) { Owner = Window.GetWindow(this) };
            return dialog.ShowDialog() == true ? (true, dialog.ChosenPersonId, dialog.NewName) : (false, null, null);
        }
    }

    private void OnConfirmRequested(object? sender, PeopleConfirmRequest request)
    {
        var yes = AnswerConfirm?.Invoke(request) ?? Ask();
        if (yes)
        {
            _ = request.Confirmed();
        }

        bool Ask()
        {
            var dialog = new PearlDialogWindow(new PearlDialogViewModel(request.Title, request.Text, request.Yes, ConfirmationKind.Normal, PearlIconKind.ScanFace))
            {
                Owner = Window.GetWindow(this)
            };
            dialog.ShowDialog();
            return dialog.Confirmed;
        }
    }

    private void Lists_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateColumns();

    private void UpdateColumns()
    {
        if (page is null)
        {
            return;
        }

        var listWidth = PeopleRows.ActualWidth > 0 ? PeopleRows.ActualWidth : ActualWidth - 48;
        var photoWidth = PersonPhotoRows.ActualWidth > 0 ? PersonPhotoRows.ActualWidth : ActualWidth - 360;
        // The scroll bar keeps its room.
        page.SetColumns((int)Math.Max(1, (listWidth - 18) / CardPitch), (int)Math.Max(1, (photoWidth - 18) / TilePitch));
    }

    private static T? Of<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    private void OpenCard_Click(object sender, RoutedEventArgs e)
    {
        if (Of<PersonCardViewModel>(sender) is { } card)
        {
            page?.OpenPersonCommand.Execute(card);
        }
    }

    private void RenameCard_Click(object sender, RoutedEventArgs e)
    {
        if (Of<PersonCardViewModel>(sender) is { } card)
        {
            page?.RenameCardCommand.Execute(card);
            e.Handled = true;
        }
    }

    private void FavoriteCard_Click(object sender, RoutedEventArgs e)
    {
        if (Of<PersonCardViewModel>(sender) is { } card)
        {
            page?.ToggleFavoriteCommand.Execute(card);
        }
    }

    private void HideCard_Click(object sender, RoutedEventArgs e)
    {
        if (Of<PersonCardViewModel>(sender) is { } card)
        {
            page?.HideCommand.Execute(card);
        }
    }

    private void UnhideCard_Click(object sender, RoutedEventArgs e)
    {
        if (Of<PersonCardViewModel>(sender) is { } card)
        {
            page?.UnhideCommand.Execute(card);
        }
    }

    private void OpenPhoto_Click(object sender, RoutedEventArgs e)
    {
        if (Of<LibraryAssetTileViewModel>(sender) is { } tile)
        {
            page?.OpenPersonPhotoCommand.Execute(tile);
        }
    }

    private void MakeCover_Click(object sender, RoutedEventArgs e)
    {
        if (Of<LibraryAssetTileViewModel>(sender) is { } tile)
        {
            page?.MakeCoverCommand.Execute(tile);
        }
    }

    private void NotThem_Click(object sender, RoutedEventArgs e)
    {
        if (Of<LibraryAssetTileViewModel>(sender) is { } tile)
        {
            page?.NotThemCommand.Execute(tile);
        }
    }

    private void NotThemItem_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item && page is { } p)
        {
            item.Header = p.NotThemText;
            item.ToolTip = PearlText.Format(Strings.People_NotThemTip, p.PersonName);
        }
    }

    private void DismissNotice_Click(object sender, RoutedEventArgs e)
    {
        if (page is { } p)
        {
            p.Notice = "";
        }
    }

    private void RebuildDim_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => page?.CloseRebuildCommand.Execute(null);

    // Favorites: drag a favorite's card onto another (it takes that place) ------------------------------------------------

    private void Card_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = e.GetPosition(this);
        dragCard = Of<PersonCardViewModel>(sender) is { IsFavorite: true } card ? card : null;
    }

    private void Card_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (dragCard is null || e.LeftButton != MouseButtonState.Pressed || sender is not DependencyObject source)
        {
            return;
        }

        var moved = e.GetPosition(this) - dragStart;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var card = dragCard;
        dragCard = null;
        DragDrop.DoDragDrop(source, new DataObject(typeof(PersonCardViewModel), card), DragDropEffects.Move);
    }

    private void Card_DragOver(object sender, DragEventArgs e)
    {
        var target = Of<PersonCardViewModel>(sender);
        e.Effects = e.Data.GetData(typeof(PersonCardViewModel)) is PersonCardViewModel moved && target is { IsFavorite: true } && target != moved
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Card_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(PersonCardViewModel)) is PersonCardViewModel moved && Of<PersonCardViewModel>(sender) is { IsFavorite: true } target
            && moved.PersonId != target.PersonId && page is { } p)
        {
            _ = p.MoveFavoriteAsync(moved.PersonId, target.PersonId);
            e.Handled = true;
        }
    }

    // Review's keys (mock T194 §5) --------------------------------------------------------------------------------------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (page is not { IsReview: true } p || e.OriginalSource is TextBox)
        {
            return;
        }

        if (p.IsOneByOne)
        {
            ICommand? command = e.Key switch
            {
                Key.Enter => p.YesCommand,
                Key.Delete => p.NoCommand,
                Key.Right => p.NextFaceCommand,
                Key.Left => p.PreviousFaceCommand,
                _ => null
            };
            if (command?.CanExecute(null) == true)
            {
                command.Execute(null);
                e.Handled = true;
            }
        }
        else if (p.IsGrid)
        {
            var columns = Math.Max(1, (int)((ReviewGridFaces.ActualWidth + 1) / 120));
            switch (e.Key)
            {
                case Key.Left: p.MoveGrid(-1); e.Handled = true; break;
                case Key.Right: p.MoveGrid(+1); e.Handled = true; break;
                case Key.Up: p.MoveGrid(-columns); e.Handled = true; break;
                case Key.Down: p.MoveGrid(+columns); e.Handled = true; break;
                case Key.Delete: p.ToggleGridCurrent(); e.Handled = true; break;
                case Key.Enter when p.ConfirmGridCommand.CanExecute(null):
                    p.ConfirmGridCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
        }
    }
}
