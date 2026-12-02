using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T114: the copies follow while Pearl runs. The runner copies when it starts and after news (a folder check found
/// files, an import ended), waits while background work is paused, catches up with a place that comes back; the view
/// model's actions for the screen ask where they must (the photos' own drive, removing the last copies); the words for
/// each state.
/// </summary>
[Trait("Category", "Slow")]
public sealed class PhotoBackupRunnerT114Tests
{
    [Fact]
    public async Task The_runner_copies_at_start_after_news_and_when_a_place_comes_back()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreatePng(Path.Combine(root, "one.png"), 20, 20);
            TestImageFactory.CreatePng(Path.Combine(root, "two.png"), 21, 21);
        });
        var place = TestLibraryFactory.CreateTempLibraryPath();
        var away = place + "-unplugged";
        try
        {
            var service = new PhotoBackupService(fixture.Paths);
            var destination = await service.AddDestinationAsync(place);
            var paused = true;
            await using var runner = new PhotoBackupRunner(service, () => paused);
            runner.Start();

            // Paused from the tray: nothing is copied.
            await Task.Delay(1500);
            var copies = Path.Combine(place, Path.GetFileName(fixture.SourceRoot));
            Assert.False(File.Exists(Path.Combine(copies, "one.png")) && File.Exists(Path.Combine(copies, "two.png")));
            paused = false;
            await WaitUntilAsync(() => State(runner, destination.Id) == PhotoBackupState.AllCopied);
            Assert.True(File.Exists(Path.Combine(copies, "two.png")));

            // A new file, seen by the folder check: the runner is told and copies it.
            TestImageFactory.CreatePng(Path.Combine(fixture.SourceRoot, "three.png"), 22, 22);
            await fixture.ReconcileAsync();
            runner.RequestPass();
            await WaitUntilAsync(() => File.Exists(Path.Combine(copies, "three.png")));

            // Unplugged: the new file waits; plugged in again, it is copied.
            await MoveAsync(place, away);
            TestImageFactory.CreatePng(Path.Combine(fixture.SourceRoot, "four.png"), 23, 23);
            await fixture.ReconcileAsync();
            runner.RequestPass();
            await WaitUntilAsync(() => State(runner, destination.Id) == PhotoBackupState.Waiting);
            Assert.Equal(1, runner.Statuses.Single().FilesWaiting);
            Assert.Equal("Backup: 1 file waiting — the drive is not connected", PhotoBackupText.Tray(runner.Statuses));
            await MoveAsync(away, place);
            runner.RequestPass();
            await WaitUntilAsync(() => File.Exists(Path.Combine(copies, "four.png")) && State(runner, destination.Id) == PhotoBackupState.AllCopied);
        }
        finally
        {
            foreach (var folder in new[] { place, away })
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
        }
    }

    [Fact]
    public async Task The_screens_actions_ask_about_the_photos_drive_and_before_removing_last_copies()
    {
        // Two files: a folder left empty reads as "not there" (empty is not deleted), not as a deletion.
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreatePng(Path.Combine(root, "gone.png"), 20, 20);
            TestImageFactory.CreatePng(Path.Combine(root, "kept.png"), 21, 21);
        });
        var place = TestLibraryFactory.CreateTempLibraryPath();
        var settings = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
        var confirm = new Answers();
        var viewModel = new LibraryShellViewModel(confirmationService: confirm, appSettingsService: new AppSettingsService(settings));
        try
        {
            await viewModel.OpenLibraryAsync(fixture.Paths.Root);

            // The test's place is on the photos' drive: asked first; "Choose another folder" adds nothing.
            confirm.Answer = false;
            Assert.Null(await viewModel.AddPhotoBackupPlaceAsync(place));
            Assert.Equal(("The copies would be on the photos' drive", "Copy here anyway", "Choose another folder"), (confirm.LastTitle, confirm.LastConfirm, confirm.LastCancel));
            Assert.False(viewModel.HasPhotoBackupPlaces);
            confirm.Answer = true;
            var destination = await viewModel.AddPhotoBackupPlaceAsync(place);
            Assert.NotNull(destination);
            Assert.True(viewModel.HasPhotoBackupPlaces);
            await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.AddPhotoBackupPlaceAsync(Path.Combine(fixture.SourceRoot, "inside")));

            // Copied, then the original deleted: its copy is listed and removed only after the question.
            var service = new PhotoBackupService(fixture.Paths);
            await new PhotoBackupPass(service).RunAsync(destination!);
            File.Delete(Path.Combine(fixture.SourceRoot, "gone.png"));
            await fixture.ReconcileAsync();
            await new PhotoBackupPass(service).RunAsync((await service.GetDestinationAsync(destination!.Id))!);
            var deleted = await viewModel.ListPhotoBackupDeletedAsync(destination.Id);
            var item = Assert.Single(deleted);
            confirm.Answer = false;
            Assert.Equal(0, await viewModel.RemovePhotoBackupDeletedAsync(destination.Id, deleted));
            Assert.Equal(("Remove 1 copy?", "Remove copies", ConfirmationKind.Destructive), (confirm.LastTitle, confirm.LastConfirm, confirm.LastKind));
            Assert.True(File.Exists(Path.Combine(place, item.CopyPath)));
            confirm.Answer = true;
            Assert.Equal(1, await viewModel.RemovePhotoBackupDeletedAsync(destination.Id, deleted));
            Assert.False(File.Exists(Path.Combine(place, item.CopyPath)));

            // Turned off, then forgotten: copies stay where they are.
            await viewModel.SetPhotoBackupPlaceEnabledAsync(destination.Id, false);
            Assert.Equal(PhotoBackupState.Paused, viewModel.PhotoBackupStatuses.Single().State);
            await viewModel.ForgetPhotoBackupPlaceAsync(destination.Id);
            Assert.False(viewModel.HasPhotoBackupPlaces);
            Assert.True(File.Exists(Path.Combine(place, PhotoBackupService.MarkerFileName)));
        }
        finally
        {
            await viewModel.ShutdownAsync();
            if (Directory.Exists(place))
            {
                Directory.Delete(place, recursive: true);
            }
        }
    }

    [Fact]
    public void Each_state_has_its_words_for_the_screen_and_the_tray()
    {
        var destination = new PhotoBackupDestination("p", @"E:\Pearl copies", "Backup (E:)", true, "Previous versions", DateTimeOffset.UtcNow, null, null, null);
        PhotoBackupStatus Status(PhotoBackupState state, int toCopy = 0, int done = 0, long bytes = 0, int waiting = 0, string? error = null)
            => new(destination, state, toCopy, done, bytes, 0, waiting, 0, 0, null, error, false);

        Assert.Equal("All copied", PhotoBackupText.State(Status(PhotoBackupState.AllCopied)));
        Assert.StartsWith("Copying: 120 of 1,840 (", PhotoBackupText.State(Status(PhotoBackupState.Copying, 1840, 120, 2L * 1024 * 1024 * 1024)).Replace('\u00A0', ','), StringComparison.Ordinal);
        Assert.Equal("1 file waiting — the drive is not connected", PhotoBackupText.State(Status(PhotoBackupState.Waiting, waiting: 1)));
        Assert.Equal("Low space", PhotoBackupText.State(Status(PhotoBackupState.LowSpace)));
        Assert.Equal("Error: Access denied", PhotoBackupText.State(Status(PhotoBackupState.Error, error: "Access denied")));
        Assert.Equal("Not fully copied yet", PhotoBackupText.LastFullMatch(Status(PhotoBackupState.Copying)));
        Assert.StartsWith("Last full check: ", PhotoBackupText.LastFullMatch(Status(PhotoBackupState.AllCopied) with { Destination = destination with { LastFullMatchAtUtc = DateTimeOffset.UtcNow } }), StringComparison.Ordinal);
        // The tray names the place that needs a look first.
        Assert.Equal("Backup: Low space", PhotoBackupText.Tray([Status(PhotoBackupState.AllCopied), Status(PhotoBackupState.LowSpace)]));
        Assert.Equal("", PhotoBackupText.Tray([]));

        var ru = new System.Globalization.CultureInfo("ru-RU");
        string Ru(string key) => PearlPhotos.Core.Localization.Strings.ResourceManager.GetString(key, ru)!;
        Assert.Equal("Всё скопировано", Ru("Backup_StateAllCopied"));
        Assert.Equal("Копирует: {0:N0} из {1:N0} ({2})", Ru("Backup_StateCopying"));
        Assert.Equal("Ждёт {0:N0} файл — диск не подключён|Ждут {0:N0} файла — диск не подключён|Ждут {0:N0} файлов — диск не подключён", Ru("Backup_StateWaiting"));
        Assert.Equal("Мало места", Ru("Backup_StateLowSpace"));
        Assert.Equal("Прежние версии", Ru("Backup_PreviousVersionsFolder"));
        Assert.Equal("На том же диске, что и фото: не защитит от поломки диска.", Ru("Backup_SameDriveWarning"));
    }

    /// <summary>"Unplugging" the place: a file just copied there may still be open a moment (the antivirus reads new files).</summary>
    private static async Task MoveAsync(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 50)
            {
                await Task.Delay(200);
            }
        }
    }

    private static PhotoBackupState? State(PhotoBackupRunner runner, string id)
        => runner.Statuses.FirstOrDefault(status => status.Destination.Id == id)?.State;

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "the runner did not get there in 30 s");
            await Task.Delay(100);
        }
    }

    private sealed class Answers : IUserConfirmationService
    {
        public bool Answer { get; set; }

        public string LastTitle { get; private set; } = "";

        public string LastConfirm { get; private set; } = "";

        public string LastCancel { get; private set; } = "";

        public ConfirmationKind LastKind { get; private set; }

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
            => Confirm(title, message, confirmText, "Cancel", kind);

        public bool Confirm(string title, string message, string confirmText, string cancelText, ConfirmationKind kind)
        {
            (LastTitle, LastConfirm, LastCancel, LastKind) = (title, confirmText, cancelText, kind);
            return Answer;
        }
    }
}
