using System.IO;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T206 (D60, mock T194): the People pages on T205's engine, with made-up drawn people (<see cref="PeopleFixture"/>). The
/// menu and the off page, the first look (names at once, questions after), the list (favorites dragged, everyone,
/// without a name, hidden), a person's page, Review (one by one, the grid, "one person?"), and the two rebuilds.
/// </summary>
[Collection("Pearl language")]
public sealed class PeopleT206Tests
{
    private sealed class RecordingViewers : IViewerWindowService
    {
        public List<ViewerViewModel> Shown { get; } = [];

        public void ShowViewer(ViewerViewModel viewModel) => Shown.Add(viewModel);
    }

    private static async Task<string> SettingsAsync()
    {
        var file = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await new AppSettingsService(file).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
        return file;
    }

    private static async Task<(LibraryShellViewModel Shell, DesktopLibraryCoordinator Coordinator)> ShellAsync(LibraryPaths paths, string settings, bool pauseSearch = false, IViewerWindowService? viewers = null)
    {
        var coordinator = new DesktopLibraryCoordinator();
        if (pauseSearch)
        {
            // The first look holds (no face model runs in the tests).
            coordinator.PausePeopleSearch();
        }

        var shell = new LibraryShellViewModel(coordinator: coordinator, appSettingsService: new AppSettingsService(settings), viewerWindowService: viewers);
        await shell.StartAsync(null);
        await shell.OpenLibraryAsync(paths.Root);
        return (shell, coordinator);
    }

    private static async Task OpenPeopleAsync(LibraryShellViewModel shell)
    {
        shell.NavigateCommand.Execute(LibraryShellViewModel.PeoplePage);
        await shell.PeoplePageLoad;
    }

    private static void RunUi(Func<Task> test, UiLanguage language = UiLanguage.Russian) => WalkthroughUiTests.RunUi(async () =>
    {
        try
        {
            PearlLanguage.Apply(language);
            await test();
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
            SqliteConnection.ClearAllPools();
        }
    }, TimeSpan.FromMinutes(3));

    private static async Task SqlAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public void People_is_in_the_menu_and_off_until_turned_on_saying_what_it_does()
        => RunUi(async () =>
        {
            var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
            var settings = await SettingsAsync();
            var (shell, _) = await ShellAsync(paths, settings);
            try
            {
                var window = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
                Assert.Contains("x:Name=\"PeopleNavItem\"", window, StringComparison.Ordinal);
                Assert.DoesNotContain("MainSidebar_PeopleLater", window, StringComparison.Ordinal);
                Assert.True(shell.IsPeopleNew);

                await OpenPeopleAsync(shell);
                var people = shell.People;
                Assert.True(shell.IsPeopleNavigation);
                Assert.False(shell.IsPeopleNew);
                Assert.True(people.IsOff);
                Assert.Equal(Strings.People_OffSubtitle, people.Subtitle);
                Assert.Contains("никуда не отправляются", Strings.People_OffPrivateText, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(people.EstimateText));

                // "Turn on": People is on, the (empty) library is looked through, and the page says what goes on.
                await ((AsyncRelayCommand)people.EnableCommand).ExecuteAsync();
                Assert.True(people.IsEnabled);
                Assert.True(people.IsList);
                Assert.True(people.IsListEmpty);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(paths.Root);
            }
        });

