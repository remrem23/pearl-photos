using System.Windows;
using System.Windows.Controls;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T52 (P4, P5 of the pre-beta review): albums are made from the Albums page, the album dialogs show one thing at a time
/// and never call an album's own name taken, a long name keeps its count and actions in view; Trash's buttons act on the
/// whole of Trash and are off while it is empty, an item's kind is told once, no service values; the day pill does not
/// repeat a day header that is on screen.
/// </summary>
public sealed class AlbumsAndTrashTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task New_album_from_the_page_header_or_the_empty_state_names_it_and_opens_it()
    {
        var main = ReadDesktop("MainWindow.xaml");
        var albumsPage = main[main.IndexOf("Visibility=\"{Binding IsAlbumsPage", StringComparison.Ordinal)..];
        albumsPage = albumsPage[..albumsPage.IndexOf("</ScrollViewer>", StringComparison.Ordinal)];
        Assert.Contains("x:Name=\"NewAlbumButton\"", albumsPage, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding NewAlbumCommand}\"", albumsPage, StringComparison.Ordinal);
        Assert.Contains("ActionText=\"New album\"", albumsPage, StringComparison.Ordinal);
        Assert.Contains("ActionCommand=\"{Binding NewAlbumCommand}\"", albumsPage, StringComparison.Ordinal);
        Assert.DoesNotContain("RefreshAlbumsCommand", albumsPage, StringComparison.Ordinal);
        // An empty album leads to its photos.
        Assert.Contains("ActionText=\"Add photos\"", main, StringComparison.Ordinal);

        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var dialogs = new NamingDialogs { NextName = "Holidays" };
            var viewModel = new LibraryShellViewModel(albumPickerService: dialogs);
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
            await viewModel.RefreshAlbumsAsync();
            Assert.True(viewModel.HasNoAlbums);

            viewModel.NewAlbumCommand.Execute(null);
            await WaitUntilAsync(() => viewModel.SelectedAlbum is not null);
            Assert.Equal("Holidays", viewModel.SelectedAlbum!.Name);
            // The album's page says "empty" only once its contents have loaded (it never flashes): SelectedAlbum comes first.
            await WaitUntilAsync(() => viewModel.IsOpenAlbumEmpty);
            Assert.True(viewModel.IsOpenAlbumEmpty);
            Assert.Single(viewModel.Albums);

            // Add photos: All photos, ready to choose photos for it.
            viewModel.AddPhotosToAlbumCommand.Execute(viewModel.SelectedAlbum);
            Assert.True(viewModel.IsAddingPhotosToAlbum);
            Assert.True(viewModel.IsAssetSelectionMode);
            Assert.False(viewModel.IsLibrarySelectionBarVisible);
            Assert.Equal("Choose photos for “Holidays”, then add them.", viewModel.AddingPhotosHint);
            Assert.False(viewModel.AddChosenPhotosToAlbumCommand.CanExecute(null));
            viewModel.NavigateToPage(LibraryShellViewModel.TrashPage);
            Assert.False(viewModel.IsAddingPhotosToAlbum);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Add_to_album_shows_one_way_at_a_time_with_buttons_of_one_kind()
    {
        var window = ReadDesktop("AlbumPickerWindow.xaml");
        Assert.Contains("x:Name=\"ExistingAlbumPart\" Visibility=\"{Binding IsExistingMode, Converter={StaticResource BoolToVisibility}}\"", window, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"NewAlbumPart\" Visibility=\"{Binding IsCreateMode, Converter={StaticResource BoolToVisibility}}\"", window, StringComparison.Ordinal);
        Assert.DoesNotContain("IsEnabled=\"{Binding IsExistingMode}\"", window, StringComparison.Ordinal);
        Assert.Contains("Style=\"{StaticResource PearlBarSecondaryButtonStyle}\"", window, StringComparison.Ordinal);
        Assert.Contains("Style=\"{StaticResource PearlBarPrimaryButtonStyle}\"", window, StringComparison.Ordinal);

        var picker = new AlbumPickerViewModel([new AlbumSummary("a", "Trip", 8, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)]);
        Assert.True(picker.IsExistingMode);
        Assert.False(picker.IsCreateMode);
        Assert.Equal("8 items", picker.Albums[0].ItemCountLabel);
        picker.IsCreateMode = true;
        Assert.False(picker.IsExistingMode);
        Assert.Equal("Create and add", picker.SubmitLabel);
    }

    [Fact]
    public void Rename_accepts_the_albums_own_name_and_blocks_Save_on_an_empty_or_taken_one()
    {
        var rename = new AlbumRenameViewModel("Summer 2024", ["Trip"]);
        // Its own name: no error, just nothing to save yet.
        Assert.Equal("", rename.ValidationMessage);
        Assert.False(rename.CanSave);
        // Its own name in other letters is fine (only the other albums' names are taken).
        rename.Name = "summer 2024";
        Assert.Equal("", rename.ValidationMessage);
        Assert.True(rename.CanSave);
        rename.Name = "  ";
        Assert.False(rename.CanSave);
        Assert.Equal("Enter a name for the album.", rename.ValidationMessage);
        rename.Name = "trip";
        Assert.False(rename.CanSave);
        Assert.Contains("already exists", rename.ValidationMessage, StringComparison.Ordinal);

        // A new album: nothing said until something is typed; Create, the accent button.
        var created = new AlbumRenameViewModel("", ["Trip"], isNew: true);
        Assert.Equal(("New album", "Create", ""), (created.Title, created.SaveLabel, created.ValidationMessage));
        Assert.False(created.CanSave);
        created.Name = "Holidays";
        Assert.True(created.CanSave);

        var window = ReadDesktop("AlbumRenameWindow.xaml");
        Assert.Contains("Content=\"{Binding SaveLabel}\"", window, StringComparison.Ordinal);
        Assert.Contains("IsEnabled=\"{Binding CanSave}\"", window, StringComparison.Ordinal);
        Assert.Contains("Style=\"{StaticResource PearlBarPrimaryButtonStyle}\"", window, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_album_name_keeps_its_count_and_actions_in_view()
        => RunSta(() =>
        {
            var main = ReadDesktop("MainWindow.xaml");
            Assert.Contains("<Grid x:Name=\"AlbumTitleGroup\" HorizontalAlignment=\"Left\"", main, StringComparison.Ordinal);
            Assert.Contains("ToolTip=\"{Binding AlbumsPageTitle}\"", main, StringComparison.Ordinal);
            Assert.Contains("x:Name=\"BackToAlbumsButton\"", main, StringComparison.Ordinal);
            Assert.Contains("x:Name=\"AlbumSortBox\"", main, StringComparison.Ordinal);
            Assert.DoesNotContain("Content=\"Back to albums\"", main, StringComparison.Ordinal);
            // The card: two lines at most, the whole name in the tooltip.
            Assert.Contains("x:Name=\"AlbumCardName\"", main, StringComparison.Ordinal);
            Assert.Contains("MaxHeight=\"44\"", main, StringComparison.Ordinal);

            // The same layout as the header's title group: an 80-letter name in 420 px.
            var name = new TextBlock { Text = new string('W', 80), FontSize = 18, TextTrimming = TextTrimming.CharacterEllipsis };
            var count = new TextBlock { Text = "0 items", Margin = new Thickness(10, 2, 0, 0) };
            var actions = new Button { Width = 30, Height = 30, Margin = new Thickness(8, 0, 0, 0) };
            var group = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
            group.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            group.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            group.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(count, 1);
            Grid.SetColumn(actions, 2);
            group.Children.Add(name);
            group.Children.Add(count);
            group.Children.Add(actions);
            var host = new Border { Width = 420, Child = group };
            host.Measure(new Size(420, 40));
            host.Arrange(new Rect(0, 0, 420, 40));
            var right = actions.TranslatePoint(new Point(actions.ActualWidth, 0), host).X;
            Assert.True(right <= 420.5, $"the ⋯ button ends at {right}");
            Assert.True(count.ActualWidth > 30);
            Assert.True(name.ActualWidth < 420 - 30 - count.ActualWidth);
        });

    [Theory]
    [InlineData(MediaType.Video, "IMG_0001.MOV", "VIDEO", "Video", "Video · MOV")]
    [InlineData(MediaType.Photo, "IMG_0002.JPG", "PHOTO", "Photo", "Photo · JPEG")]
    [InlineData(MediaType.LivePhotoStill, "IMG_0003.HEIC", "LIVE", "Live Photo", "Live Photo · HEIC")]
    public void A_trash_items_kind_is_told_once(MediaType type, string file, string badge, string kind, string details)
    {
        var row = new TrashItemRowViewModel(Item(type, file, "Originals/Unknown/2026/" + file), LibraryPaths.FromRoot(Path.GetTempPath()));
        Assert.Equal((badge, kind, details), (row.MediaBadge, row.MediaKind, row.KindAndFormat));
        Assert.Equal("Pearl Originals", row.OriginalLocationDisplay);

        // A file in a library folder: the folder's name, the whole path in the tooltip.
        var inFolder = new TrashItemRowViewModel(Item(type, file, "LibraryFolders/f1/" + file, @"D:\Photos\Summer 2024\" + file), LibraryPaths.FromRoot(Path.GetTempPath()));
        Assert.Equal("Summer 2024", inFolder.OriginalLocationDisplay);
        Assert.Equal(@"D:\Photos\Summer 2024\" + file, inFolder.OriginalLocationPath);
    }

    [Fact]
    public async Task Trash_buttons_act_on_the_whole_of_Trash_and_are_off_while_it_is_empty()
    {
        var main = ReadDesktop("MainWindow.xaml");
        Assert.Contains("Text=\"Restore all\"", main, StringComparison.Ordinal);
        Assert.Contains("Text=\"Empty trash\"", main, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding RestoreAllTrashCommand}\"", main, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding EmptyTrashCommand}\"", main, StringComparison.Ordinal);
        // Dimmed while off: the red one too (its colours are local values, the opacity is not).
        var style = main[main.IndexOf("x:Key=\"TrashWholeButtonStyle\"", StringComparison.Ordinal)..];
        Assert.Contains("<Setter Property=\"Opacity\" Value=\"0.45\" />", style[..style.IndexOf("</Style>", StringComparison.Ordinal)], StringComparison.Ordinal);
        // No repeats, no service values.
        Assert.DoesNotContain("Text=\"Manual\"", main, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"Reversible\"", main, StringComparison.Ordinal);
        Assert.DoesNotContain("Removal note", main, StringComparison.Ordinal);
        Assert.DoesNotContain("InTrashForText", main, StringComparison.Ordinal);
        Assert.Null(typeof(TrashItemRowViewModel).GetProperty("Reason"));

        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(paths.Root);
            await viewModel.RefreshTrashAsync();
            Assert.Equal(0, viewModel.TrashCount);
            Assert.False(viewModel.RestoreAllTrashCommand.CanExecute(null));
            Assert.False(viewModel.EmptyTrashCommand.CanExecute(null));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Restore_all_and_Empty_trash_act_on_every_item()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var assets = new AssetRepository(paths);
            for (var index = 0; index < 3; index++)
            {
                var id = $"trash-{index}";
                await assets.AddAsync(new Asset(
                    Id: id,
                    MediaType: MediaType.Photo,
                    LibraryPath: $"Originals/2026/06/{id}.jpg",
                    OriginalFilename: $"{id}.jpg",
                    LibraryFilename: $"{id}.jpg",
                    Extension: ".jpg",
                    FileSize: 1024,
                    ImportedAtUtc: DateTimeOffset.UtcNow));
                await new TrashService().MoveToTrashAsync(paths, id, "desktop");
            }

            var confirmations = new Accepting();
            var viewModel = new LibraryShellViewModel(confirmationService: confirmations);
            await viewModel.OpenLibraryAsync(paths.Root);
            await viewModel.RefreshTrashAsync();
            Assert.Equal(3, viewModel.TrashCount);
            Assert.True(viewModel.RestoreAllTrashCommand.CanExecute(null));

            await viewModel.RestoreAllTrashAsync();
            Assert.Equal("", viewModel.IsNoticeError ? viewModel.NoticeText : "");
            Assert.Equal(0, viewModel.TrashCount);

            foreach (var asset in await assets.ListAsync())
            {
                await new TrashService().MoveToTrashAsync(paths, asset.Id, "desktop");
            }

            await viewModel.RefreshTrashAsync();
            Assert.Equal(3, viewModel.TrashCount);
            await viewModel.EmptyTrashAsync();
            Assert.Equal("", viewModel.IsNoticeError ? viewModel.NoticeText : "");
            Assert.Equal(0, viewModel.TrashCount);
            Assert.Contains("This cannot be undone.", confirmations.LastMessage, StringComparison.Ordinal);
            Assert.Equal(("Empty trash", ConfirmationKind.Destructive), confirmations.Verbs[^1]);
            Assert.False(viewModel.EmptyTrashCommand.CanExecute(null));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void The_day_pill_does_not_repeat_a_day_header_on_screen()
    {
        // Two days: headers at 0 and 342 (42 px each).
        var geometry = PhotoGridGeometry.Build(
            isHeader: [true, false, false, false, true, false],
            starts: [0, 0, 4, 8, 10, 10],
            counts: [0, 4, 4, 2, 0, 3],
            rowHeight: 100,
            headerHeight: 42);
        // The top of All photos: the first day's header still on screen, only its edge under the capsule.
        Assert.True(geometry.StickyAt(1, 42).IsVisible);
        Assert.True(MainWindow.IsFirstDayHeaderStillShown(geometry, 0, 1));
        Assert.True(MainWindow.IsFirstDayHeaderStillShown(geometry, 0, 20));
        // Half of it under: the pill takes over; and further down the days hand over as before (T37).
        Assert.False(MainWindow.IsFirstDayHeaderStillShown(geometry, 0, 21));
        Assert.False(MainWindow.IsFirstDayHeaderStillShown(geometry, 4, 345));
    }

    // Helpers ---------------------------------------------------------------------------------------------------

    private static TrashItemView Item(MediaType type, string file, string relative, string? absolute = null)
        => new(
            TrashItemId: "t1",
            AssetId: "a1",
            OriginalFilename: file,
            MediaType: type,
            FileSize: 1024,
            DeletedAtUtc: DateTimeOffset.UtcNow,
            OriginalLocation: relative,
            Reason: "desktop",
            SmallThumbnailPath: null,
            SmallThumbnailStatus: ThumbnailStatus.Pending,
            MediumThumbnailPath: null,
            MediumThumbnailStatus: ThumbnailStatus.Pending,
            RelativeLibraryPath: relative,
            AbsoluteLibraryPath: absolute,
            SidecarPath: null);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            await Task.Delay(50);
        }
    }

    private static void RunSta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw failure;
        }
    }

    private static string ReadDesktop(params string[] parts)
        => SourceText.Read(Path.Combine([FindRepositoryRoot(), "src", "PearlPhotos.Desktop", .. parts])).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private sealed class Accepting : IUserConfirmationService
    {
        public string LastMessage { get; private set; } = "";

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            LastMessage = message;
            return true;
        }
    }

    private sealed class NamingDialogs : IAlbumPickerService
    {
        public string? NextName { get; set; }

        public AlbumSelection? ChooseAlbum(IReadOnlyList<AlbumSummary> albums) => null;

        public Task<bool> RenameAlbumAsync(string currentName, IReadOnlyCollection<string> otherAlbumNames, Func<string, Task<string?>> save)
            => Task.FromResult(false);

        public async Task<bool> NameNewAlbumAsync(IReadOnlyCollection<string> albumNames, Func<string, Task<string?>> save)
            => NextName is { } name && await save(name) is null;
    }
}
