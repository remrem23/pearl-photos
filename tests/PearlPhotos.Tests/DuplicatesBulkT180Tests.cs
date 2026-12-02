using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T180 (the owner chose the list, variant A): ticks on the duplicate groups, one "Remove N copies…" for all of them, one
/// confirmation (DuplicateRemovalWindow for many groups), then group after group through "Keep selected": the copy marked
/// Keep stays, favorites and albums move to it, a refused group stays with its reason while the others go on, Stop after
/// the current group, copies the Windows Recycle Bin can't take only leave Pearl (and the dialog says so). Synthetic
/// libraries and a pretend Recycle Bin only. Pictures: PEARL_T180_SHOTS.
/// </summary>
[Collection("Pearl language")]
public sealed class DuplicatesBulkT180Tests
{
    /// <summary>A library with three folders ("Photos", "Downloads", "Telegram Desktop") and <c>count</c> groups of exact copies.</summary>
    private sealed class Library : IAsyncDisposable
    {
        private readonly string root;

        private Library(string root, LibraryPaths paths, LibraryShellViewModel viewModel, Dialogs dialogs, FakeRecycleBin bin)
        {
            this.root = root;
            Paths = paths;
            ViewModel = viewModel;
            DialogAnswers = dialogs;
            Bin = bin;
        }

        public LibraryPaths Paths { get; }

        public LibraryShellViewModel ViewModel { get; }

        public Dialogs DialogAnswers { get; }

        public FakeRecycleBin Bin { get; }

        public string Folder(string name) => Path.Combine(root, name);

        /// <param name="third">Every <paramref name="third"/>-th group has a third copy (in Telegram Desktop).</param>
        /// <param name="setUp">Before the screen opens (albums, favorites, previews for the pictures).</param>
        public static async Task<Library> CreateAsync(int count, int third = 3, FakeRecycleBin? bin = null, Func<int, string, byte[]>? content = null, Func<LibraryPaths, Task>? setUp = null)
        {
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var folders = new[] { "Фото", "Загрузки", "Telegram Desktop" };
            foreach (var folder in folders)
            {
                Directory.CreateDirectory(Path.Combine(root, folder));
            }

            for (var index = 0; index < count; index++)
            {
                var bytes = content?.Invoke(index, $"IMG_{4000 + index}.JPG") ?? DuplicateTestFiles.Content(900 + index, 100 + index);
                DuplicateTestFiles.Write(Path.Combine(root, folders[0]), $"IMG_{4000 + index}.JPG", bytes);
                DuplicateTestFiles.Write(Path.Combine(root, folders[1]), $"IMG_{4000 + index} (1).JPG", bytes);
                if (third > 0 && index % third == 0)
                {
                    DuplicateTestFiles.Write(Path.Combine(root, folders[2]), $"IMG_{4000 + index}.JPG", bytes);
                }
            }

            foreach (var folder in folders)
            {
                var added = await new LibraryFolderService().AddOrReactivateAsync(paths, Path.Combine(root, folder));
                await new LibraryRootReconciler().ReconcileAsync(paths, added.Id);
            }

            await new HashBackfillRunner(paths).RunAsync();
            if (setUp is not null)
            {
                await setUp(paths);
            }

            bin ??= new FakeRecycleBin();
            var dialogs = new Dialogs();
            var viewModel = new LibraryShellViewModel(
                coordinator: new DesktopLibraryCoordinator(duplicateRecycleBin: bin),
                duplicateRemovalDialogService: dialogs);
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.NavigateToPage(LibraryShellViewModel.DuplicatesPage);
            await viewModel.DuplicateListLoad;
            return new Library(root, paths, viewModel, dialogs, bin);
        }

        public async ValueTask DisposeAsync()
        {
            await ViewModel.ShutdownAsync();
            Bin.Dispose();
            SqliteConnection.ClearAllPools();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(Paths.Root);
        }

        public async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
        {
            await using var connection = new SqliteConnectionFactory().CreateConnection(Paths);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }

        public Task<long> InTrashAsync(string assetId) => ScalarAsync("SELECT COUNT(*) FROM trash_items WHERE asset_id = $id;", ("$id", assetId));
    }

    /// <summary>The confirmation, answered by the test.</summary>
    private sealed class Dialogs : IDuplicateRemovalDialogService
    {
        public List<DuplicateRemovalDialogViewModel> Asked { get; } = [];

        public bool Answer { get; set; } = true;

        public Action<DuplicateRemovalDialogViewModel>? Choose { get; set; }

