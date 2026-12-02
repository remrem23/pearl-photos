using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T160 (D47, D48): Similar photos' screen. Nothing is marked in advance and nothing moves before "Put N in Pearl Trash";
/// the keys; the end of a portion; Ctrl+Z; the left menu's "new"; the pictures for the owner (PEARL_T160_SHOTS).
/// </summary>
[Collection("Pearl language")]
public sealed class SimilarScreenT160Tests
{
    private static readonly string Pictures = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "similar-pictures");

    private sealed class Moves
    {
        public List<IReadOnlyList<KeepAndTrashGroup>> Applied { get; } = [];

        public List<KeepAndTrashAction> Undone { get; } = [];

        public Task<KeepAndTrashAction> ApplyAsync(LibraryPaths paths, IReadOnlyList<KeepAndTrashGroup> groups)
        {
            Applied.Add(groups);
            var trashed = groups.SelectMany(group => group.Trash).ToList();
            return Task.FromResult(new KeepAndTrashAction("a-1", DateTimeOffset.UtcNow, trashed, trashed, [], [], [], []));
        }

        public Task<KeepAndTrashUndoResult> UndoAsync(LibraryPaths paths, KeepAndTrashAction action)
        {
            Undone.Add(action);
            return Task.FromResult(new KeepAndTrashUndoResult(action.TrashedAssets.Count, 0, 0, []));
        }
    }

    private static (SimilarPhotosViewModel Screen, FakeSimilarService Search, Moves Moves) Make()
    {
        var search = FakeSimilarService.Mock(Pictures);
        var moves = new Moves();
        var library = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "similar-library"));
        var screen = new SimilarPhotosViewModel(search, () => library, moves.ApplyAsync, moves.UndoAsync);
        return (screen, search, moves);
    }

    private static void InRussian(Func<Task> test)
        => WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                await test();
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });

    [Fact]
    public void The_first_page_says_where_to_start_with_the_numbers_and_the_months()
        => InRussian(async () =>
        {
            var (screen, search, _) = Make();
            await screen.OpenAsync();
            Assert.Equal(1, search.Starts);
            Assert.True(screen.IsOverview);
            Assert.Equal("Начните с ноября: 12 групп, около 3 минут", screen.HeroTitle);
            Assert.Equal("Разобрать ноябрь", screen.HeroButtonText);
            Assert.Equal("12", screen.StatGroups);
            Assert.Equal("групп в ноябре", screen.StatGroupsLabel);
            Assert.Equal("2 из 5", screen.StatMonths);
            Assert.Equal("186", screen.StatTrashed);
            Assert.Equal("снимков убрано в корзину за всё время", screen.StatTrashedLabel);
            Assert.Equal(5, screen.Months.Count);
            Assert.True(screen.Months[0].IsNext);
            Assert.Equal("Начать", screen.Months[0].ButtonText);
            Assert.Equal("12 групп · 9 серий, 3 копии · ~3 мин", screen.Months[0].WhatText);
            Assert.Equal("Открыть", screen.Months[1].ButtonText);
            Assert.Equal("оставлено 31, убрано 74", screen.Months[3].WhatText);
            Assert.Equal("Посмотреть", screen.Months[3].ButtonText);
            Assert.Equal("2 группы отмечены «это разные»", screen.Months[4].WhatText);
            Assert.False(screen.IsSearchVisible);
        });

    [Fact]
    public void The_first_search_shows_its_progress_and_ready_months_open_at_once()
        => InRussian(async () =>
        {
            var (screen, search, _) = Make();
            search.Progress = new SimilarSearchProgress(SimilarSearchState.Running, 34_120, 98_536, 0, TimeSpan.FromSeconds(70), ["2026-11", "2026-10", "2026-09"]);
            await screen.OpenAsync();
            Assert.True(screen.IsSearchVisible);
            var space = PearlLanguage.Russian.NumberFormat.NumberGroupSeparator;
            Assert.Equal($"Проверено 34{space}120 из 98{space}536 снимков · осталось около 1 минуты · уже готовы: ноябрь, октябрь и сентябрь", screen.SearchText);
            Assert.True(screen.Months[0].IsReady);
            Assert.False(screen.Months[3].IsReady);
            Assert.Equal("ещё ищет…", screen.Months[3].WhatText);
            screen.PauseCommand.Execute(null);
            Assert.True(search.Paused);
            Assert.True(screen.IsSearchPaused);
            screen.ResumeCommand.Execute(null);
            Assert.False(search.Paused);
        });

    [Fact]
    public void A_group_starts_with_nothing_marked_and_the_keys_mark_what_stays()
        => InRussian(async () =>
        {
            var (screen, _, moves) = Make();
            await screen.OpenAsync();
            await screen.OpenMonthAsync(screen.StartMonth);
            Assert.True(screen.IsGroup);
            Assert.Equal("Группа 1 из 12", screen.GroupOfText);
            Assert.StartsWith("Дача 2026 · 14 ноября 2026, ", screen.GroupWhere, StringComparison.Ordinal);
            Assert.Equal("Серия · 7 кадров, 1 копия · iPhone 15 Pro", screen.GroupKind);
            Assert.All(screen.CurrentGroup!.Frames, frame => Assert.False(frame.IsKept));
            Assert.False(screen.CanApplyGroup);
            Assert.Equal("Отметьте, что оставить", screen.ApplyText);
            Assert.Equal("Отметьте, какие кадры оставить", screen.InheritHint);

            // → Space → Space: shots 2 and 3 stay.
            Assert.True(screen.HandleKey(Key.Right, control: false));
            Assert.True(screen.HandleKey(Key.Space, control: false));
            screen.HandleKey(Key.Right, control: false);
            screen.HandleKey(Key.Space, control: false);
            Assert.Equal(2, screen.CurrentGroup.KeepCount);
            Assert.Equal("Оставить 2, убрать 6", screen.ApplyText);
            // Shot 2 is a favorite and stays: Favorites go nowhere; shot 4's album goes to the kept ones.
            Assert.Equal(["«Лето на даче»"], screen.InheritLines.Select(line => line.What));

            // Ctrl+Z takes back the last mark.
            Assert.True(screen.HandleKey(Key.Z, control: true));
            Assert.Equal(1, screen.CurrentGroup.KeepCount);
            screen.HandleKey(Key.Space, control: false);

            // C compares: the contender on the right; the arrows change it, the left one stays.
            screen.HandleKey(Key.C, control: false);
            Assert.True(screen.IsCompare);
            Assert.Equal(2, screen.Zoom);
            var left = screen.CurrentFrame;
            screen.HandleKey(Key.Right, control: false);
            Assert.Same(left, screen.CurrentFrame);
            Assert.NotSame(left, screen.CompareFrame);
            screen.HandleKey(Key.Z, control: false);
            Assert.Equal(1, screen.Zoom);
            screen.HandleKey(Key.C, control: false);
            Assert.False(screen.IsCompare);

            // Enter: done, the next group. Nothing has moved.
            Assert.True(screen.HandleKey(Key.Enter, control: false));
            Assert.Equal("Группа 2 из 12", screen.GroupOfText);
            Assert.Equal("Копия · 3 файла", screen.GroupKind);
            Assert.Empty(moves.Applied);
        });

    [Fact]
    public void The_end_of_a_portion_shows_what_goes_and_only_its_button_moves_anything()
        => InRussian(async () =>
        {
            var (screen, search, moves) = Make();
            await screen.OpenAsync();
            await screen.OpenMonthAsync(screen.StartMonth);

            // Group 1: shot 1 stays (it has a RAW beside it), six go. Group 2: "these are different". Group 3: one shot
            // taken out of the group, one stays. The rest skipped.
            screen.HandleKey(Key.Space, control: false);
            screen.HandleKey(Key.Enter, control: false);
            screen.DifferentCommand.Execute(null);
            Assert.Equal("Группа 3 из 12", screen.GroupOfText);
            screen.RemoveFrameCommand.Execute(null);
            screen.HandleKey(Key.Space, control: false);
            screen.HandleKey(Key.Enter, control: false);
            while (screen.IsGroup)
            {
                screen.SkipGroupCommand.Execute(null);
            }

            Assert.True(screen.IsRemoving);
            Assert.Empty(moves.Applied);
            var third = search.Groups["2026-11"][2];
            var going = 7 + (third.Frames.Count - 2);
            Assert.Equal(going, screen.RemovingCount);
            Assert.StartsWith($"Ноябрь 2026: вы убираете {going} снимк", screen.RemovingTitle, StringComparison.Ordinal);
            Assert.Equal("избранное, 1 альбом", screen.SumInherit);

            // A click keeps a photo (shot 2, the favorite); Ctrl+Z takes it back to "going", a click again.
            var favorite = screen.RemovalTiles.Single(tile => tile.Frame.Frame.AssetId == "n1-1");
            screen.ToggleReturnCommand.Execute(favorite);
            Assert.True(favorite.IsReturned);
            Assert.Equal(going - 1, screen.RemovingCount);
            Assert.Equal("1 альбом", screen.SumInherit);
            Assert.Equal($"Убрать {going - 1} в корзину Pearl", screen.PutInTrashText);

            await screen.PutInTrashAsync();
            var applied = Assert.Single(moves.Applied);
            Assert.Equal(2, applied.Count);
            // Both files of the RAW+JPEG pair stay together; the returned favorite stays.
            Assert.Equal(["n1-0", "n1-0-raw", "n1-1"], applied[0].Keep.Order());
            Assert.Equal(6, applied[0].Trash.Count);
            Assert.Contains("n1-2-copy", applied[0].Trash);
            Assert.DoesNotContain("n1-1", applied[0].Trash);
            Assert.Equal(["g-copy"], search.Different);
            Assert.Single(search.TakenOut);
            var reviewed = Assert.Single(search.Reviewed);
            Assert.Equal("2026-11", reviewed.Month);
            Assert.Equal(going - 1, reviewed.Trashed);
            Assert.Equal(screen.PortionFrameCount - (going - 1), reviewed.Kept);

            Assert.True(screen.IsDone);
            Assert.Equal("ноябрь разобран", screen.DoneChip);
            Assert.Equal($"Оставлено {reviewed.Kept}, убрано {reviewed.Trashed}", screen.DoneTitle);
            Assert.Equal("Дальше: октябрь, 27 групп.", screen.NextMonthText);
            Assert.Equal("Разобрать октябрь", screen.NextMonthButton);

            // Ctrl+Z after "Put in Trash": T159's undo of exactly that.
            Assert.True(screen.HandleKey(Key.Z, control: true));
            await Task.Delay(50);
            Assert.Single(moves.Undone);
            Assert.False(screen.CanUndoPortion);
            // T163: the month is not gone through any more; the decisions are back on "you're removing N".
            Assert.Equal(["2026-11"], search.Unmarked);
            Assert.True(screen.IsRemoving);
            Assert.Equal(going - 1, screen.RemovingCount);
        });

    [Fact]
    public void A_copy_of_a_shot_says_so_and_comparing_describes_both_shots()
        => InRussian(async () =>
        {
            var (screen, _, _) = Make();
            await screen.OpenAsync();
            await screen.OpenMonthAsync(screen.StartMonth);
            var group = screen.CurrentGroup!;
            Assert.Equal(7, group.OwnFrameCount);
            Assert.Equal(1, group.CopyCount);

            // T162, T164: the copy of shot 3 stands after it, tagged, with its size; "This shot" says where it came from.
            var copy = group.Frames[3];
            Assert.True(copy.IsCopyOf);
            Assert.Equal("копия кадра 3", copy.CopyOfText);
            Assert.EndsWith("КБ", copy.StripLabel, StringComparison.Ordinal);
            Assert.Equal(4, group.Frames[4].Number);
            screen.ShowFrameCommand.Execute(copy);
            var info = Assert.Single(screen.InfoCards);
            Assert.StartsWith("Копия кадра 3 · ", info.Title, StringComparison.Ordinal);
            Assert.Equal("откуда: WhatsApp", info.From);
            Assert.Equal($"{PearlFormat.Size(copy.Frame.FileSizeBytes)} · 1600 × 1200 · JPEG", info.File);
            Assert.StartsWith("Копия кадра 3 · ", screen.CurrentPaneText, StringComparison.Ordinal);

            // Comparing: both shots, shortly, each under its side.
            screen.ShowFrameCommand.Execute(group.Frames[0]);
            screen.HandleKey(Key.C, control: false);
            Assert.Equal("Два кадра", screen.InfoCardTitle);
            Assert.Equal(2, screen.InfoCards.Count);
            Assert.Equal("Слева", screen.InfoCards[0].Side);
            Assert.StartsWith("Кадр 1 из 7", screen.InfoCards[0].Title, StringComparison.Ordinal);
            Assert.Equal("Справа, претендент", screen.InfoCards[1].Side);
            Assert.StartsWith("Кадр 2 из 7", screen.InfoCards[1].Title, StringComparison.Ordinal);
            screen.HandleKey(Key.C, control: false);
            Assert.Equal("Этот кадр", screen.InfoCardTitle);
        });

    [Fact]
    public void Nothing_kept_in_a_portion_removes_nothing_and_still_finishes_the_month()
        => InRussian(async () =>
        {
            var (screen, search, moves) = Make();
            await screen.OpenAsync();
            await screen.OpenMonthAsync(screen.StartMonth);
            while (screen.IsGroup)
            {
                screen.SkipGroupCommand.Execute(null);
            }

            Assert.Equal(0, screen.RemovingCount);
            Assert.Equal("Готово, ничего не убирать", screen.PutInTrashText);
            await screen.PutInTrashAsync();
            Assert.Empty(moves.Applied);
            Assert.Equal(("2026-11", screen.PortionFrameCount, 0), Assert.Single(search.Reviewed));
        });

    [Fact]
    public void The_left_menu_tags_it_new_until_it_is_opened_and_the_page_opens()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true });
            await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
            var viewModel = screen.ViewModel;
            var search = FakeSimilarService.Mock(Pictures);
            viewModel.SimilarServiceOverride = search;
            var window = BackupsPicturesT114Tests.Show(viewModel, 1440, 900);
            try
            {
                await viewModel.StartAsync(null);
                await WalkthroughUiTests.SettleAsync();
                Assert.True(viewModel.IsSimilarNew);
                Assert.True(((FrameworkElement)window.FindName("SimilarNavNew")).IsVisible);

                viewModel.NavigateToPage(LibraryShellViewModel.SimilarPage);
                await viewModel.SimilarPageLoad;
                await WalkthroughUiTests.SettleAsync();
                Assert.True(viewModel.IsSimilarPage);
                Assert.False(viewModel.IsSimilarNew);
                Assert.False(((FrameworkElement)window.FindName("SimilarNavNew")).IsVisible);
                Assert.True(((FrameworkElement)window.FindName("SimilarPhotosPage")).IsVisible);
                Assert.True((await new AppSettingsService(settingsFile).LoadAsync()).SimilarPhotosOpened);
                Assert.Equal(1, search.Starts);
            }
            finally
            {
                window.Close();
            }
        });

    // Pictures for the owner (only when PEARL_T160_SHOTS names a folder) -----------------------------------------------

    [Fact]
    [Trait("Category", "Slow")]
    public void Pictures_of_the_section_a_group_comparing_two_and_the_end_of_a_portion()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T160_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            var themes = new ThemeManager(Application.Current.Resources, new BackupsPicturesT114Tests.LightSystem());
            try
            {
                foreach (var (language, theme) in new[] { (UiLanguage.Russian, AppTheme.Light), (UiLanguage.English, AppTheme.Dark) })
                {
                    PearlLanguage.Apply(language);
                    themes.Apply(theme);
                    await PicturesAsync(folder, $"{(language == UiLanguage.Russian ? "ru" : "en")}-{theme.ToString().ToLowerInvariant()}");
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
            }
        }, TimeSpan.FromMinutes(10));
    }

    /// <summary>T164's pictures (RU, light, 1920 x 1080; only when PEARL_T164_SHOTS names a folder).</summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void Pictures_of_T164_copy_of_a_shot_the_folder_both_shots_and_the_menu_icon()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T164_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
                await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false, SimilarPhotosOpened = true });
                await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
                var viewModel = screen.ViewModel;
                var search = FakeSimilarService.Mock(Pictures);
                viewModel.SimilarServiceOverride = search;
                var moves = new Moves();
                viewModel.SimilarMovesOverride = (moves.ApplyAsync, moves.UndoAsync);
                var window = BackupsPicturesT114Tests.Show(viewModel, 1920, 1080);
                try
                {
                    async Task ShootAsync(string name)
                    {
                        await WalkthroughUiTests.SettleAsync();
                        await Task.Delay(1200);
                        await WalkthroughUiTests.SettleAsync();
                        BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"{name}-ru-light-1920.png"), 0);
                    }

                    await viewModel.StartAsync(null);
                    viewModel.NavigateToPage(LibraryShellViewModel.SimilarPage);
                    await viewModel.SimilarPageLoad;
                    var similar = viewModel.SimilarPhotos;
                    // 4: the menu's icon (the section open: its item filled), beside Duplicates.
                    await ShootAsync("4-menu-icon");

                    // 1, 2: a burst with a copy of shot 3 (tagged, its size; "This shot" says where it came from), the
                    // folder's name in the title.
                    await similar.OpenMonthAsync(similar.StartMonth);
                    similar.ShowFrameCommand.Execute(similar.CurrentGroup!.Frames[3]);
                    await ShootAsync("1-copy-of-a-shot-and-2-folder");

                    // 3: comparing two: "Two shots", the left one and the contender.
                    similar.ShowFrameCommand.Execute(similar.CurrentGroup.Frames[0]);
                    similar.HandleKey(Key.Space, control: false);
                    similar.HandleKey(Key.C, control: false);
                    similar.HandleKey(Key.Right, control: false);
                    await ShootAsync("3-compare-both-shots");
                    similar.HandleKey(Key.C, control: false);

                    // 2: Ctrl+Z after "Put in Trash" takes the month's mark back: "you're removing N" again, November
                    // not gone through on the first page.
                    similar.HandleKey(Key.Enter, control: false);
                    while (similar.IsGroup)
                    {
                        similar.SkipGroupCommand.Execute(null);
                    }

                    await similar.PutInTrashAsync();
                    await ShootAsync("2-done-before-undo");
                    await similar.UndoAsync();
                    await ShootAsync("2-after-undo-removing-again");
                    similar.ToMonthsCommand.Execute(null);
                    await Task.Delay(100);
                    await ShootAsync("2-after-undo-month-not-done");
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        }, TimeSpan.FromMinutes(5));
    }

    private static async Task PicturesAsync(string folder, string tag)
    {
        var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
        await using var screen = await BackupsScreenT114Tests.Screen.CreateAsync(settingsFile);
        var viewModel = screen.ViewModel;
        var search = FakeSimilarService.Mock(Pictures);
        viewModel.SimilarServiceOverride = search;
        var window = BackupsPicturesT114Tests.Show(viewModel, 1280, 720);
        try
        {
            await viewModel.StartAsync(null);
            viewModel.NavigateToPage(LibraryShellViewModel.SimilarPage);
            await viewModel.SimilarPageLoad;
            var similar = viewModel.SimilarPhotos;

            async Task ShootAsync(string name)
            {
                foreach (var (size, width, height) in new[] { ("1280", 1280d, 720d), ("1920", 1920d, 1080d) })
                {
                    window.Width = width;
                    window.Height = height;
                    await WalkthroughUiTests.SettleAsync();
                    await Task.Delay(150);
                    await WalkthroughUiTests.SettleAsync();
                    BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"{name}-{tag}-{size}.png"), 0);
                }
            }

            await ShootAsync("1-section");
            search.Raise(new SimilarSearchProgress(SimilarSearchState.Running, 34_120, 98_536, 0, TimeSpan.FromSeconds(70), ["2026-11", "2026-10", "2026-09"]));
            await WalkthroughUiTests.SettleAsync();
            await ShootAsync("2-first-search");
            search.Raise(new SimilarSearchProgress(SimilarSearchState.Done, 98_536, 98_536, 0, null, ["2026-11", "2026-10", "2026-09", "2026-08", "2026-07"]));
            await similar.RefreshOverviewAsync();

            await similar.OpenMonthAsync(similar.StartMonth);
            similar.HandleKey(Key.Right, control: false);
            similar.HandleKey(Key.Space, control: false);
            similar.HandleKey(Key.Right, control: false);
            similar.HandleKey(Key.Right, control: false);
            await ShootAsync("3-group");
            similar.HandleKey(Key.Space, control: false);
            similar.HandleKey(Key.C, control: false);
            similar.Zoom = 2.2;
            similar.PanBy(0.08, -0.04);
            await ShootAsync("4-compare");
            similar.HandleKey(Key.C, control: false);
            similar.HandleKey(Key.Enter, control: false);
            await ShootAsync("5-copy");
            similar.DifferentCommand.Execute(null);
            for (var group = 0; similar.IsGroup && group < 20; group++)
            {
                if (group % 3 == 0)
                {
                    similar.HandleKey(Key.Space, control: false);
                    similar.HandleKey(Key.Enter, control: false);
                }
                else
                {
                    similar.SkipGroupCommand.Execute(null);
                }
            }

            similar.ToggleReturnCommand.Execute(similar.RemovalTiles.FirstOrDefault(tile => tile.Frame.IsFavorite || tile.Frame.HasAlbum) ?? similar.RemovalTiles.FirstOrDefault());
            await ShootAsync("6-removing");
        }
        finally
        {
            window.Close();
        }
    }
}

/// <summary>
/// Tests that apply Pearl's language (one for the whole process) and check words or numbers in it: they run alone, so
/// another test switching the language meanwhile doesn't change what they read (T151, T160, T161).
/// </summary>
[CollectionDefinition("Pearl language", DisableParallelization = true)]
public sealed class PearlLanguageCollection;
