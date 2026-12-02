using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

/// <summary>
/// T114, the screen (Settings → Backups, the owner's mock; D36, D37, D44): adding a place (an empty folder, a folder with
/// this library's copy, each refusal in words, the photos' own drive allowed with a warning), the places' states in
/// words, pause, forgetting a place, the copies of deleted originals and the previous versions removed only after asking,
/// Library health's line, the one reminder, what is copied (no previews), and T144.
/// </summary>
[Trait("Category", "Slow")]
public sealed class BackupsScreenT114Tests
{
    // Adding a place ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Adding_an_empty_folder_says_what_it_will_copy_and_starts_without_asking_again()
    {
        await using var screen = await Screen.CreateAsync();
        var place = screen.NewPlacePath();
        var dialog = await screen.OpenAddAsync(place);

        Assert.True(dialog.HasCheck);
        Assert.False(dialog.IsRefused);
        Assert.Equal("2 files, " + DesktopMetadataFormatter.FormatFileSize(screen.LibraryBytes), dialog.WillCopyText);
        // The test's places are on the photos' drive: said in the window, allowed anyway (no second question).
        Assert.True(dialog.IsSameDrive);
        Assert.False(dialog.IsOtherDrive);
        Assert.True(dialog.CanStart);
        await dialog.StartAsync();

        Assert.True(screen.Dialogs.Started);
        Assert.Empty(screen.Confirmations.Asked);
        var added = Assert.Single(screen.ViewModel.BackupPlaces);
        Assert.Equal(Path.GetFullPath(place), added.Path);
        Assert.StartsWith("The first copy on drive ", screen.ViewModel.BackupNotice, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(place, PhotoBackupService.MarkerFileName)));
    }

    [Fact]
    public async Task A_folder_with_this_librarys_copy_goes_on_from_it()
    {
        await using var screen = await Screen.CreateAsync();
        var place = screen.NewPlacePath();
        var service = new PhotoBackupService(screen.Paths);
        var destination = await service.AddDestinationAsync(place);
        await new PhotoBackupPass(service).RunAsync(destination);
        await service.RemoveDestinationAsync(destination.Id);

        var dialog = await screen.OpenAddAsync(place);
        Assert.True(dialog.IsThisLibrarysCopy);
        Assert.False(dialog.IsShortOfSpace);
        await dialog.StartAsync();
        Assert.Single(screen.ViewModel.BackupPlaces);
    }

    [Fact]
    public async Task Each_refusal_is_said_in_words_and_nothing_starts()
    {
        await using var screen = await Screen.CreateAsync();

        // Other files in it.
        var notEmpty = screen.NewPlacePath();
        Directory.CreateDirectory(notEmpty);
        File.WriteAllText(Path.Combine(notEmpty, "notes.txt"), "mine");
        await Refused(screen, notEmpty, Strings.Backup_PlaceNotEmpty);

        // Inside a photo folder of the library.
        await Refused(screen, Path.Combine(screen.SourceRoot, "copies"), Strings.Backup_PlaceInsideLibrary);

        // Another library's copy.
        var other = screen.NewPlacePath();
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, PhotoBackupService.MarkerFileName),
            """{ "app": "Pearl Photos", "library_id": "someone-else", "destination_id": "x", "previous_versions_name": "Previous versions", "created_at_utc": "2026-01-01T00:00:00+00:00", "about": "" }""");
        await Refused(screen, other, Strings.Backup_PlaceOtherLibrary);

        // Already a place.
        var taken = screen.NewPlacePath();
        await new PhotoBackupService(screen.Paths).AddDestinationAsync(taken);
        await Refused(screen, taken, Strings.Backup_PlaceAlreadyAdded);

        // A whole drive, not a folder.
        await Refused(screen, Path.GetPathRoot(screen.SourceRoot)!, Strings.Backup_PlaceNeedsFolder);

        Assert.Empty(screen.Confirmations.Asked);

        static async Task Refused(Screen screen, string path, string reason)
        {
            var dialog = await screen.OpenAddAsync(path);
            Assert.True(dialog.IsRefused, path);
            Assert.Equal(reason, dialog.RefusalText);
            Assert.False(dialog.CanStart);
            Assert.False(dialog.StartCommand.CanExecute(null));
            Assert.DoesNotContain("log", dialog.RefusalText, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Not_enough_space_is_said_before_copying_starts()
    {
        var dialog = new AddBackupPlaceViewModel(
            path => Task.FromResult(new PhotoBackupPlaceCheck(PhotoBackupPlaceKind.Empty, path, null, SharesDriveWithPhotos: false)),
            _ => (Free: 3L * 1024 * 1024 * 1024, Total: 100L * 1024 * 1024 * 1024),
            _ => Task.FromResult<string?>(null),
            () => null,
            new PhotoBackupAmount(48_189, 443L * 1024 * 1024 * 1024));
        dialog.Path = @"E:\Pearl copies";
        Assert.True(dialog.Checking.IsCompleted);
        Assert.True(dialog.IsOtherDrive);
        Assert.True(dialog.IsShortOfSpace);
        Assert.StartsWith("Not enough space: the first copy needs about 445", dialog.ShortOfSpaceText, StringComparison.Ordinal);
        Assert.True(dialog.CanStart);
    }

    // States, pause, forget --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Each_place_says_its_state_in_words()
    {
        await using var screen = await Screen.CreateAsync();
        var viewModel = screen.ViewModel;
        var now = DateTimeOffset.UtcNow;
        viewModel.ShowPhotoBackupStatusesForCapture(
        [
            Status("e", @"E:\Pearl Photos Backup", "E:", PhotoBackupState.AllCopied, lastFull: now),
            Status("nas", @"\\NAS\Photos", @"\\NAS\Photos", PhotoBackupState.Copying, toCopy: 48_189, done: 17_900, bytes: 443L << 30, bytesDone: 164L << 30),
            Status("f", @"Q:\Pearl Backup", "Seagate (Q:)", PhotoBackupState.Waiting, toCopy: 320, bytes: 2_100L << 20, waiting: 320, lastFull: now.AddDays(-3)),
            Status("l", @"E:\Second", "E:", PhotoBackupState.LowSpace, waiting: 12, free: 1L << 30),
            Status("x", @"E:\Third", "E:", PhotoBackupState.Error, error: "Access to the path 'E:\\Third\\a.jpg' is denied."),
            Status("o", @"E:\Off", "E:", PhotoBackupState.Paused, enabled: false)
        ]);
        var places = viewModel.BackupPlaces;
        Assert.Equal(["All copied", "Copying", "Drive not connected", "Low space", "Copying stopped", "Off"], places.Select(place => place.StateText));
        Assert.Equal(["Drive E:", "Network folder", "Drive “Seagate” (Q:)"], places.Take(3).Select(place => place.Name));
        Assert.StartsWith($"{N(17_900)} of {N(48_189)} files · {Size(164L << 30)} of {Size(443L << 30)}", places[1].DetailText, StringComparison.Ordinal);
        // No time left until the pace is measured.
        Assert.DoesNotContain("left", places[1].DetailText, StringComparison.Ordinal);
        Assert.StartsWith($"320 new files ({Size(2_100L << 20)}) are waiting. Connect the drive and they'll be copied automatically. Last full copy:", places[2].DetailText, StringComparison.Ordinal);
        Assert.Contains("Waiting: 12 files", places[3].DetailText, StringComparison.Ordinal);
        Assert.Equal("Copying stopped: Windows doesn't let Pearl write to this folder. Pearl will try again automatically.", places[4].DetailText);
        Assert.Equal("Turned off. The copies stay here; new files aren't copied here.", places[5].DetailText);

        // The hero: copies held in full (E: and Seagate), places in order (E: and NAS) of all, what waits.
        Assert.Equal("Your photos have 2 copies", viewModel.BackupsHeroTitle);
        Assert.Equal("2 of 6", viewModel.BackupsPlacesInOrderText);
        Assert.Equal("The copy on drive E: is complete. Copying on drive E: stopped. The reason is shown below, next to that backup location.", viewModel.BackupsHeroLine);
        Assert.Equal("332", viewModel.BackupsWaitingText);
        Assert.False(viewModel.IsBackupsHeroOk);

        // The pace: measured over 20 s, then "about … left".
        var copying = places[1];
        var start = DateTimeOffset.UtcNow;
        copying.Update(copying.Status with { BytesDone = 100L << 30 }, null, start);
        copying.Update(copying.Status with { BytesDone = 101L << 30 }, null, start.AddSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(30 * (443 - 101)), copying.Remaining);
        Assert.Contains("about 2 h 51 min left", copying.DetailText, StringComparison.Ordinal);

        // The tray: each place in a few words, the one that needs a look first.
        Assert.StartsWith("E: copying stopped · E: low space · Seagate: 320 files waiting · ", viewModel.PhotoBackupTrayText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pause_waits_and_resume_goes_on_from_the_place_itself()
    {
        await using var screen = await Screen.CreateAsync();
        var viewModel = screen.ViewModel;
        viewModel.ShowPhotoBackupStatusesForCapture([Status("nas", @"\\NAS\Photos", @"\\NAS\Photos", PhotoBackupState.Copying, toCopy: 10, done: 2, bytes: 100, bytesDone: 20)]);
        var place = viewModel.BackupPlaces.Single();
        Assert.True(place.CanPause);
        Assert.False(place.CanResume);

        place.PauseCommand.Execute(null);
        Assert.True(viewModel.IsBackgroundWorkPaused);
        Assert.Equal("Paused", place.StateText);
        Assert.True(place.CanResume);
        Assert.Equal("Copying is paused: new photos are waiting.", viewModel.BackupsHeroLine);
        Assert.Equal(@"\\NAS\Photos: paused", viewModel.PhotoBackupTrayText);

        place.ResumeCommand.Execute(null);
        Assert.False(viewModel.IsBackgroundWorkPaused);
        Assert.Equal("Copying", place.StateText);
    }

    [Fact]
    public async Task Forgetting_a_place_asks_first_and_keeps_the_folder_and_its_copies()
    {
        await using var screen = await Screen.CreateAsync();
        var place = screen.NewPlacePath();
        await (await screen.OpenAddAsync(place)).StartAsync();
        var row = screen.ViewModel.BackupPlaces.Single();

        screen.Confirmations.Answer = false;
        Assert.False(await screen.ViewModel.ForgetBackupPlaceAsync(row));
        var asked = Assert.Single(screen.Confirmations.Asked);
        Assert.StartsWith("Forget the backup location Drive ", asked.Title, StringComparison.Ordinal);
        Assert.EndsWith("The folder and all the copies in it are kept.", asked.Message, StringComparison.Ordinal);
        Assert.Single(screen.ViewModel.BackupPlaces);

        screen.Confirmations.Answer = true;
        Assert.True(await screen.ViewModel.ForgetBackupPlaceAsync(row));
        Assert.Empty(screen.ViewModel.BackupPlaces);
        Assert.True(File.Exists(Path.Combine(place, PhotoBackupService.MarkerFileName)));
        Assert.True(screen.ViewModel.IsBackupsEmpty);
    }

    // Deleted in the original, previous versions -----------------------------------------------------------------------

    [Fact]
    public async Task Copies_of_deleted_originals_are_counted_listed_and_removed_only_after_asking()
    {
        await using var screen = await Screen.CreateAsync();
        var destination = await screen.AddAndCopyAsync();
        File.Delete(Path.Combine(screen.SourceRoot, "gone.png"));
        await screen.ReconcileAsync();
        await new PhotoBackupPass(new PhotoBackupService(screen.Paths)).RunAsync((await new PhotoBackupService(screen.Paths).GetDestinationAsync(destination.Id))!);
        await screen.ViewModel.RefreshBackupsScreenAsync();
        var viewModel = screen.ViewModel;
        Assert.Equal(1, viewModel.BackupDeletedCount);
        Assert.StartsWith("1 file · ", viewModel.BackupDeletedText, StringComparison.Ordinal);

        viewModel.ShowBackupDeletedCommand.Execute(null);
        await WaitUntilAsync(() => screen.Dialogs.List is not null);
        Assert.EndsWith("gone.png", Assert.Single(screen.Dialogs.List!.Rows).CopyPath, StringComparison.Ordinal);

        var copy = Path.Combine(destination.RootPath, Path.GetFileName(screen.SourceRoot), "gone.png");
        screen.Confirmations.Answer = false;
        await ((AsyncRelayCommand)viewModel.RemoveBackupDeletedCommand).ExecuteAsync();
        var asked = Assert.Single(screen.Confirmations.Asked);
        Assert.Equal(("Remove 1 copy?", ConfirmationKind.Destructive), (asked.Title, asked.Kind));
        Assert.Contains("the last ones and can't be recovered", asked.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(copy));

        screen.Confirmations.Answer = true;
        await ((AsyncRelayCommand)viewModel.RemoveBackupDeletedCommand).ExecuteAsync();
        Assert.False(File.Exists(copy));
        Assert.Equal(0, viewModel.BackupDeletedCount);
        Assert.Equal("1 copy removed.", viewModel.BackupNotice);
    }

    [Fact]
    public async Task Previous_versions_are_kept_and_cleared_only_after_asking_how_many_and_whether_they_come_back()
    {
        await using var screen = await Screen.CreateAsync();
        var destination = await screen.AddAndCopyAsync();
        // A changed photo: its older copy goes to Previous versions.
        var kept = Path.Combine(screen.SourceRoot, "kept.png");
        TestImageFactory.CreatePng(kept, 40, 40);
        File.SetLastWriteTimeUtc(kept, DateTime.UtcNow.AddMinutes(1));
        await screen.ReconcileAsync();
        await new PhotoBackupPass(new PhotoBackupService(screen.Paths)).RunAsync((await new PhotoBackupService(screen.Paths).GetDestinationAsync(destination.Id))!);
        await screen.ViewModel.RefreshBackupsScreenAsync();
        var viewModel = screen.ViewModel;
        Assert.Equal(1, viewModel.BackupPreviousCount);
        var aside = PhotoBackupReadings.PreviousVersionFiles(destination).Single();

        screen.Confirmations.Answer = false;
        await ((AsyncRelayCommand)viewModel.ClearPreviousVersionsCommand).ExecuteAsync();
        var asked = Assert.Single(screen.Confirmations.Asked);
        Assert.StartsWith("Clear 1 previous version (", asked.Title, StringComparison.Ordinal);
        Assert.Equal("They go to the Windows Recycle Bin, where you can restore them. The current copies are kept.", asked.Message);
        Assert.True(File.Exists(aside));

        screen.Confirmations.Answer = true;
        await ((AsyncRelayCommand)viewModel.ClearPreviousVersionsCommand).ExecuteAsync();
        Assert.Equal([aside], screen.RecycleBin.Moved);
        Assert.Equal(0, viewModel.BackupPreviousCount);
        Assert.Equal("1 previous version cleared.", viewModel.BackupNotice);
        // The current copy stays.
        Assert.True(File.Exists(Path.Combine(destination.RootPath, Path.GetFileName(screen.SourceRoot), "kept.png")));
    }

    // Library health, the reminder ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Library_health_says_when_there_is_no_copy_and_when_a_drive_has_been_away_a_week()
    {
        await using var screen = await Screen.CreateAsync();
        var viewModel = screen.ViewModel;
        await viewModel.RefreshBackupsScreenAsync();
        Assert.True(viewModel.IsBackupHealthRowVisible);
        Assert.Equal("No photo copies — add a backup location", viewModel.BackupHealthText);
        Assert.Equal("Add a location…", viewModel.BackupHealthButtonText);
        Assert.False(viewModel.IsLibraryHealthAlert);

        var lastFull = DateTimeOffset.UtcNow.AddDays(-3);
        viewModel.ShowPhotoBackupStatusesForCapture([Status("f", @"Q:\Pearl Backup", "Seagate (Q:)", PhotoBackupState.Waiting, toCopy: 320, waiting: 320, lastFull: lastFull)]);
        Assert.False(viewModel.IsBackupHealthRowVisible);
        viewModel.BackupClock = () => lastFull.AddDays(7).AddHours(1);
        viewModel.ShowPhotoBackupStatusesForCapture([Status("f", @"Q:\Pearl Backup", "Seagate (Q:)", PhotoBackupState.Waiting, toCopy: 320, waiting: 320, lastFull: lastFull)]);
        Assert.True(viewModel.IsBackupHealthRowVisible);
        Assert.True(viewModel.IsLibraryHealthAlert);
        Assert.Equal("Drive “Seagate” (Q:) not connected for 7 days — 320 files waiting", viewModel.BackupHealthText);

        viewModel.OpenBackupsSettingsCommand.Execute(null);
        Assert.Equal(LibraryShellViewModel.BackupsPage, viewModel.CurrentPage);
        Assert.True(viewModel.IsBackupsPage);
    }

    [Fact]
    public async Task The_reminder_shows_once_after_the_first_large_folder_and_never_with_a_place()
    {
        var settingsFile = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        await using (var screen = await Screen.CreateAsync(settingsFile))
        {
            var viewModel = screen.ViewModel;
            viewModel.NoteFolderAddedForBackupReminder(999);
            await viewModel.BackupReminderCheck;
            Assert.False(viewModel.IsBackupReminderVisible);

            viewModel.NoteFolderAddedForBackupReminder(1_000);
            await viewModel.BackupReminderCheck;
            Assert.True(viewModel.IsBackupReminderVisible);
            await viewModel.SettingsSave;
            viewModel.BackupReminderNotNowCommand.Execute(null);
            Assert.False(viewModel.IsBackupReminderVisible);

            viewModel.NoteFolderAddedForBackupReminder(5_000);
            await viewModel.BackupReminderCheck;
            Assert.False(viewModel.IsBackupReminderVisible);
        }

        // Remembered: another session doesn't show it again.
        Assert.True((await new AppSettingsService(settingsFile).LoadAsync()).BackupReminderShown);
        await using (var again = await Screen.CreateAsync(settingsFile))
        {
            again.ViewModel.NoteFolderAddedForBackupReminder(5_000);
            await again.ViewModel.BackupReminderCheck;
            Assert.False(again.ViewModel.IsBackupReminderVisible);
        }

        // With a place already set, it doesn't show; Set up opens Settings → Backups.
        await using (var withPlace = await Screen.CreateAsync())
        {
            await new PhotoBackupService(withPlace.Paths).AddDestinationAsync(withPlace.NewPlacePath());
            withPlace.ViewModel.NoteFolderAddedForBackupReminder(5_000);
            await withPlace.ViewModel.BackupReminderCheck;
            Assert.False(withPlace.ViewModel.IsBackupReminderVisible);
        }

        await using (var setUp = await Screen.CreateAsync())
        {
            setUp.ViewModel.NoteFolderAddedForBackupReminder(5_000);
            await setUp.ViewModel.BackupReminderCheck;
            setUp.ViewModel.BackupReminderSetUpCommand.Execute(null);
            Assert.False(setUp.ViewModel.IsBackupReminderVisible);
            Assert.True(setUp.ViewModel.IsBackupsPage);
        }
    }

    // What is copied (D44 4A), the line at the bottom left, T144 -----------------------------------------------------------

    [Fact]
    public async Task Only_photos_videos_and_the_catalog_are_copied_never_the_previews()
    {
        await using var screen = await Screen.CreateAsync();
        // Previews made for the library first: they must not reach the copy.
        Directory.CreateDirectory(screen.Paths.ThumbnailCache);
        File.WriteAllBytes(Path.Combine(screen.Paths.ThumbnailCache, "preview.webp"), [1, 2, 3]);
        var destination = await screen.AddAndCopyAsync();

        var top = Directory.EnumerateFileSystemEntries(destination.RootPath).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { Path.GetFileName(screen.SourceRoot), PhotoBackupService.MarkerFileName, PhotoBackupService.CatalogFolderName }.Order(StringComparer.Ordinal), top);
        var files = Directory.EnumerateFiles(destination.RootPath, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "gone.png", "kept.png", LibraryPaths.DatabaseFileName, PhotoBackupService.MarkerFileName }.Order(StringComparer.Ordinal), files);
    }

    [Fact]
    public void The_line_at_the_bottom_left_names_the_place_and_says_the_time_left()
    {
        var feed = new BackgroundActivityFeed(_ => { }, () => false);
        feed.Report(BackgroundActivityFeed.Kinds.Backups, 17_900, 48_189, title: "Backup to E:");
        var activity = feed.Snapshot().Single() with { Remaining = TimeSpan.FromHours(4) };
        Assert.Equal(" · 4 h left", BackupTrayText.SidebarLeft(activity));
        Assert.Equal("", BackupTrayText.SidebarLeft(activity with { IsPaused = true }));
        Assert.Equal("", BackupTrayText.SidebarLeft(activity with { Kind = BackgroundActivityFeed.Kinds.Previews }));
        Assert.Equal(" · 35 min left", BackupTrayText.SidebarLeft(activity with { Remaining = TimeSpan.FromMinutes(35) }));
    }

    [Fact]
    public async Task T144_the_top_import_buttons_hide_while_the_empty_librarys_big_buttons_show()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json")));
        try
        {
            await viewModel.OpenLibraryAsync(root);
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            Assert.True(viewModel.IsEmptyLibraryWelcomeVisible);
            Assert.False(viewModel.IsTopImportVisible);

            // Another page: the top button is the way in there.
            viewModel.NavigateToPage(LibraryShellViewModel.ImportIPhonePage);
            Assert.True(viewModel.IsTopImportVisible);

            // The first photo brings them back on Home too.
            var folder = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "Photos");
            Directory.CreateDirectory(folder);
            TestImageFactory.CreatePng(Path.Combine(folder, "first.png"), 20, 20);
            viewModel.ImportSourcePath = folder;
            await viewModel.AddFolderInPlaceAsync();
            await viewModel.RefreshAllAsync();
            viewModel.NavigateToPage(LibraryShellViewModel.HomeNavigation);
            Assert.False(viewModel.IsEmptyLibraryWelcomeVisible);
            Assert.True(viewModel.IsTopImportVisible);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
        }

        // In the window: the top bar's Import and Home's hero cards follow it; Report a problem has no such binding.
        var xaml = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        Assert.Matches(@"x:Name=""TopbarImportButton""[^>]*Visibility=""\{Binding IsTopImportVisible", xaml);
        Assert.Matches(@"x:Name=""LibraryHeroActionsHost""[^>]*Visibility=""\{Binding IsTopImportVisible", xaml);
        Assert.DoesNotMatch(@"x:Name=""ReportProblemButton""[^>]*IsTopImportVisible", xaml);
    }

    // Helpers ------------------------------------------------------------------------------------------------------------

    internal static PhotoBackupStatus Status(
        string id, string root, string? label, PhotoBackupState state,
        int toCopy = 0, int done = 0, long bytes = 0, long bytesDone = 0, int waiting = 0, int copied = 0, long? free = 1_200L << 30,
        string? error = null, bool enabled = true, DateTimeOffset? lastFull = null)
        => new(
            new PhotoBackupDestination(id, root, label, enabled, "Previous versions", DateTimeOffset.UtcNow.AddDays(-30), lastFull, error, null),
            state, toCopy, done, bytes, bytesDone, waiting, copied, 0, free, error, false);

    private static string N(long value) => PearlPhotos.Core.Localization.PearlFormat.Number(value);

    private static string Size(long bytes) => DesktopMetadataFormatter.FormatFileSize(bytes);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var wait = 0; wait < 200 && !condition(); wait++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "PearlPhotos.sln")))
        {
            current = current.Parent;
        }

        return current?.FullName ?? throw new InvalidOperationException("PearlPhotos.sln not found");
    }

    /// <summary>A library with a photo folder of two files, opened in a view model with its own settings.</summary>
    internal sealed class Screen : IAsyncDisposable
    {
        private readonly IndexedRootFixture fixture;
        private readonly List<string> places = [];

        private Screen(IndexedRootFixture fixture, LibraryShellViewModel viewModel, RecordingConfirmations confirmations)
        {
            this.fixture = fixture;
            ViewModel = viewModel;
            Confirmations = confirmations;
        }

        public LibraryShellViewModel ViewModel { get; }

        public RecordingConfirmations Confirmations { get; }

        public RecordingDialogs Dialogs { get; } = new();

        public RecordingRecycleBin RecycleBin { get; } = new();

        public LibraryPaths Paths => fixture.Paths;

        public string SourceRoot => fixture.SourceRoot;

        public long LibraryBytes => new DirectoryInfo(SourceRoot).EnumerateFiles().Sum(file => file.Length);

        public static async Task<Screen> CreateAsync(string? settingsFile = null)
        {
            var fixture = await IndexedRootFixture.CreateAsync(root =>
            {
                TestImageFactory.CreatePng(Path.Combine(root, "gone.png"), 20, 20);
                TestImageFactory.CreatePng(Path.Combine(root, "kept.png"), 21, 21);
            });
            var confirmations = new RecordingConfirmations();
            var viewModel = new LibraryShellViewModel(
                confirmationService: confirmations,
                appSettingsService: new AppSettingsService(settingsFile ?? Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json")),
                folderActionService: new NoFolderActions());
            var screen = new Screen(fixture, viewModel, confirmations);
            viewModel.BackupsDialogs = screen.Dialogs;
            viewModel.BackupsRecycleBin = screen.RecycleBin;
            await viewModel.OpenLibraryAsync(fixture.Paths.Root);
            return screen;
        }

        public string NewPlacePath()
        {
            var path = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "Pearl copies");
            places.Add(Path.GetDirectoryName(path)!);
            return path;
        }

        /// <summary>Add a place… with this folder typed in; the window's check done.</summary>
        public async Task<AddBackupPlaceViewModel> OpenAddAsync(string path)
        {
            Dialogs.Add = null;
            await ((AsyncRelayCommand)ViewModel.AddBackupPlaceCommand).ExecuteAsync();
            var dialog = Dialogs.Add ?? throw new InvalidOperationException("The add window did not open.");
            dialog.Path = path;
            await dialog.Checking;
            return dialog;
        }

        /// <summary>A place added and copied once (a pass, as the runner makes it).</summary>
        public async Task<PhotoBackupDestination> AddAndCopyAsync()
        {
            var dialog = await OpenAddAsync(NewPlacePath());
            await dialog.StartAsync();
            var service = new PhotoBackupService(Paths);
            var destination = (await service.ListDestinationsAsync()).Single();
            await new PhotoBackupPass(service).RunAsync(destination);
            await ViewModel.RefreshBackupsScreenAsync();
            return (await service.GetDestinationAsync(destination.Id))!;
        }

        public Task ReconcileAsync() => fixture.ReconcileAsync();

        public async ValueTask DisposeAsync()
        {
            await ViewModel.ShutdownAsync();
            await fixture.DisposeAsync();
            foreach (var place in places)
            {
                if (Directory.Exists(place))
                {
                    Directory.Delete(place, recursive: true);
                }
            }
        }
    }

    internal sealed class RecordingConfirmations : IUserConfirmationService
    {
        public bool Answer { get; set; } = true;

        public List<(string Title, string Message, string Button, ConfirmationKind Kind)> Asked { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            Asked.Add((title, message, confirmText, kind));
            return Answer;
        }
    }

    internal sealed class RecordingDialogs : IBackupsDialogService
    {
        public AddBackupPlaceViewModel? Add { get; set; }

        public BackupDeletedListViewModel? List { get; private set; }

        public bool Started { get; private set; }

        public void ShowAddPlace(AddBackupPlaceViewModel dialog)
        {
            Add = dialog;
            dialog.Started += (_, _) => Started = true;
        }

        public void ShowDeletedList(BackupDeletedListViewModel list) => List = list;
    }

    internal sealed class RecordingRecycleBin : IRecycleBin
    {
        public List<string> Moved { get; } = [];

        public RecycleBinAvailability Check(string path, long size) => RecycleBinAvailability.Available;

        public IReadOnlyList<RecycleOutcome> MoveToRecycleBin(IReadOnlyList<string> paths)
        {
            var outcomes = new List<RecycleOutcome>();
            foreach (var path in paths)
            {
                File.Delete(path);
                Moved.Add(path);
                outcomes.Add(new RecycleOutcome(path, RecycleStatus.Recycled, null));
            }

            return outcomes;
        }
    }

    private sealed class NoFolderActions : IFolderActionService
    {
        public void OpenFolder(string absoluteFolderPath)
        {
        }

        public void OpenDocument(string absoluteFilePath)
        {
        }

        public void CopyText(string text)
        {
        }
    }
}