        public bool Confirm(DuplicateRemovalDialogViewModel dialog)
        {
            Asked.Add(dialog);
            Choose?.Invoke(dialog);
            return Answer;
        }
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task Select_all_counts_every_group_of_the_filter_the_pages_not_loaded_yet_too()
    {
        await using var library = await Library.CreateAsync(130, third: 0);
        var viewModel = library.ViewModel;
        Assert.Equal(130, viewModel.DuplicateTotalGroups);
        Assert.Equal(LibraryShellViewModel.DuplicateGroupPageSize, viewModel.DuplicateGroups.Count);
        Assert.Equal(false, viewModel.AllDuplicatesPicked);

        viewModel.TogglePickAllDuplicatesCommand.Execute(null);
        await viewModel.PickedDuplicatesLoad;
        Assert.Equal(130, viewModel.DuplicateGroups.Count);
        Assert.Equal(130, viewModel.PickedDuplicateGroups.Count);
        Assert.Equal(true, viewModel.AllDuplicatesPicked);
        Assert.Equal("130 groups selected", viewModel.PickedDuplicatesTitle);
        Assert.Equal("Remove 130 copies…", viewModel.RemovePickedDuplicatesText);

        // One off: some (a dash); a click then takes all again.
        viewModel.PickDuplicateGroup(viewModel.DuplicateGroups[3], range: false);
        Assert.Null(viewModel.AllDuplicatesPicked);
        viewModel.TogglePickAllDuplicatesCommand.Execute(null);
        await viewModel.PickedDuplicatesLoad;
        Assert.Equal(true, viewModel.AllDuplicatesPicked);
        // All ticked: a click clears.
        viewModel.TogglePickAllDuplicatesCommand.Execute(null);
        Assert.Equal(false, viewModel.AllDuplicatesPicked);
        Assert.False(viewModel.IsDuplicateBarVisible);

        // Shift+click: the rows between.
        viewModel.PickDuplicateGroup(viewModel.DuplicateGroups[2], range: false);
        viewModel.PickDuplicateGroup(viewModel.DuplicateGroups[6], range: true);
        Assert.Equal(5, viewModel.PickedDuplicateGroups.Count);
        Assert.True(viewModel.IsDuplicateBarVisible);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task Removing_30_groups_keeps_the_chosen_copies_and_moves_favorites_and_albums_to_them()
    {
        await using var library = await Library.CreateAsync(30);
        var viewModel = library.ViewModel;
        var groups = viewModel.DuplicateGroups.ToList();
        Assert.Equal(30, groups.Count);

        // A copy that goes is a favorite, another is in an album; one group keeps another copy than Pearl suggests
        // (chosen in its open row).
        var favorite = groups[0].Others.First();
        await new AssetRepository(library.Paths).SetFavoriteAsync(favorite.AssetId, true);
        var album = await new AlbumRepository(library.Paths).CreateAsync("Море");
        var inAlbum = groups[1].Others.First();
        await new AlbumRepository(library.Paths).AddAssetAsync(album.AlbumId, inAlbum.AssetId);
        groups[2].IsExpanded = true;
        var manual = groups[2].Others.First();
        viewModel.SelectDuplicateKeeperCommand.Execute(manual);
        Assert.Same(manual, groups[2].Keeper);
        Assert.Equal(PearlText.Format(Strings.Duplicates_RowYourChoice), groups[2].RowKeepWhy);
        var kept = groups.ToDictionary(group => group.Sha256, group => group.Keeper!.AssetId);
        var going = groups.SelectMany(group => group.Others.Select(copy => copy.AssetId)).ToList();

        viewModel.TogglePickAllDuplicatesCommand.Execute(null);
        await viewModel.PickedDuplicatesLoad;
        Assert.Equal(30, viewModel.PickedDuplicateGroups.Count);
        viewModel.RemovePickedDuplicatesCommand.Execute(null);
        await viewModel.PickedDuplicatesRemoval;

        // One confirmation for all; the copies counted; in each group its Keep stays and the others leave.
        var dialog = Assert.Single(library.DialogAnswers.Asked);
        Assert.True(dialog.IsBulk);
        Assert.Equal(going.Count, dialog.Remove.Count);
        Assert.Equal($"Remove {going.Count} copies from 30 groups", dialog.Title);
        Assert.Equal(DuplicateRemovalMode.WindowsRecycleBin, dialog.Mode);
        foreach (var id in kept.Values)
        {
            Assert.Equal(0, await library.InTrashAsync(id));
        }

        Assert.Equal(going.Count, library.Bin.Recycled.Count);
        Assert.True(File.Exists(Path.Combine(library.Folder("Загрузки"), Path.GetFileName(manual.FullPath))), "the copy chosen by hand stays");
        // Favorites and albums moved to the copies kept.
        Assert.Equal(1, await library.ScalarAsync("SELECT is_favorite FROM assets WHERE id = $id;", ("$id", kept[groups[0].Sha256])));
        Assert.Equal(1, await library.ScalarAsync("SELECT COUNT(*) FROM album_assets WHERE album_id = $album AND asset_id = $id;", ("$album", album.AlbumId), ("$id", kept[groups[1].Sha256])));

        // The list and the result.
        Assert.Empty(viewModel.DuplicateGroups);
        Assert.False(viewModel.IsDuplicateBarVisible);
        Assert.Equal($"Removed {going.Count} copies from 30 groups", viewModel.DuplicateResult!.Title);
        Assert.Equal($"{going.Count} copies in the Windows Recycle Bin.", viewModel.DuplicateResult.Detail);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task A_refused_group_stays_with_its_reason_and_the_others_go_on()
    {
        await using var library = await Library.CreateAsync(6, third: 0);
        var viewModel = library.ViewModel;
        var changed = viewModel.DuplicateGroups[2];
        // A copy that goes changed after Pearl checked it: that group is refused.
        var path = changed.Others.First().FullPath;
        File.WriteAllBytes(path, DuplicateTestFiles.Content(new FileInfo(path).Length is var length ? (int)length : 0, 999));

        viewModel.TogglePickAllDuplicatesCommand.Execute(null);
        await viewModel.PickedDuplicatesLoad;
        viewModel.RemovePickedDuplicatesCommand.Execute(null);
        await viewModel.PickedDuplicatesRemoval;

        Assert.Equal(5, library.Bin.Recycled.Count);
        var left = Assert.Single(viewModel.DuplicateGroups);
        Assert.Equal(changed.Sha256, left.Sha256);
        Assert.True(left.HasRefusal);
        Assert.StartsWith("Not removed: ", left.RefusalText, StringComparison.Ordinal);
        Assert.False(left.IsPicked);
        Assert.Equal("Removed 5 copies from 5 groups", viewModel.DuplicateResult!.Title);
        Assert.Contains("Not removed: 1 group. The reasons are in the list.", viewModel.DuplicateResult.Detail, StringComparison.Ordinal);
        Assert.Equal(DuplicateResultTone.Refused, viewModel.DuplicateResult.Tone);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task Stop_in_the_middle_ends_after_the_current_group_and_the_rest_stay_ticked()
    {
        await using var library = await Library.CreateAsync(10, third: 0);
        var viewModel = library.ViewModel;
        viewModel.TogglePickAllDuplicatesCommand.Execute(null);
        await viewModel.PickedDuplicatesLoad;
        string? progress = null;
        viewModel.BeforePickedGroupRemoval = index =>
        {
            if (index == 4)
            {
                progress = viewModel.PickedRemovalProgressText;
                // Background work panel: "Removing duplicates" 4 of 10.
                Assert.Contains(viewModel.BackgroundActivities.Snapshot(), activity => activity.Kind == BackgroundActivityFeed.Kinds.DuplicatesRemoval && activity.Done == 4 && activity.Total == 10);
                viewModel.StopPickedRemovalCommand.Execute(null);
            }

            return Task.CompletedTask;
        };
        viewModel.RemovePickedDuplicatesCommand.Execute(null);
        await viewModel.PickedDuplicatesRemoval;

        Assert.Equal("Removing duplicates: 4 of 10 groups", progress);
        Assert.Equal(4, library.Bin.Recycled.Count);
        Assert.Equal(6, viewModel.DuplicateGroups.Count);
        Assert.Equal(6, viewModel.PickedDuplicateGroups.Count);
        Assert.Contains("Stopped: 6 groups were left as they were.", viewModel.DuplicateResult!.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(viewModel.BackgroundActivities.Snapshot(), activity => activity.Kind == BackgroundActivityFeed.Kinds.DuplicatesRemoval);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task Copies_on_a_drive_without_a_recycle_bin_are_said_apart_and_only_leave_pearl()
    {
        // Russian from the start: the reason a drive has no Recycle Bin is read when the groups load.
        PearlLanguage.Apply(UiLanguage.Russian);
        var bin = new FakeRecycleBin { NoRecycleBin = path => path.Contains("Telegram Desktop", StringComparison.Ordinal) };
        Library? built = null;
        try
        {
            built = await Library.CreateAsync(6, third: 2, bin: bin);
            var viewModel = built.ViewModel;
            viewModel.TogglePickAllDuplicatesCommand.Execute(null);
            await viewModel.PickedDuplicatesLoad;
            built.DialogAnswers.Choose = dialog =>
            {
                Assert.True(dialog.CanUseRecycleBin);
                Assert.Equal(DuplicateRemovalMode.WindowsRecycleBin, dialog.Mode);
                // Groups 0, 2 and 4 have a copy in Telegram Desktop: their 6 folder copies only leave Pearl.
                Assert.Equal(6, dialog.NotToRecycleBinCount);
                Assert.True(dialog.HasNotToRecycleBin);
                Assert.Equal("6 копий нельзя отправить в корзину Windows — они будут только убраны из Pearl. У этого диска (съёмного или сетевого) нет корзины Windows.", dialog.NotToRecycleBinText);
                Assert.Equal("Копии в ваших папках (9)", dialog.FolderChoiceTitle);
            };
            viewModel.RemovePickedDuplicatesCommand.Execute(null);
            await viewModel.PickedDuplicatesRemoval;
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }

        await using var library = built!;
        // 3 groups to the Recycle Bin, 3 only out of Pearl (their files stay on disk).
        Assert.Equal(3, bin.Recycled.Count);
        Assert.True(File.Exists(Path.Combine(library.Folder("Telegram Desktop"), "IMG_4000.JPG")));
        Assert.Empty(library.ViewModel.DuplicateGroups);
    }

    [Fact]
    public void The_result_names_only_the_bins_that_got_copies()
    {
        // T183: no "0 copies in Pearl Trash" when nothing went there, and the other way round.
        PearlLanguage.Apply(UiLanguage.Russian);
        try
        {
            Assert.Equal("В корзине Windows — 9 копий.", LibraryShellViewModel.DescribePickedRemoval(9, 6, 9, 0, 0, 0).Detail);
            Assert.Equal("В корзине Pearl — 2 копии.", LibraryShellViewModel.DescribePickedRemoval(2, 2, 0, 2, 0, 0).Detail);
            Assert.Equal("В корзине Windows — 3 копии, в корзине Pearl — 1 копия.", LibraryShellViewModel.DescribePickedRemoval(4, 3, 3, 1, 0, 0).Detail);
            // All only out of Pearl: no bin to name.
            Assert.Equal("", LibraryShellViewModel.DescribePickedRemoval(5, 5, 0, 0, 0, 0).Detail);
            Assert.DoesNotContain("0 ", LibraryShellViewModel.DescribePickedRemoval(3, 3, 3, 0, 1, 0).Detail);
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
        }

        Assert.Equal("1 copy in Pearl Trash.", LibraryShellViewModel.DescribePickedRemoval(1, 1, 0, 1, 0, 0).Detail);
    }

    [Fact]
    public void The_dialog_for_many_groups_always_shows_one_option_ticked()
        => WalkthroughUiTests.RunUi(async () =>
        {
            for (var round = 0; round < 6; round++)
            {
                var recycleBin = round % 3 != 2;
                var groups = Enumerable.Range(0, 3 + round).Select(index => Group(round * 10 + index, recycleBin || index % 2 == 0)).ToList();
                var dialog = new DuplicateRemovalDialogViewModel(groups);
                var window = new DuplicateRemovalWindow(dialog)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
                };
                window.Show();
                try
                {
                    await WalkthroughUiTests.SettleAsync();
                    var bin = (RadioButton)window.FindName("RecycleBinOption");
                    var pearl = (RadioButton)window.FindName("PearlOnlyOption");
                    Assert.True((bin.IsChecked == true) ^ (pearl.IsChecked == true), $"round {round}: one option ticked");
                    Assert.Equal(dialog.Mode == DuplicateRemovalMode.WindowsRecycleBin, bin.IsChecked == true);
                    Assert.True(((Button)window.FindName("RemoveButton")).IsEnabled);
                    Assert.Equal(dialog.CanUseRecycleBin, bin.IsEnabled);
                }
                finally
                {
                    window.Close();
                }
            }
        });

    // Pictures for the owner (only when PEARL_T180_SHOTS names a folder) ------------------------------------------------

    [Fact]
    [Trait("Category", "Slow")]
    public void Pictures_of_the_list_an_open_row_the_bar_and_the_confirmation()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T180_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            var themes = new ThemeManager(Application.Current.Resources, new BackupsPicturesT114Tests.LightSystem());
            try
            {
                foreach (var (language, theme, width, height) in new[] { (UiLanguage.Russian, AppTheme.Light, 1920, 1080), (UiLanguage.English, AppTheme.Dark, 1280, 720) })
                {
                    PearlLanguage.Apply(language);
                    themes.Apply(theme);
                    await PicturesAsync(folder, language == UiLanguage.Russian, theme, width, height);
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
            }
        }, TimeSpan.FromMinutes(8));
    }

    private static async Task PicturesAsync(string folder, bool russian, AppTheme theme, int width, int height)
    {
        // Drawn scenes (each group its own picture), a copy of some in Telegram Desktop on a drive without a Recycle Bin.
        var scenes = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "duplicates-scenes");
        var bin = new FakeRecycleBin { NoRecycleBin = path => path.Contains("Telegram Desktop", StringComparison.Ordinal) };
        await using var library = await Library.CreateAsync(12, third: 4, bin: bin,
            content: (index, _) => [.. File.ReadAllBytes(SimilarPictures.Draw(scenes, index % 7)), .. new byte[index + 1]],
            setUp: async paths =>
            {
                var ids = new List<string>();
                await using (var connection = new SqliteConnectionFactory().CreateConnection(paths))
                {
                    await connection.OpenAsync();
                    await using var command = connection.CreateCommand();
                    command.CommandText = "SELECT id FROM assets;";
                    await using var reader = await command.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        ids.Add(reader.GetString(0));
                    }
                }

                await using var service = new ThumbnailService(paths, options: new ThumbnailServiceOptions { EnableBacklog = false });
                await service.StartAsync();
                foreach (var id in ids)
                {
                    await service.RequestAsync(id, ThumbnailVariant.Small, ThumbnailPriority.Visible);
                }
            });
        var viewModel = library.ViewModel;
        var window = BackupsPicturesT114Tests.Show(viewModel, width, height);
        try
        {
            async Task ShootAsync(string name, Window? over = null)
            {
                await WalkthroughUiTests.SettleAsync();
                await Task.Delay(500);
                await WalkthroughUiTests.SettleAsync();
                var tag = $"{(russian ? "ru" : "en")}-{theme.ToString().ToLowerInvariant()}-{width}x{height}";
                BackupsPicturesT114Tests.Save(over ?? window, Path.Combine(folder, $"{name}-{tag}.png"), 0, background: over is not null);
            }

            viewModel.NavigateToPage(LibraryShellViewModel.DuplicatesPage);
            await viewModel.DuplicateListLoad;
            await Task.Delay(800);
            foreach (var index in new[] { 0, 1, 2, 4, 5, 7 })
            {
                viewModel.PickDuplicateGroup(viewModel.DuplicateGroups[index], range: false);
            }

            await ShootAsync("1-list-ticked-and-the-bar");
            if (!russian)
            {
                return;
            }

            // An open row: its copies; a click keeps another one.
            viewModel.DuplicateGroups[1].IsExpanded = true;
            await ShootAsync("2-open-row");
            viewModel.DuplicateGroups[1].IsExpanded = false;

            // The one confirmation for the ticked groups.
            var dialog = new DuplicateRemovalDialogViewModel(viewModel.PickedDuplicateGroups);
            var confirmation = new DuplicateRemovalWindow(dialog)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
            };
            confirmation.Show();
            try
            {
                await ShootAsync("3-confirmation", confirmation);
            }
            finally
            {
                confirmation.Close();
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static int made;

    /// <summary>A group of two copies in the person's folders (no file needed).</summary>
    private static DuplicateGroupViewModel Group(int index, bool recycleBin)
    {
        DuplicateCopyView Copy(string folder) => new($"a-{index}-{folder}-{Interlocked.Increment(ref made)}", DuplicateCopyLocation.LibraryFolder, "f-" + folder, folder, @"G:\" + folder, @"G:\Library",
            $"IMG_{4000 + index}.JPG", 3_400_000, null, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-2), false, 0, null, null, null, true)
        {
            FileExists = true,
            CanUseWindowsRecycleBin = recycleBin,
            WindowsRecycleBinUnavailableReason = recycleBin ? null : "Network drive."
        };
        return new DuplicateGroupViewModel(new DuplicateGroupView($"sha-{index}", 3_400_000, DateTimeOffset.UtcNow, false, [Copy("Фото"), Copy("Загрузки")]), LibraryPaths.FromRoot(@"G:\Library"));
    }
}