    [Fact]
    public void The_first_look_shows_its_progress_and_pause_names_can_be_given_and_questions_wait()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync(firstPassDone: false);
            var settings = await SettingsAsync();
            var (shell, _) = await ShellAsync(fixture.Paths, settings, pauseSearch: true);
            try
            {
                await OpenPeopleAsync(shell);
                var people = shell.People;
                Assert.True(people.IsFirstPass);
                Assert.True(people.IsSearching);
                Assert.Equal(PeopleScanState.Paused, people.Status!.State);
                Assert.True(people.IsPaused);
                Assert.Equal("проверено 165 из 220", people.ProgressText);
                Assert.Equal(0.75, people.Progress, 3);
                Assert.Equal(Strings.People_SearchSubtitle, people.Subtitle);
                Assert.True(people.ShowNamesNowTip);
                // People appear already (5 photos and more), with "found" in the numbers.
                Assert.True(people.PeopleCount > 0);
                Assert.Contains("найден", people.PeopleLabel, StringComparison.Ordinal);
                // D60: "Is this Anna?" waits for the end of the first look.
                Assert.False(people.CanReview);
                Assert.Equal("Проверить 0", people.ReviewTabText);

                // A name is given at once.
                var unnamed = people.Rows.OfType<PeopleCardRow>().SelectMany(row => row.Cards).First(card => !card.HasName);
                await people.SaveNameAsync(unnamed.PersonId, "Тимур", null, alsoBirthDate: false);
                Assert.Contains(people.PeopleForChoice(), person => person.Name == "Тимур");

                // The battery's pause says so.
                Assert.Contains("батареи", Strings.People_StateOnBattery, StringComparison.Ordinal);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });

    [Fact]
    public void The_list_has_favorites_in_their_order_everyone_by_photos_without_a_name_and_hidden()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync();
            var settings = await SettingsAsync();
            var (shell, _) = await ShellAsync(fixture.Paths, settings);
            try
            {
                await OpenPeopleAsync(shell);
                var people = shell.People;
                Assert.True(people.IsList);
                Assert.False(people.IsFirstPass);
                people.SetColumns(4, 6);
                var headers = people.Rows.OfType<PeopleHeaderRow>().Select(row => row.Title).ToList();
                Assert.Equal("Избранные", headers[0]);
                Assert.Equal("Все люди", headers[1]);
                Assert.StartsWith("Без имени · ", headers[2], StringComparison.Ordinal);
                Assert.All(people.Rows.OfType<PeopleCardRow>(), row => Assert.InRange(row.Cards.Count, 1, 4));
                var favorites = people.Rows.OfType<PeopleCardRow>().First().Cards;
                Assert.Equal(["Аня", "Петя"], favorites.Select(card => card.Name));
                Assert.Equal(1, people.HiddenCount);
                Assert.True(people.CanReview);

                // Everyone by number of photos.
                var named = people.PeopleForChoice().Where(person => !person.IsFavorite && person.Name is not null).ToList();
                Assert.Equal(named.OrderByDescending(person => person.PhotoCount).Select(person => person.PersonId), named.Select(person => person.PersonId));

                // A favorite dragged before the other: the order is the person's.
                await people.MoveFavoriteAsync(fixture.PersonId("Петя"), fixture.PersonId("Аня"));
                Assert.Equal(["Петя", "Аня"], people.Rows.OfType<PeopleCardRow>().First().Cards.Select(card => card.Name));

                // Hidden: their own list, and back.
                people.ShowHiddenCommand.Execute(null);
                await Task.Delay(200);
                Assert.True(people.IsHidden);
                var hidden = Assert.Single(people.Rows.OfType<PeopleCardRow>().SelectMany(row => row.Cards));
                people.UnhideCommand.Execute(hidden);
                await Task.Delay(300);
                await people.RefreshAsync();
                Assert.Equal(0, people.HiddenCount);

                // Faces come cut from the thumbnail by the box.
                var face = favorites[0].Face;
                Assert.True(face.HasFace);
                _ = face.Image;
                for (var wait = 0; wait < 40 && face.Image is null; wait++)
                {
                    await Task.Delay(50);
                }

                Assert.NotNull(face.Image);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });

    [Fact]
    public void A_persons_page_has_their_photos_by_month_cover_birthday_and_who_they_are_with()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync();
            var settings = await SettingsAsync();
            var viewers = new RecordingViewers();
            var (shell, _) = await ShellAsync(fixture.Paths, settings, viewers: viewers);
            try
            {
                await OpenPeopleAsync(shell);
                var people = shell.People;
                people.SetColumns(4, 6);
                var anna = fixture.PersonId("Аня");
                await people.OpenPersonAsync(anna);
                Assert.True(people.IsPerson);
                Assert.Equal("Аня", people.PersonName);
                var count = people.Person!.PhotoCount;
                Assert.StartsWith(PearlText.Plural(Strings.People_PhotoCount, count), people.PersonSubtitle, StringComparison.Ordinal);
                Assert.EndsWith(PearlText.Plural(Strings.People_Age, PeoplePageViewModel.AgeOn(new DateOnly(2021, 3, 14), DateOnly.FromDateTime(DateTime.Today))), people.PersonSubtitle, StringComparison.Ordinal);
                Assert.Equal("14 марта 2021", people.BirthDateText);
                Assert.True(people.PersonRows.OfType<PersonMonthRow>().Any());
                Assert.Equal(count, people.PersonRows.OfType<PersonTileRow>().Sum(row => row.Tiles.Count));
                Assert.NotEmpty(people.Companions);
                Assert.NotEmpty(people.CoverFaces);

                // A photo opens the usual viewer, walking her photos.
                var tile = people.PersonRows.OfType<PersonTileRow>().First().Tiles[0];
                people.OpenPersonPhotoCommand.Execute(tile);
                for (var wait = 0; wait < 50 && viewers.Shown.Count == 0; wait++)
                {
                    await Task.Delay(50);
                }

                Assert.Equal(tile.AssetId, Assert.Single(viewers.Shown).CurrentAssetId);

                // "Most often with…": the photos where both are, in the usual grid.
                var companion = people.Companions[0];
                people.OpenTogetherCommand.Execute(companion);
                for (var wait = 0; wait < 50 && !shell.IsPlacesPhotosActive; wait++)
                {
                    await Task.Delay(50);
                }

                await shell.PageLoad;
                Assert.Equal($"Аня и {companion.DisplayName}", shell.LibraryGridTitle);
                Assert.Equal(companion.Companion.PhotosTogether, shell.TimelineGroups.SelectMany(group => group.Items).Count());
                Assert.True(shell.IsPeopleNavigation);
                Assert.Equal(Strings.People_BackToPeople, shell.ChosenPhotosBackText);
                shell.BackToPlacesCommand.Execute(null);
                await shell.PeoplePageLoad;
                Assert.True(shell.IsPeoplePage);
                await people.OpenPersonAsync(anna);

                // "This is not Anna": the photo leaves her page, for good.
                var notHer = people.PersonRows.OfType<PersonTileRow>().First().Tiles[0];
                people.NotThemCommand.Execute(notHer);
                for (var wait = 0; wait < 50 && people.PersonRows.OfType<PersonTileRow>().SelectMany(row => row.Tiles).Any(t => t.AssetId == notHer.AssetId); wait++)
                {
                    await Task.Delay(50);
                }

                Assert.DoesNotContain(people.PersonRows.OfType<PersonTileRow>().SelectMany(row => row.Tiles), t => t.AssetId == notHer.AssetId);
                Assert.Equal("Готово: Pearl больше не предложит это лицо как «Аня».", people.Notice);

                // Cover: one of her faces.
                var choice = people.CoverFaces.Last();
                people.ChooseCoverCommand.Execute(choice);
                for (var wait = 0; wait < 50 && people.Person?.Cover?.FaceId != choice.FaceId; wait++)
                {
                    await Task.Delay(50);
                }

                Assert.Equal(choice.FaceId, people.Person!.Cover!.FaceId);

                // "Merge with…": Lisa's photos join Anna's card; Anna's name stays.
                PeoplePickRequest? asked = null;
                people.PickRequested += (_, request) => asked = request;
                people.MergePersonCommand.Execute(null);
                Assert.NotNull(asked);
                Assert.Equal("Объединить «Аня» с…", asked!.Title);
                Assert.DoesNotContain(asked.People, person => person.PersonId == anna);
                var before = people.Person.PhotoCount;
                await asked.Chosen(fixture.PersonId("Лиза"), null);
                Assert.Equal("Аня", people.PersonName);
                Assert.True(people.Person.PhotoCount > before);
                Assert.DoesNotContain(people.PeopleForChoice(), person => person.Name == "Лиза");

                // Name and birthday.
                await people.SaveNameAsync(anna, "Анна", new DateOnly(2021, 3, 15), alsoBirthDate: true);
                Assert.Equal("Анна", people.PersonName);
                Assert.Equal("15 марта 2021", people.BirthDateText);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });

    [Fact]
    public void Review_asks_one_face_at_a_time_then_as_a_grid_and_one_person_remembering_the_view()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync();
            var settings = await SettingsAsync();
            var (shell, _) = await ShellAsync(fixture.Paths, settings);
            try
            {
                await OpenPeopleAsync(shell);
                var people = shell.People;
                var total = people.ToReview;
                Assert.True(total > 20);
                people.ShowReviewCommand.Execute(null);
                for (var wait = 0; wait < 50 && !people.HasCurrentQuestion; wait++)
                {
                    await Task.Delay(50);
                }

                // The tab says what the page holds.
                total = people.ToReview;
                Assert.Equal(PearlText.Format(Strings.People_ReviewTab, total), people.ReviewTabText);

                // The first time: one by one.
                Assert.True(people.IsReview);
                Assert.True(people.IsOneByOne);
                var first = people.CurrentQuestion!;
                Assert.Equal($"Это {first.PersonName}?", people.QuestionText);
                Assert.Equal($"Да, это {first.PersonName}", people.YesText);
                for (var wait = 0; wait < 50 && people.LargeFace is null; wait++)
                {
                    await Task.Delay(50);
                }

                Assert.NotNull(people.LargeFace);
                Assert.NotNull(people.ContextPhoto);
                Assert.True(people.ContextBoxWidth > 0);

                // Yes; No; "This is…" a new person.
                people.YesCommand.Execute(null);
                await Task.Delay(300);
                Assert.NotEqual(first.QuestionId, people.CurrentQuestion!.QuestionId);
                Assert.Equal(total - 1, people.ToReview);
                people.NoCommand.Execute(null);
                await Task.Delay(300);
                Assert.Equal(total - 2, people.ToReview);
                PeoplePickRequest? asked = null;
                people.PickRequested += (_, request) => asked = request;
                people.ItsCommand.Execute(null);
                Assert.True(asked!.AllowNew);
                await asked.Chosen(null, "Гость");
                Assert.Equal(total - 3, people.ToReview);
                Assert.Contains(people.PeopleForChoice(), person => person.Name == "Гость");

                // A face gone meanwhile (a rescan, a removed photo): said plainly, the page goes on.
                var gone = people.CurrentQuestion!;
                await SqlAsync(fixture.Paths, $"DELETE FROM faces WHERE id = '{gone.Face!.FaceId}';");
                people.YesCommand.Execute(null);
                for (var wait = 0; wait < 40 && people.Notice.Length == 0; wait++)
                {
                    await Task.Delay(50);
                }

                Assert.Equal(Strings.People_FaceGone, people.Notice);

                // The grid: one person's faces, ticked; untick one, confirm: ticked yes, unticked no. Remembered.
                people.SetReviewTabCommand.Execute("Grid");
                Assert.True(people.IsGrid);
                Assert.InRange(people.GridFaces.Count, 1, PeoplePageViewModel.GridSize);
                Assert.All(people.GridFaces, face => Assert.Equal(people.GridFaces[0].Question.PersonId, face.Question.PersonId));
                var grid = people.GridFaces.Count;
                people.MoveGrid(+1);
                people.ToggleGridCurrent();
                Assert.Equal($"Отмечено {grid - 1} из {grid}", people.GridTickedText);
                var left = people.ToReview;
                people.ConfirmGridCommand.Execute(null);
                for (var wait = 0; wait < 60 && people.ToReview > left - grid; wait++)
                {
                    await Task.Delay(50);
                }

                Assert.Equal(left - grid, people.ToReview);
                await Task.Delay(300);
                Assert.Equal(PeopleReviewView.Grid, (await new AppSettingsService(settings).LoadAsync()).PeopleReviewView);

                // "Is this one person?": different people, never asked again.
                people.SetReviewTabCommand.Execute("SamePerson");
                var pair = Assert.Single(people.SamePeople);
                people.DifferentPairCommand.Execute(pair);
                for (var wait = 0; wait < 40 && people.SamePeople.Count > 0; wait++)
                {
                    await Task.Delay(50);
                }

                Assert.Empty(people.SamePeople);
                await people.LoadReviewAsync();
                Assert.Empty(people.SamePeople);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });

    [Fact]
    public void Rebuild_says_what_moved_and_is_offered_after_100_answers_and_rescan_asks_first()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync();
            var settings = await SettingsAsync();
            var (shell, coordinator) = await ShellAsync(fixture.Paths, settings);
            try
            {
                await OpenPeopleAsync(shell);
                var people = shell.People;
                Assert.False(people.IsRebuildSuggested);

                // D60: after 100 answers, a quiet line on the page.
                await SqlAsync(fixture.Paths, "UPDATE people_settings SET answers_since_rebuild = 100 WHERE id = 1;");
                await people.RefreshAsync();
                Assert.True(people.IsRebuildSuggested);
                Assert.Equal("Вы ответили на 100 вопросов. Пересобрать людей с учётом ответов?", people.RebuildSuggestionText);

                // "Rebuild people with your answers": one line of result; names stay.
                coordinator.PausePeopleSearch();
                await people.RebuildAsync();
                Assert.False(people.IsRebuilding);
                Assert.False(people.IsRebuildSuggested);
                Assert.StartsWith("Готово. Перенесено: ", people.RebuildResult, StringComparison.Ordinal);
                Assert.Contains("к проверке осталось", people.RebuildResult, StringComparison.Ordinal);
                Assert.Contains(people.PeopleForChoice(), person => person.Name == "Аня");

                // "Rescan faces": asked first, with how long it takes.
                PeopleConfirmRequest? asked = null;
                people.ConfirmRequested += (_, request) => asked = request;
                people.RescanCommand.Execute(null);
                Assert.NotNull(asked);
                Assert.Equal("Пересканировать лица?", asked!.Title);
                Assert.Contains("примерно", asked.Text, StringComparison.Ordinal);
                await asked.Confirmed();
                var status = await coordinator.GetPeopleStatusAsync(fixture.Paths);
                Assert.Equal(0, status.PhotosChecked);
                Assert.Contains(people.PeopleForChoice(), person => person.Name == "Аня");
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });
}
