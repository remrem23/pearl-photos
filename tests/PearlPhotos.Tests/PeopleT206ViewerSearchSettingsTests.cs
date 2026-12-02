using System.Diagnostics;
using System.IO;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// T206 (mock T194 §7–9): the faces in the viewer (frames with names, "This is…", "Not them", a face gone meanwhile), the
/// names in the search (suggestions, "All together / Any of them", the People filter), Settings → People (battery, erasing
/// with the honest word about earlier backups), and how long People takes on a big library (opt-in).
/// </summary>
[Collection("Pearl language")]
public sealed class PeopleT206ViewerSearchSettingsTests(ITestOutputHelper output)
{
    private sealed class RecordingViewers : IViewerWindowService
    {
        public List<ViewerViewModel> Shown { get; } = [];

        public void ShowViewer(ViewerViewModel viewModel) => Shown.Add(viewModel);
    }

    private sealed class Confirmations : IUserConfirmationService
    {
        public bool Answer { get; set; } = true;

        public List<(string Title, string Text, string Verb, ConfirmationKind Kind)> Asked { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            Asked.Add((title, TestConfirmation.Text(message, lines), confirmText, kind));
            return Answer;
        }
    }

    private static async Task<string> SettingsAsync()
    {
        var file = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await new AppSettingsService(file).SaveAsync(new AppSettings { OnboardingCompleted = true, UpdateCheckConsent = false });
        return file;
    }

    private static async Task<(LibraryShellViewModel Shell, DesktopLibraryCoordinator Coordinator)> ShellAsync(
        LibraryPaths paths, string settings, IViewerWindowService? viewers = null, IUserConfirmationService? confirmations = null)
    {
        var coordinator = new DesktopLibraryCoordinator();
        // The first look holds (no face model runs in the tests).
        coordinator.PausePeopleSearch();
        var shell = new LibraryShellViewModel(coordinator: coordinator, appSettingsService: new AppSettingsService(settings), viewerWindowService: viewers, confirmationService: confirmations);
        await shell.StartAsync(null);
        await shell.OpenLibraryAsync(paths.Root);
        return (shell, coordinator);
    }

    private static async Task Until(Func<bool> condition, int tries = 100)
    {
        for (var attempt = 0; attempt < tries && !condition(); attempt++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }

    private static void RunUi(Func<Task> test, UiLanguage language = UiLanguage.Russian, int minutes = 3) => WalkthroughUiTests.RunUi(async () =>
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
    }, TimeSpan.FromMinutes(minutes));

