using System.Text.RegularExpressions;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Album management in the desktop shell: rename, delete and remove-from-album update the cards and the open album in
/// place (no rebuild, no duplicate cards), and none of them deletes or trashes a photo.
/// </summary>
[Trait("Category", "Slow")]
public sealed class AlbumManagementViewModelTests
{
    [Fact]
    public async Task Album_commands_are_available_only_where_they_apply()
    {
        await using var library = await AlbumLibrary.CreateAsync(("Summer", 2));
        var viewModel = library.ViewModel;
        Assert.False(new LibraryShellViewModel().RenameAlbumCommand.CanExecute(null));

        Assert.True(viewModel.RenameAlbumCommand.CanExecute(null));
        Assert.True(viewModel.DeleteAlbumCommand.CanExecute(null));
        Assert.False(viewModel.RemoveSelectedFromAlbumCommand.CanExecute(null));
        Assert.False(viewModel.UndoAlbumRemovalCommand.CanExecute(null));

        await viewModel.OpenAlbumAsync(viewModel.Albums.Single());
        Assert.False(viewModel.IsAlbumSelectionBarVisible);
        Assert.False(viewModel.RemoveSelectedFromAlbumCommand.CanExecute(null));

        await viewModel.HandleAssetClickAsync(viewModel.AlbumAssets[0], controlPressed: false, shiftPressed: false);
        Assert.Equal(1, viewModel.AlbumSelectionCount);
        Assert.True(viewModel.IsAlbumSelectionBarVisible);
        Assert.True(viewModel.RemoveSelectedFromAlbumCommand.CanExecute(null));

        viewModel.ClearAlbumSelection();
        Assert.Equal(0, viewModel.AlbumSelectionCount);
        Assert.False(viewModel.RemoveSelectedFromAlbumCommand.CanExecute(null));

        // A selection in an album never reaches the library grid.
        await viewModel.HandleAssetClickAsync(viewModel.AlbumAssets[0], controlPressed: true, shiftPressed: false);
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        Assert.Equal(0, viewModel.SelectedAssetCount);
        Assert.False(viewModel.RemoveSelectedFromAlbumCommand.CanExecute(null));
    }

    [Fact]
    public async Task Rename_updates_the_card_and_the_open_album_title_in_place()
    {
        await using var library = await AlbumLibrary.CreateAsync(("Summer", 1), ("Trip", 0));
        var viewModel = library.ViewModel;
        var card = viewModel.Albums.Single(album => album.Name == "Summer");
        await viewModel.OpenAlbumAsync(card);
        library.Dialogs.NextNames.Enqueue("Beach 2020");

        await viewModel.RenameAlbumAsync(card);

        Assert.Same(card, viewModel.Albums.Single(album => album.AlbumId == card.AlbumId));
        Assert.Equal("Beach 2020", card.Name);
        Assert.Equal("Beach 2020", viewModel.AlbumsPageTitle);
        Assert.Same(card, viewModel.SelectedAlbum);
        Assert.Equal(["Beach 2020", "Trip"], viewModel.Albums.Select(album => album.Name));
        Assert.Equal(["Trip"], library.Dialogs.LastOtherNames);
        Assert.Equal("Beach 2020", (await new AlbumRepository(library.Paths).ListAsync()).Single(album => album.AlbumId == card.AlbumId).Name);
    }

    [Fact]
    public async Task Rename_to_a_taken_name_is_answered_next_to_the_field_and_changes_nothing()
    {
        await using var library = await AlbumLibrary.CreateAsync(("Summer", 0), ("Trip", 0));
        var viewModel = library.ViewModel;
        var trip = viewModel.Albums.Single(album => album.Name == "Trip");
        library.Dialogs.NextNames.Enqueue("SUMMER");

        await viewModel.RenameAlbumAsync(trip);

        Assert.Contains("already exists", Assert.Single(library.Dialogs.SaveErrors));
        Assert.Equal("Trip", trip.Name);
        Assert.Equal(2, viewModel.Albums.Count);
        Assert.Equal(0, library.Confirmations.CallCount);
    }

