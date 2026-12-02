using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T172 (the owner, Beta 8): "Remove" on a folder in Settings → Library showed nothing until the folder simply went. Now
/// the row says "Removing from the library… N photos" with a bar from the confirmation to the end, its buttons rest, the
/// background panel has the line, the end says how many left and that the files stay; a failure says nothing changed.
/// The removal tells its progress by its steps (the backup, the one transaction's deletes, the preview files).
/// Pictures: PEARL_T172_SHOTS.
/// </summary>
[Collection("Pearl language")]
public sealed class FolderRemovalProgressT172Tests
{
    /// <summary>Collects the reports as they come (no synchronization context: in the order they are told).</summary>
    private sealed class Reports : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value)
        {
            lock (Values)
            {
                Values.Add(value);
            }
        }
    }

    [Fact]
    public async Task The_removal_tells_its_progress_by_its_steps_from_0_to_1()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 5; index++)
            {
                TestImageFactory.CreatePng(Path.Combine(root, $"photo-{index}.png"), 20 + index, 20);
            }
        });
        var reports = new Reports();
        await new DesktopLibraryCoordinator().RemoveLibraryFolderAsync(fixture.Paths, fixture.Folder.Id, CancellationToken.None, reports);

        var values = reports.Values;
        Assert.Equal(0, values[0]);
        Assert.Equal(1, values[^1]);
        // The backup, each delete of the transaction, the previews: more than a start and an end, never going back.
        Assert.True(values.Count >= AssetRecordRemoval.Statements.Length + 2, $"{values.Count} reports");
        Assert.All(values.Zip(values.Skip(1)), pair => Assert.True(pair.Second >= pair.First, $"{pair.First} then {pair.Second}"));
        Assert.Contains(values, value => value is > 0.15 and < 0.85);
        Assert.Empty((await new DesktopLibraryCoordinator().GetLibraryFoldersAsync(fixture.Paths, includeInactive: false)).Where(folder => folder.Id == fixture.Folder.Id));
    }

    private static async Task<(BackupsScreenT114Tests.Screen Screen, LibraryFolderRowViewModel Row)> OpenAsync()
    {
        var screen = await BackupsScreenT114Tests.Screen.CreateAsync();
        var viewModel = screen.ViewModel;
        viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
        await viewModel.SettingsPageLoad;
        return (screen, viewModel.LibraryFolders.Single(row => !row.IsPearlOriginals));
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (var wait = 0; wait < 200 && !done(); wait++)
        {
            await Task.Delay(25);
        }

        Assert.True(done(), what);
    }

    [Fact]
    public void While_removing_the_row_and_the_panel_say_so_its_buttons_rest_and_the_end_says_how_many_left()
        => WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                var (screen, row) = await OpenAsync();
                await using var _ = screen;
                var viewModel = screen.ViewModel;
                var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                viewModel.FolderRemovalHold = () => hold.Task;

                viewModel.RemoveFolderCommand.Execute(row);
                await Until(() => viewModel.IsRemovingFolder && row.IsRemoving, "the removal began");

                // The row: what goes on, with the folder's photos (known before: the question's count), a bar; its
                // buttons rest, and Remove cannot be pressed again.
                Assert.Equal("Убираю из медиатеки… 2 снимка", row.RemovingText);
                Assert.True(row.IsRemovalIndeterminate);
                Assert.False(row.IsIdle);
                Assert.False(viewModel.RemoveFolderCommand.CanExecute(row));
                // The background panel says it too.
                var line = Assert.Single(viewModel.BackgroundActivities.Snapshot(), activity => activity.Kind == BackgroundActivityFeed.Kinds.FolderRemoval);
                Assert.Equal($"Убираю папку «{row.SettingsName}» из медиатеки: 2 снимка", line.Title);

                hold.SetResult();
                await viewModel.SettingsWork;

                // The end: how many left, the files stay; the row and the panel's line are gone.
                Assert.Equal($"Папка «{row.SettingsName}» убрана из медиатеки: 2 снимка. Файлы на диске не тронуты.", viewModel.NoticeText);
                Assert.False(viewModel.IsRemovingFolder);
                Assert.DoesNotContain(viewModel.LibraryFolders, candidate => candidate.Id == row.Id);
                Assert.DoesNotContain(viewModel.BackgroundActivities.Snapshot(), activity => activity.Kind == BackgroundActivityFeed.Kinds.FolderRemoval);
                Assert.Equal(2, Directory.EnumerateFiles(screen.SourceRoot).Count());
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });

    /// <summary>T172's pictures (RU, light, 1920 x 1080): Settings → Library while a folder is removed, and after.</summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void Pictures_of_a_folder_being_removed_and_removed()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T172_SHOTS") is not { Length: > 0 } folder)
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
                // A library with one folder of 24 photos, named as a person would.
                var temp = TestLibraryFactory.CreateTempLibraryPath();
                var library = Path.Combine(temp, "Library");
                var photos = Directory.CreateDirectory(Path.Combine(temp, "Отпуск в Карелии")).FullName;
                for (var index = 0; index < 24; index++)
                {
                    TestImageFactory.CreatePng(Path.Combine(photos, $"IMG_{2100 + index}.png"), 30 + index, 20);
                }

                var coordinator = new DesktopLibraryCoordinator();
                var viewModel = new LibraryShellViewModel(
                    coordinator: coordinator,
                    confirmationService: new BackupsScreenT114Tests.RecordingConfirmations(),
                    appSettingsService: new AppSettingsService(settingsFile));
                await viewModel.OpenLibraryAsync(library);
                var paths = LibraryPaths.FromRoot(library);
                var added = await coordinator.AddOrReactivateLibraryFolderAsync(paths, photos, LibraryFolderKind.UserMedia, makeDefaultImportDestination: false);
                await new PearlPhotos.Import.LibraryRootReconciler().ReconcileAsync(paths, added.Id);
                var window = BackupsPicturesT114Tests.Show(viewModel, 1920, 1080);
                try
                {
                    async Task ShootAsync(string name)
                    {
                        await WalkthroughUiTests.SettleAsync();
                        await Task.Delay(400);
                        await WalkthroughUiTests.SettleAsync();
                        BackupsPicturesT114Tests.Save(window, Path.Combine(folder, $"{name}-ru-light-1920.png"), 0);
                    }

                    await viewModel.StartAsync(null);
                    viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                    await viewModel.SettingsPageLoad;
                    viewModel.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsLibrarySection);
                    var row = viewModel.LibraryFolders.Single(candidate => !candidate.IsPearlOriginals);
                    var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    viewModel.FolderRemovalHold = () => hold.Task;

                    viewModel.RemoveFolderCommand.Execute(row);
                    await Until(() => row.IsRemoving, "the removal began");
                    await ShootAsync("1-during");

                    hold.SetResult();
                    await viewModel.SettingsWork;
                    await ShootAsync("2-after");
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
        }, TimeSpan.FromMinutes(3));
    }

    [Fact]
    public void A_removal_that_fails_says_nothing_changed_and_the_row_works_again()
        => WalkthroughUiTests.RunUi(async () =>
        {
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                var (screen, row) = await OpenAsync();
                await using var _ = screen;
                var viewModel = screen.ViewModel;
                viewModel.FolderRemovalHold = () => Task.FromException(new IOException("The disk went away."));

                viewModel.RemoveFolderCommand.Execute(row);
                await viewModel.SettingsWork;

                Assert.Equal($"Не удалось убрать папку «{row.SettingsName}» из медиатеки. Ничего не изменилось: все её снимки на месте.", viewModel.NoticeText);
                Assert.False(viewModel.IsRemovingFolder);
                Assert.False(row.IsRemoving);
                Assert.True(row.IsIdle);
                Assert.DoesNotContain(viewModel.BackgroundActivities.Snapshot(), activity => activity.Kind == BackgroundActivityFeed.Kinds.FolderRemoval);
                Assert.Contains((await new DesktopLibraryCoordinator().GetLibraryFoldersAsync(screen.Paths, includeInactive: false)), folder => folder.Id == row.Id);
                Assert.Equal(2, (await new LibraryCountsQuery(screen.Paths).GetAsync()).ItemsInFeed);
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });
}