    [Fact]
    public void The_viewer_frames_faces_with_names_and_a_click_corrects_who_it_is()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync();
            var settings = await SettingsAsync();
            var viewers = new RecordingViewers();
            var (shell, coordinator) = await ShellAsync(fixture.Paths, settings, viewers);
            try
            {
                var anna = fixture.PersonId("Аня");
                var peter = fixture.PersonId("Петя");
                var hers = await coordinator.GetPhotosWithPeopleAsync(fixture.Paths, [anna], PeopleMatch.All);
                // The photo's file itself (the fixture writes only thumbnails): its drawn thumbnail.
                PeopleFixture.WriteOriginal(fixture.Paths, hers[0]);
                await ((IPeopleHost)shell).OpenPeoplePhotoAsync(hers[0], hers);
                var viewer = Assert.Single(viewers.Shown);
                await Until(() => viewer.HasFaces);
                Assert.True(viewer.CanShowFaces);
                // T208: Mark a face is offered (People on, a photo upright).
                Assert.True(viewer.IsMarkFaceAvailable);
                Assert.Contains("Аня", viewer.PeopleOnPhotoText, StringComparison.Ordinal);
                var face = viewer.Faces.First(candidate => candidate.Face.PersonId == anna);
                Assert.Equal("Аня", face.Label);
                Assert.InRange(face.Width, 0.05, 1);

                // "This is…" Peter: the frame says so at once, and People hears of it.
                var changed = 0;
                viewer.PeopleChanged += (_, _) => changed++;
                Assert.Null(await viewer.CorrectFaceAsync(face, peter, null, notThem: false));
                var moved = viewer.Faces.First(candidate => candidate.Face.FaceId == face.Face.FaceId);
                Assert.Equal("Петя", moved.Label);
                Assert.Equal(1, changed);

                // "This is not Peter": a lasting no; the face is left without him.
                Assert.Null(await viewer.CorrectFaceAsync(moved, null, null, notThem: true));
                Assert.NotEqual(peter, viewer.Faces.First(candidate => candidate.Face.FaceId == face.Face.FaceId).Face.PersonId);

                // A face gone meanwhile (the photo looked at again): said plainly, not as an error.
                var other = viewer.Faces.First(candidate => candidate.Face.FaceId != face.Face.FaceId || viewer.Faces.Count == 1);
                await using (var connection = new SqliteConnection($"Data Source={fixture.Paths.DatabaseFile};Pooling=False"))
                {
                    await connection.OpenAsync();
                    await using var command = connection.CreateCommand();
                    command.CommandText = "DELETE FROM people_questions WHERE face_id = $id; DELETE FROM faces WHERE id = $id;";
                    command.Parameters.AddWithValue("$id", other.Face.FaceId);
                    await command.ExecuteNonQueryAsync();
                }

                Assert.Equal(Strings.People_FaceGoneViewer, await viewer.CorrectFaceAsync(other, anna, null, notThem: false));
                Assert.DoesNotContain(viewer.Faces, candidate => candidate.Face.FaceId == other.Face.FaceId);

                var window = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "ViewerWindow.xaml"));
                Assert.Contains("x:Name=\"FaceFrames\"", window, StringComparison.Ordinal);
                Assert.Contains("x:Name=\"ViewerMarkFace\"", window, StringComparison.Ordinal);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });

    [Fact]
    public void Names_in_the_search_are_suggested_and_show_their_photos_all_together_or_any()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync();
            var settings = await SettingsAsync();
            var (shell, coordinator) = await ShellAsync(fixture.Paths, settings);
            try
            {
                // The main window opens with the suggestions popup and the People chip (a two-way binding to the search box's
                // focus once stopped it from opening at all).
                var window = BackupsPicturesT114Tests.Show(shell, 1280, 720);
                window.Close();
                await Until(() => shell.HasPeopleToFilter);
                // The hidden person is not offered; people without a name neither.
                Assert.DoesNotContain(shell.PeopleFilterChoices, choice => choice.Person.PersonId == fixture.People.First(person => person.Hidden).Id);
                Assert.All(shell.PeopleFilterChoices, choice => Assert.False(string.IsNullOrEmpty(choice.Person.Name)));

                var (named, rest) = shell.ParseSearch("аня море");
                Assert.Equal("Аня", Assert.Single(named).Name);
                Assert.Equal("море", rest);

                shell.NavigateCommand.Execute(LibraryShellViewModel.AllPhotosNavigation);
                await shell.WaitForFiltersAppliedAsync();
                var anna = fixture.PersonId("Аня");
                var peter = fixture.PersonId("Петя");
                var his = await coordinator.GetPhotosWithPeopleAsync(fixture.Paths, [peter], PeopleMatch.All);
                var together = await coordinator.GetPhotosWithPeopleAsync(fixture.Paths, [anna, peter], PeopleMatch.All);
                var either = await coordinator.GetPhotosWithPeopleAsync(fixture.Paths, [anna, peter], PeopleMatch.Any);

                // Typing "Пе": Peter is suggested; Tab takes him, and the grid shows his photos.
                shell.SearchText = "Пе";
                var suggestion = Assert.Single(shell.SearchSuggestions, choice => choice.Person.PersonId == peter);
                Assert.True(shell.HasSearchSuggestions);
                shell.AcceptSuggestion(suggestion);
                Assert.Equal("Петя ", shell.SearchText);
                Assert.False(shell.HasSearchSuggestions);
                await shell.WaitForFiltersAppliedAsync();
                Assert.True(shell.IsPeopleSearchActive);
                Assert.False(shell.HasPeopleMatchChoice);
                Assert.Equal(his.Count, shell.PhotoTimelineTotalCount);
                Assert.StartsWith("Петя: ", shell.PeopleSearchTitle, StringComparison.Ordinal);

                // Two names: all together by default; "Any of them" widens.
                shell.SearchText = "Петя аня";
                await shell.ApplyFiltersAsync();
                await shell.WaitForFiltersAppliedAsync();
                Assert.True(shell.HasPeopleMatchChoice);
                Assert.True(shell.IsPeopleMatchAll);
                Assert.Equal(together.Count, shell.PhotoTimelineTotalCount);
                Assert.Equal($"Все вместе · {together.Count}", shell.PeopleMatchAllText);
                Assert.Contains("где они все вместе", shell.PeopleSearchTitle, StringComparison.Ordinal);
                shell.SetPeopleMatchCommand.Execute("Any");
                await shell.WaitForFiltersAppliedAsync();
                Assert.True(shell.IsPeopleMatchAny);
                Assert.Equal(either.Count, shell.PhotoTimelineTotalCount);
                Assert.True(either.Count > together.Count);

                // The People filter in All photos does the same without typing.
                shell.SearchText = "";
                await shell.ApplyFiltersAsync();
                await shell.WaitForFiltersAppliedAsync();
                Assert.False(shell.IsPeopleSearchActive);
                shell.PeopleFilterChoices.First(choice => choice.Person.PersonId == peter).IsChosen = true;
                await shell.WaitForFiltersAppliedAsync();
                Assert.True(shell.HasPeopleFilterChosen);
                Assert.Equal("Люди: Петя", shell.PeopleFilterChipText);
                Assert.Equal(his.Count, shell.PhotoTimelineTotalCount);
                shell.ClearPeopleFilterCommand.Execute(null);
                await shell.WaitForFiltersAppliedAsync();
                Assert.False(shell.IsPeopleSearchActive);
                Assert.Equal(fixture.Photos.Count, shell.PhotoTimelineTotalCount);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });

    [Fact]
    public void Settings_People_waits_on_battery_and_erases_saying_earlier_backups_keep_names()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync();
            var settings = await SettingsAsync();
            var confirmations = new Confirmations();
            var (shell, coordinator) = await ShellAsync(fixture.Paths, settings, confirmations: confirmations);
            try
            {
                // The off page's hint names this very section and button.
                Assert.Contains(Strings.Nav_SettingsPeople, Strings.People_OffSettingsHint, StringComparison.Ordinal);
                Assert.Contains(Strings.PeopleSettings_EraseTitle, Strings.People_OffSettingsHint, StringComparison.Ordinal);

                shell.NavigateCommand.Execute(LibraryShellViewModel.SettingsPage);
                shell.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsPeopleSection);
                await shell.SettingsPeopleLoad;
                Assert.True(shell.IsSettingsPeopleSection);
                Assert.Equal("Люди", shell.SettingsSectionTitle);
                Assert.True(shell.IsSettingsPeopleOn);
                Assert.StartsWith("Включено: ", shell.SettingsPeopleStatusText, StringComparison.Ordinal);
                Assert.Contains("человек", shell.SettingsPeopleStatusText, StringComparison.Ordinal);
                Assert.True(shell.ErasePeopleCommand.CanExecute(null));
                Assert.False(shell.EnablePeopleFromSettingsCommand.CanExecute(null));

                // On battery: on by default; turned off, it is saved and the engine follows.
                Assert.True(shell.SettingsPeoplePauseOnBattery);
                shell.SettingsPeoplePauseOnBattery = false;
                await shell.SettingsSave;
                Assert.False((await new AppSettingsService(settings).LoadAsync()).PeoplePauseOnBattery);
                Assert.False(coordinator.People.PauseOnBattery);
                coordinator.PausePeopleSearch();

                // Erase, cancelled: nothing changes.
                confirmations.Answer = false;
                await ((AsyncRelayCommand)shell.ErasePeopleCommand).ExecuteAsync();
                var asked = Assert.Single(confirmations.Asked);
                Assert.Equal(ConfirmationKind.Destructive, asked.Kind);
                Assert.Equal("Выключить «Люди» и стереть данные о лицах?", asked.Title);
                Assert.Contains("Копии каталога, сделанные раньше, ещё хранят имена людей", asked.Text, StringComparison.Ordinal);
                Assert.Contains("Снимки и видео остаются как есть", asked.Text, StringComparison.Ordinal);
                Assert.True((await coordinator.GetPeopleStatusAsync(fixture.Paths)).IsEnabled);

                // Erase: People is off, the names leave the search; the photos stay.
                confirmations.Answer = true;
                await ((AsyncRelayCommand)shell.ErasePeopleCommand).ExecuteAsync();
                Assert.True(shell.IsSettingsPeopleOff);
                Assert.Equal(Strings.PeopleSettings_Off, shell.SettingsPeopleStatusText);
                Assert.StartsWith("Раздел «Люди» выключен. Стёрто: ", shell.SettingsPeopleNotice, StringComparison.Ordinal);
                var status = await coordinator.GetPeopleStatusAsync(fixture.Paths);
                Assert.False(status.IsEnabled);
                Assert.Equal(0, status.Faces);
                Assert.False(shell.HasPeopleToFilter);

                // On again from here.
                Assert.True(shell.EnablePeopleFromSettingsCommand.CanExecute(null));
                await ((AsyncRelayCommand)shell.EnablePeopleFromSettingsCommand).ExecuteAsync();
                Assert.True(shell.IsSettingsPeopleOn);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });

    /// <summary>
    /// Opt-in (PEARL_T206_SCALE=1): 100k photos, 150k faces, 3,000 people. How long People's list, a person, Review and a
    /// two-name search take. Prints the times; fails only past generous limits.
    /// </summary>
    [Fact]
    public void People_stays_quick_on_100k_photos_150k_faces_and_thousands_of_people()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T206_SCALE") != "1")
        {
            return;
        }

        RunUi(async () =>
        {
            var clock = Stopwatch.StartNew();
            var fixture = await PeopleFixture.CreateLargeAsync();
            output.WriteLine($"fixture written: {clock.ElapsedMilliseconds} ms");
            var settings = await SettingsAsync();
            var (shell, coordinator) = await ShellAsync(fixture.Paths, settings);
            try
            {
                var times = new List<(string What, long Ms)>();
                async Task<T> Time<T>(string what, Func<Task<T>> run)
                {
                    var watch = Stopwatch.StartNew();
                    var result = await run();
                    times.Add((what, watch.ElapsedMilliseconds));
                    output.WriteLine($"{what}: {watch.ElapsedMilliseconds} ms");
                    return result;
                }

                await Time("engine: status", () => coordinator.GetPeopleStatusAsync(fixture.Paths));
                var list = await Time("engine: list of people", () => coordinator.ListPeopleAsync(fixture.Paths));
                await Time("page People opened (list built)", async () =>
                {
                    shell.NavigateCommand.Execute(LibraryShellViewModel.PeoplePage);
                    await shell.PeoplePageLoad;
                    return 0;
                });
                var people = shell.People;
                output.WriteLine($"rows: {people.Rows.Count}, people: {list.Favorites.Count + list.Named.Count + list.Unnamed.Count}");
                await Time("page People opened again", async () =>
                {
                    await people.RefreshAsync();
                    return 0;
                });
                var biggest = list.Favorites[0];
                await Time($"person page ({biggest.PhotoCount} photos)", async () =>
                {
                    await people.OpenPersonAsync(biggest.PersonId);
                    return 0;
                });
                await Time("Review opened (questions read, first face cut out)", async () =>
                {
                    people.ShowReviewCommand.Execute(null);
                    await people.LoadReviewAsync();
                    for (var wait = 0; wait < 400 && people.LargeFace is null; wait++)
                    {
                        await Task.Delay(10);
                    }

                    Assert.NotNull(people.LargeFace);
                    return 0;
                });
                output.WriteLine($"to review: {people.ToReview}");
                await Time("Review, grid of 20", async () =>
                {
                    people.SetReviewTabCommand.Execute("Grid");
                    await Task.Yield();
                    return people.GridFaces.Count;
                });
                await Time("search: two names, all together", () => coordinator.GetPhotosWithPeopleAsync(fixture.Paths, [list.Favorites[0].PersonId, list.Favorites[1].PersonId], PeopleMatch.All));
                await Time("search: two names, any", () => coordinator.GetPhotosWithPeopleAsync(fixture.Paths, [list.Favorites[0].PersonId, list.Favorites[1].PersonId], PeopleMatch.Any));
                Assert.All(times, time => Assert.True(time.Ms < 15_000, $"{time.What}: {time.Ms} ms"));
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        }, minutes: 20);
    }
}