    [Fact]
    public async Task Deleting_the_open_album_returns_to_the_list_and_keeps_its_photos()
    {
        await using var library = await AlbumLibrary.CreateAsync(("Summer", 2), ("Trip", 0));
        var viewModel = library.ViewModel;
        var summer = viewModel.Albums.Single(album => album.Name == "Summer");
        await viewModel.OpenAlbumAsync(summer);

        await viewModel.DeleteAlbumAsync(summer);

        Assert.Equal("Delete album “Summer”?", library.Confirmations.LastTitle);
        Assert.Equal(("Delete album", ConfirmationKind.Destructive), library.Confirmations.Verbs[^1]);
        Assert.StartsWith("Its 2 items stay in your library.", library.Confirmations.LastMessage);
        Assert.Null(viewModel.SelectedAlbum);
        Assert.True(viewModel.IsAlbumListVisible);
        Assert.Empty(viewModel.AlbumAssets);
        Assert.Equal("Trip", Assert.Single(viewModel.Albums).Name);
        Assert.Equal(1, viewModel.AlbumCount);
        Assert.Contains("still in your library", viewModel.AlbumNotice);
        Assert.Equal(2, (await new LibraryCatalogService().ListAssetsAsync(library.Paths, new LibraryCatalogQuery())).Count);
        Assert.Equal(0, await new TrashRepository(library.Paths).CountAsync());
    }

    [Fact]
    public async Task Cancelled_delete_keeps_the_album()
    {
        await using var library = await AlbumLibrary.CreateAsync(("Summer", 1));
        library.Confirmations.ConfirmResult = false;
        var viewModel = library.ViewModel;

        await viewModel.DeleteAlbumAsync(viewModel.Albums.Single());

        Assert.Equal(1, library.Confirmations.CallCount);
        Assert.Single(viewModel.Albums);
        Assert.Single(await new AlbumRepository(library.Paths).ListAsync());
    }

    [Fact]
    public async Task Removing_a_few_items_needs_no_confirmation_updates_counts_and_can_be_undone()
    {
        await using var library = await AlbumLibrary.CreateAsync(("Summer", 3));
        var viewModel = library.ViewModel;
        var card = viewModel.Albums.Single();
        await viewModel.OpenAlbumAsync(card);
        var shown = viewModel.AlbumAssets.ToArray();
        await viewModel.HandleAssetClickAsync(shown[0], controlPressed: true, shiftPressed: false);
        await viewModel.HandleAssetClickAsync(shown[2], controlPressed: true, shiftPressed: false);
        Assert.Equal("2 selected", viewModel.AlbumSelectionSummary);

        await viewModel.RemoveSelectedFromAlbumAsync();

        Assert.Equal(0, library.Confirmations.CallCount);
        Assert.Same(shown[1], Assert.Single(viewModel.AlbumAssets));
        Assert.Same(card, Assert.Single(viewModel.Albums));
        Assert.Equal(1, card.AssetCount);
        Assert.Equal("1 item", card.ItemCountLabel);
        Assert.False(viewModel.IsAlbumSelectionBarVisible);
        Assert.Equal("Removed 2 items from “Summer”. They are still in your library.", viewModel.AlbumNotice);
        Assert.True(viewModel.CanUndoAlbumRemoval);
        Assert.Equal(3, (await new LibraryCatalogService().ListAssetsAsync(library.Paths, new LibraryCatalogQuery())).Count);
        Assert.Equal(0, await new TrashRepository(library.Paths).CountAsync());

        await viewModel.UndoAlbumRemovalAsync();

        Assert.Equal(shown, viewModel.AlbumAssets.ToArray());
        Assert.Equal(3, card.AssetCount);
        Assert.False(viewModel.CanUndoAlbumRemoval);
    }

    [Fact]
    public async Task Removing_many_items_asks_first()
    {
        await using var library = await AlbumLibrary.CreateAsync(("Summer", LibraryShellViewModel.AlbumRemovalConfirmationThreshold));
        library.Confirmations.ConfirmResult = false;
        var viewModel = library.ViewModel;
        await viewModel.OpenAlbumAsync(viewModel.Albums.Single());
        viewModel.SelectAllVisibleAssetsCommand.Execute(null);

        await viewModel.RemoveSelectedFromAlbumAsync();

        Assert.Equal($"Remove {LibraryShellViewModel.AlbumRemovalConfirmationThreshold} items from “Summer”?", library.Confirmations.LastTitle);
        Assert.Equal(($"Remove {LibraryShellViewModel.AlbumRemovalConfirmationThreshold} items", ConfirmationKind.Normal), library.Confirmations.Verbs[^1]);
        Assert.Contains("nothing is moved to Trash", library.Confirmations.LastMessage);
        Assert.Equal(LibraryShellViewModel.AlbumRemovalConfirmationThreshold, viewModel.AlbumAssets.Count);

        library.Confirmations.ConfirmResult = true;
        await viewModel.RemoveSelectedFromAlbumAsync();

        Assert.Empty(viewModel.AlbumAssets);
        Assert.True(viewModel.IsOpenAlbumEmpty);
        Assert.Equal(0, viewModel.Albums.Single().AssetCount);
    }

