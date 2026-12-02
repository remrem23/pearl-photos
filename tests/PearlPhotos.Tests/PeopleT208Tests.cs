using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T208 (on T207's methods): "Mark a face" in the viewer (a frame drawn by hand, then who it is; what Pearl says for a
/// face it had found, one taken by its frame, a photo it cannot read; removing a marked face), and the tray's pause on
/// the People page and in Settings → People (it resumes there, not with People's own Resume).
/// </summary>
[Collection("Pearl language")]
public sealed class PeopleT208Tests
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

    private static async Task<(LibraryShellViewModel Shell, DesktopLibraryCoordinator Coordinator)> ShellAsync(LibraryPaths paths, string settings, IViewerWindowService? viewers = null)
    {
        var coordinator = new DesktopLibraryCoordinator();
        // The first look holds (no face search runs in the tests).
        coordinator.PausePeopleSearch();
        var shell = new LibraryShellViewModel(coordinator: coordinator, appSettingsService: new AppSettingsService(settings), viewerWindowService: viewers);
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

    private static void RunUi(Func<Task> test) => WalkthroughUiTests.RunUi(async () =>
    {
        try
        {
            PearlLanguage.Apply(UiLanguage.Russian);
            await test();
        }
        finally
        {
            PearlLanguage.Apply(UiLanguage.English);
            SqliteConnection.ClearAllPools();
        }
    }, TimeSpan.FromMinutes(3));

    [Fact]
    public void The_frame_drawn_is_kept_inside_the_photo_as_fractions()
    {
        var box = ViewerWindow.MarkedBox(new Point(300, 50), new Point(100, 250), new Size(400, 500));
        Assert.Equal(0.25, box.X, 6);
        Assert.Equal(0.1, box.Y, 6);
        Assert.Equal(0.5, box.Width, 6);
        Assert.Equal(0.4, box.Height, 6);
        // Dragged past the photo's edge: cut at the edge.
        var past = ViewerWindow.MarkedBox(new Point(-40, 450), new Point(120, 700), new Size(400, 500));
        Assert.Equal(0, past.X, 6);
        Assert.Equal(0.9, past.Y, 6);
        Assert.Equal(0.3, past.Width, 6);
        Assert.Equal(0.1, past.Height, 6);
    }

    [Fact]
    public void A_face_marked_by_hand_goes_to_the_person_chosen_and_Pearl_says_what_happened()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync();
            var settings = await SettingsAsync();
            var viewers = new RecordingViewers();
            var (shell, coordinator) = await ShellAsync(fixture.Paths, settings, viewers);
            try
            {
                var anna = fixture.PersonId("Аня");
                var hers = await coordinator.GetPhotosWithPeopleAsync(fixture.Paths, [anna], PeopleMatch.All);
                PeopleFixture.WriteOriginal(fixture.Paths, hers[0]);
                await ((IPeopleHost)shell).OpenPeoplePhotoAsync(hers[0], hers);
                var viewer = Assert.Single(viewers.Shown);
                await Until(() => viewer.HasFaces && viewer.IsMarkFaceAvailable);

                // Marking: the line says how; Esc stops it and the viewer stays.
                viewer.IsMarkingFace = true;
                Assert.True(viewer.IsMarkingFace);
                Assert.Equal(Strings.Viewer_MarkFaceHint, viewer.FaceLineText);
                var window = new ViewerWindow { DataContext = viewer };
                Assert.True(window.HandleKey(Key.Escape, ModifierKeys.None));
                Assert.False(viewer.IsMarkingFace);
                Assert.False(viewer.HasFaceLine);

                // A face Pearl did not find (the ground under the people), for a new person with a name.
                var before = viewer.Faces.Count;
                var changed = 0;
                viewer.PeopleChanged += (_, _) => changed++;
                await viewer.MarkFaceAsync(new FaceBox(0.03, 0.80, 0.14, 0.16), null, "Гость", null);
                Assert.Equal(before + 1, viewer.Faces.Count);
                var marked = Assert.Single(viewer.Faces, face => face.Face.IsManual);
                Assert.Equal("Гость", marked.Label);
                Assert.True(viewer.FaceNotice == "Лицо отмечено: Гость." || viewer.FaceNotice == "Лицо отмечено: Гость. " + Strings.Viewer_MarkFaceByFrame, viewer.FaceNotice);
                Assert.Equal(1, changed);
                Assert.Contains(await viewer.PeopleForChoiceAsync(), person => person.Name == "Гость");

                // A frame over a face Pearl had found: that face goes to the person chosen.
                var found = viewer.Faces.First(face => !face.Face.IsManual && face.Face.PersonId != anna);
                await viewer.MarkFaceAsync(found.Face.Box, anna, null, "Аня");
                Assert.Equal("Это лицо уже было найдено. Теперь это Аня.", viewer.FaceNotice);
                Assert.Equal(anna, viewer.Faces.First(face => face.Face.FaceId == found.Face.FaceId).Face.PersonId);

                // Without a name for now.
                await viewer.MarkFaceAsync(new FaceBox(0.80, 0.80, 0.14, 0.16), null, "", null);
                Assert.Contains(viewer.Faces, face => face.Face.IsManual && face.Face.PersonName is null);

                // Someone gone meanwhile (merged, erased): said plainly.
                await viewer.MarkFaceAsync(new FaceBox(0.45, 0.80, 0.1, 0.1), "no-such-person", null, "Кто-то");
                Assert.Equal(Strings.Viewer_MarkFacePersonGone, viewer.FaceNotice);

                // "Remove the marked face": only for a face marked by hand.
                var manual = viewer.Faces.Count(face => face.Face.IsManual);
                await viewer.RemoveMarkedFaceAsync(viewer.Faces.First(face => !face.Face.IsManual));
                Assert.Equal(manual, viewer.Faces.Count(face => face.Face.IsManual));
                await viewer.RemoveMarkedFaceAsync(viewer.Faces.First(face => face.Face.IsManual));
                Assert.Equal(manual - 1, viewer.Faces.Count(face => face.Face.IsManual));
                Assert.Equal(Strings.Viewer_MarkedFaceRemoved, viewer.FaceNotice);

                // A photo Pearl cannot read (its file is gone): nothing is marked, and the line says why.
                File.Delete(Path.Combine(fixture.Paths.Root, "Originals", hers[0] + ".jpg"));
                var count = viewer.Faces.Count;
                await viewer.MarkFaceAsync(new FaceBox(0.3, 0.6, 0.12, 0.12), anna, null, "Аня");
                Assert.Equal(Strings.Viewer_MarkFaceUnreadable, viewer.FaceNotice);
                Assert.Equal(count, viewer.Faces.Count);

                var xaml = File.ReadAllText(Path.Combine(WalkthroughUiTests.RepositoryRoot(), "src", "PearlPhotos.Desktop", "ViewerWindow.xaml"));
                Assert.Contains("x:Name=\"MarkFaceLayer\"", xaml, StringComparison.Ordinal);
                Assert.Contains("IsChecked=\"{Binding IsMarkingFace}\"", xaml, StringComparison.Ordinal);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });

    [Fact]
    public void Mark_a_face_is_offered_only_while_People_is_on()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync();
            var settings = await SettingsAsync();
            var viewers = new RecordingViewers();
            var (shell, coordinator) = await ShellAsync(fixture.Paths, settings, viewers);
            try
            {
                await coordinator.DisableAndErasePeopleAsync(fixture.Paths);
                PeopleFixture.WriteOriginal(fixture.Paths, fixture.Photos[0]);
                await ((IPeopleHost)shell).OpenPeoplePhotoAsync(fixture.Photos[0], [fixture.Photos[0]]);
                var viewer = Assert.Single(viewers.Shown);
                await Task.Delay(500);
                Assert.False(viewer.IsMarkFaceAvailable);
                viewer.IsMarkingFace = true;
                Assert.False(viewer.IsMarkingFace);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });

    [Fact]
    public void The_tray_pause_is_said_on_People_and_in_Settings_and_People_does_not_promise_to_resume_it()
        => RunUi(async () =>
        {
            var fixture = await PeopleFixture.CreateAsync(firstPassDone: false);
            var settings = await SettingsAsync();
            var (shell, coordinator) = await ShellAsync(fixture.Paths, settings);
            try
            {
                // The tray's pause first, then People's own pause lifted (its own pause would say "Paused" instead).
                shell.IsBackgroundWorkPaused = true;
                coordinator.ResumePeopleSearch();
                // The search goes on and at once waits for the tray (the engine says BackgroundPaused while it runs).
                _ = coordinator.StartPeopleSearchAsync(fixture.Paths);
                for (var wait = 0; wait < 100 && (await coordinator.GetPeopleStatusAsync(fixture.Paths)).State != PeopleScanState.BackgroundPaused; wait++)
                {
                    await Task.Delay(50);
                }

                Assert.Equal(PeopleScanState.BackgroundPaused, (await coordinator.GetPeopleStatusAsync(fixture.Paths)).State);

                shell.NavigateCommand.Execute(LibraryShellViewModel.PeoplePage);
                await shell.PeoplePageLoad;
                var people = shell.People;
                Assert.True(people.IsBackgroundPaused);
                Assert.Equal(Strings.People_StateBackgroundPaused, people.StateText);
                Assert.Contains("значка рядом с часами", people.StateText, StringComparison.Ordinal);
                // Neither Pause nor People's own Resume: the tray's pause is lifted in the tray.
                Assert.False(people.IsRunning);
                Assert.False(people.IsPaused);

                shell.NavigateCommand.Execute(LibraryShellViewModel.SettingsPage);
                shell.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsPeopleSection);
                await shell.SettingsPeopleLoad;
                Assert.True(shell.IsSettingsPeopleBackgroundPaused);

                // Lifted from the tray while Settings → People is open: the line goes at once.
                shell.IsBackgroundWorkPaused = false;
                await shell.SettingsPeopleLoad;
                Assert.False(shell.IsSettingsPeopleBackgroundPaused);
            }
            finally
            {
                await shell.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(fixture.Paths.Root);
            }
        });
}
