using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// Making and filling albums (T52): New album (the Albums page's main button and its empty state) asks for a name and
/// opens the new, empty album; an empty album's Add photos opens All photos ready to choose photos (every tile shows its
/// check), with a bar that says which album they go to.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private AlbumCardViewModel? albumBeingFilled;
    private ICommand? newAlbumCommand;
    private ICommand? addPhotosToAlbumCommand;
    private ICommand? addChosenPhotosToAlbumCommand;
    private ICommand? cancelAddingPhotosCommand;

    public ICommand NewAlbumCommand => newAlbumCommand ??= new AsyncRelayCommand(NewAlbumAsync, () => HasLibrary && !IsBusy);

    /// <summary>From an empty (or any) open album: All photos, ready to choose photos for it.</summary>
    public ICommand AddPhotosToAlbumCommand => addPhotosToAlbumCommand ??= new RelayCommand(
        parameter => StartAddingPhotos(parameter as AlbumCardViewModel ?? SelectedAlbum),
        () => HasLibrary && !IsBusy);

    public ICommand AddChosenPhotosToAlbumCommand => addChosenPhotosToAlbumCommand ??= new AsyncRelayCommand(
        AddChosenPhotosToAlbumAsync,
        () => AlbumBeingFilled is not null && SelectedAssetCount > 0 && !IsBusy);

    public ICommand CancelAddingPhotosCommand => cancelAddingPhotosCommand ??= new RelayCommand(_ => StopAddingPhotos(reopen: true));

    /// <summary>The album the chosen photos go to, while All photos is open for it.</summary>
    public AlbumCardViewModel? AlbumBeingFilled
    {
        get => albumBeingFilled;
        private set
        {
            if (SetProperty(ref albumBeingFilled, value))
            {
                OnPropertyChanged(nameof(IsAddingPhotosToAlbum));
                OnPropertyChanged(nameof(AddingPhotosHint));
                OnPropertyChanged(nameof(AddChosenPhotosLabel));
                OnPropertyChanged(nameof(IsAssetSelectionMode));
                OnPropertyChanged(nameof(IsLibrarySelectionBarVisible));
                RaiseCommandState();
                RaiseAlbumFlowCommands();
            }
        }
    }

    private void RaiseAlbumFlowCommands()
    {
        (newAlbumCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (addPhotosToAlbumCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (addChosenPhotosToAlbumCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    public bool IsAddingPhotosToAlbum => AlbumBeingFilled is not null;

    /// <summary>"Choose photos for “Trip”, then add them." / "3 items chosen for “Trip”."</summary>
    public string AddingPhotosHint => AlbumBeingFilled is not { } album
        ? ""
        : SelectedAssetCount == 0
            ? PearlText.Format(Strings.Albums_ChoosePhotosFor, album.Name)
            : PearlText.Plural(Strings.Albums_ChosenFor, SelectedAssetCount, album.Name);

    public string AddChosenPhotosLabel => AlbumBeingFilled is { } album
        ? PearlText.Format(Strings.Albums_AddToNamed, album.Name)
        : Strings.AlbumPicker_AddToAlbum;

    private async Task NewAlbumAsync()
    {
        if (!HasLibrary)
        {
            return;
        }

        var paths = RequirePaths();
        AlbumSummary? created = null;
        var names = Albums.Select(album => album.Name).ToArray();
        var saved = await albumPickerService.NameNewAlbumAsync(names, async name =>
        {
            try
            {
                created = await coordinator.CreateAlbumAsync(paths, name).ConfigureAwait(true);
                return null;
            }
            catch (AlbumNameTakenException ex)
            {
                return Reason(ex);
            }
            catch (ArgumentException)
            {
                return Strings.AlbumRename_EnterName;
            }
            catch (LibraryLockException)
            {
                return Strings.Albums_LibraryBusy;
            }
        }).ConfigureAwait(true);

        if (!saved || created is null)
        {
            StatusMessage = Strings.Albums_NewCancelled;
            return;
        }

        await RunGuardedAsync(() => RefreshAlbumsCoreAsync(CancellationToken.None), Strings.Albums_RefreshFailed).ConfigureAwait(true);
        if (Albums.FirstOrDefault(album => string.Equals(album.AlbumId, created.AlbumId, StringComparison.Ordinal)) is { } card)
        {
            await OpenAlbumAsync(card).ConfigureAwait(true);
        }

        ShowResult(PearlText.Format(Strings.Albums_Created, created.Name));
    }

    private void StartAddingPhotos(AlbumCardViewModel? album)
    {
        if (album is null)
        {
            return;
        }

        ClearAssetSelection();
        NavigateToPage(AllPhotosNavigation);
        AlbumBeingFilled = album;
    }

    private async Task AddChosenPhotosToAlbumAsync()
    {
        if (AlbumBeingFilled is not { } album)
        {
            return;
        }

        // The photos chosen for the album, never the one a menu was opened on.
        var chosen = multiSelectedAssetIds.Count > 0 ? multiSelectedAssetIds.ToArray() : GetActionAssetIds();
        await RunGuardedAsync(async () =>
        {
            var paths = RequirePaths();
            foreach (var assetId in chosen)
            {
                await coordinator.AddAssetToAlbumAsync(paths, album.AlbumId, assetId).ConfigureAwait(true);
            }

            await RefreshAlbumsCoreAsync(CancellationToken.None).ConfigureAwait(true);
        }, Strings.Albums_AddFailed).ConfigureAwait(true);

        StopAddingPhotos(reopen: true);
        ShowResult(PearlText.Plural(Strings.Albums_AddedTo, chosen.Count, album.Name));
    }

    /// <summary>Leaves choosing photos for an album; back in the album when <paramref name="reopen"/>.</summary>
    private void StopAddingPhotos(bool reopen)
    {
        if (AlbumBeingFilled is not { } album)
        {
            return;
        }

        AlbumBeingFilled = null;
        ClearAssetSelection();
        if (reopen && Albums.FirstOrDefault(card => string.Equals(card.AlbumId, album.AlbumId, StringComparison.Ordinal)) is { } card)
        {
            _ = OpenAlbumAsync(card);
        }
    }
}