    [Fact]
    public async Task Overlapping_refreshes_and_edits_never_duplicate_or_rebuild_cards()
    {
        await using var library = await AlbumLibrary.CreateAsync(("Summer", 1), ("Trip", 0), ("Winter", 0));
        var viewModel = library.ViewModel;
        var before = viewModel.Albums.ToArray();
        var changes = 0;
        viewModel.Albums.CollectionChanged += (_, args) =>
        {
            if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                changes++;
            }
        };

        await Task.WhenAll(viewModel.RefreshAlbumsAsync(), viewModel.RefreshAlbumsAsync(), viewModel.RefreshAlbumsAsync());
        library.Dialogs.NextNames.Enqueue("Autumn");
        await Task.WhenAll(viewModel.RenameAlbumAsync(before[2]), viewModel.RefreshAlbumsAsync());

        Assert.Equal(0, changes);
        Assert.Equal(3, viewModel.Albums.Count);
        Assert.Equal(3, viewModel.Albums.Select(album => album.AlbumId).Distinct().Count());
        Assert.Equal(["Autumn", "Summer", "Trip"], viewModel.Albums.Select(album => album.Name));
        Assert.All(viewModel.Albums, album => Assert.Contains(album, before));
    }

    [Fact]
    public void Albums_page_wires_management_actions_without_hex_colors()
    {
        var root = FindRepositoryRoot();
        var xaml = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        string Between(string startMarker, string endMarker)
        {
            var start = xaml.IndexOf(startMarker, StringComparison.Ordinal);
            var end = xaml.IndexOf(endMarker, start, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start, $"{startMarker} ... {endMarker}");
            return xaml[start..end];
        }

        // The album list page, the album menus and styles (window resources, shared with the library grid that shows an
        // open album), and the open album's header, notice, selection bar and empty state on the library page.
        var albumsPage = Between("<ScrollViewer Visibility=\"{Binding IsAlbumsPage", "<!-- iPhone Import scrolls itself")
            + Between("<Window.Resources>", "</Window.Resources>")
            + Between("<!-- Open album: the library grid filtered", "<!-- The day at the top of the grid")
            + Between("<!-- Open album: its empty state", "<!-- Virtualized photo grid")
            + Between("<!-- Open album: the outcome of the last album action", "<Canvas Grid.Column=\"0\"");
        var renameDialog = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "AlbumRenameWindow.xaml"));

        Assert.Contains("Command=\"{Binding RenameAlbumCommand}\"", albumsPage);
        Assert.Contains("Command=\"{Binding DeleteAlbumCommand}\"", albumsPage);
        Assert.Contains("Command=\"{Binding RemoveSelectedFromAlbumCommand}\"", albumsPage);
        Assert.Contains("Command=\"{Binding UndoAlbumRemovalCommand}\"", albumsPage);
        Assert.Contains("Header=\"Remove from album\"", albumsPage);
        Assert.Contains("Header=\"Move to trash\"", albumsPage);
        // Red (danger) menu items really render red: the shared menu item style's header takes the item's Foreground, not
        // the app TextBlock style, and the album's removing items use the danger style.
        var components = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "Themes", "PearlComponents.xaml"));
        Assert.Contains("Foreground=\"{Binding Foreground, RelativeSource={RelativeSource AncestorType=MenuItem}}\"", components);
        Assert.Contains("Style=\"{StaticResource PearlDangerMenuItemStyle}\"", albumsPage);
        // Album cards are tall enough to show the item count under the name.
        // Room for a name on two lines (T52).
        Assert.Contains("<WrapPanel ItemWidth=\"250\" ItemHeight=\"262\" />", albumsPage);
        Assert.Contains("IsDefault=\"True\"", renameDialog);
        Assert.Contains("IsCancel=\"True\"", renameDialog);
        Assert.DoesNotMatch(new Regex("\"#[0-9A-Fa-f]{6,8}\""), albumsPage);
        Assert.DoesNotMatch(new Regex("\"#[0-9A-Fa-f]{6,8}\""), renameDialog);
        // Delete is deliberately not bound to Remove from Album (nor to anything else in the main window).
        Assert.DoesNotContain("Key=\"Delete\"", xaml);
    }

    [Fact]
    public void Rename_dialog_validates_as_the_user_types()
    {
        var dialog = new AlbumRenameViewModel("Summer", ["Trip", "Лето"]);
        Assert.False(dialog.CanSave);
        Assert.Equal("", dialog.ValidationMessage);

        dialog.Name = "  ";
        Assert.False(dialog.CanSave);
        Assert.Equal("Enter a name for the album.", dialog.ValidationMessage);

        dialog.Name = "trip";
        Assert.False(dialog.CanSave);
        Assert.Equal("An album named “trip” already exists.", dialog.ValidationMessage);

        dialog.Name = "ЛЕТО";
        Assert.False(dialog.CanSave);

        dialog.Name = "summer";
        Assert.True(dialog.CanSave);

        dialog.ShowSaveError("The library is busy. Try again in a moment.");
        Assert.Equal("The library is busy. Try again in a moment.", dialog.ValidationMessage);
        dialog.Name = "Summer!";
        Assert.Equal("", dialog.ValidationMessage);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class AlbumLibrary : IAsyncDisposable
    {
        private AlbumLibrary(LibraryPaths paths, LibraryShellViewModel viewModel, FakeAlbumDialogs dialogs, FakeConfirmations confirmations)
        {
            Paths = paths;
            ViewModel = viewModel;
            Dialogs = dialogs;
            Confirmations = confirmations;
        }

        public LibraryPaths Paths { get; }

        public LibraryShellViewModel ViewModel { get; }

        public FakeAlbumDialogs Dialogs { get; }

        public FakeConfirmations Confirmations { get; }

        public static async Task<AlbumLibrary> CreateAsync(params (string Name, int ItemCount)[] albums)
        {
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            var assets = new AssetRepository(paths);
            var repository = new AlbumRepository(paths);
            var index = 0;
            foreach (var (name, itemCount) in albums)
            {
                var album = await repository.CreateAsync(name);
                for (var item = 0; item < itemCount; item++, index++)
                {
                    var asset = CreateAsset($"photo-{index:D3}", index);
                    await assets.AddAsync(asset);
                    await repository.AddAssetAsync(album.AlbumId, asset.Id);
                }
            }

            var dialogs = new FakeAlbumDialogs();
            var confirmations = new FakeConfirmations();
            var viewModel = new LibraryShellViewModel(confirmationService: confirmations, albumPickerService: dialogs);
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
            await viewModel.RefreshAlbumsAsync();
            return new AlbumLibrary(paths, viewModel, dialogs, confirmations);
        }

        public ValueTask DisposeAsync()
        {
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
            return ValueTask.CompletedTask;
        }

        private static Asset CreateAsset(string id, int index) => new(
            Id: id,
            MediaType: MediaType.Photo,
            LibraryPath: $"Originals/2026/06/{id}.jpg",
            OriginalFilename: $"{id}.jpg",
            LibraryFilename: $"{id}.jpg",
            Extension: ".jpg",
            FileSize: 1024,
            ImportedAtUtc: new DateTimeOffset(2026, 6, 20, 12, 0, 0, TimeSpan.Zero).AddMinutes(-index));
    }

    private sealed class FakeAlbumDialogs : IAlbumPickerService
    {
        public Queue<string> NextNames { get; } = new();

        public List<string> SaveErrors { get; } = [];

        public IReadOnlyCollection<string> LastOtherNames { get; private set; } = [];

        public AlbumSelection? ChooseAlbum(IReadOnlyList<AlbumSummary> albums) => null;

        public async Task<bool> RenameAlbumAsync(string currentName, IReadOnlyCollection<string> otherAlbumNames, Func<string, Task<string?>> save)
        {
            LastOtherNames = otherAlbumNames;
            if (!NextNames.TryDequeue(out var name))
            {
                return false;
            }

            var error = await save(name);
            if (error is null)
            {
                return true;
            }

            // The real dialog stays open and shows the message; the user then cancels.
            SaveErrors.Add(error);
            return false;
        }
    }

    private sealed class FakeConfirmations : IUserConfirmationService
    {
        public bool ConfirmResult { get; set; } = true;

        public int CallCount { get; private set; }

        public string LastTitle { get; private set; } = "";

        public string LastMessage { get; private set; } = "";

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            CallCount++;
            LastTitle = title;
            LastMessage = message;
            return ConfirmResult;
        }
    }
}
