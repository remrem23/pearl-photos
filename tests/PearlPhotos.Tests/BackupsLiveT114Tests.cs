using System.Text;
using System.Windows;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T114, the live check: the real engine under the real window, on test data only (PEARL_T114_LIVE names the folder, e.g.
/// G:\PearlPhotos-iPhoneTests\t114). A library and a photo folder of 1,500 files there, two places for copies there; the
/// copying runs in the background as in Pearl; one place is "unplugged" by renaming its folder; originals are deleted
/// and changed. Pictures and a log go to the folder. A normal run writes nothing.
/// </summary>
public sealed class BackupsLiveT114Tests
{
    [Fact]
    public void Live_check_on_test_data()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T114_LIVE") is not { Length: > 0 } baseFolder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            var root = Path.Combine(baseFolder, "live");
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }

            var shots = Path.Combine(baseFolder, "shots", "live");
            Directory.CreateDirectory(shots);
            var log = new StringBuilder();
            void Say(string line)
            {
                log.AppendLine($"{DateTime.Now:HH:mm:ss.fff}  {line}");
                File.WriteAllText(Path.Combine(baseFolder, "live-log.txt"), log.ToString());
            }

            PearlLanguage.Apply(UiLanguage.Russian);
            var library = Path.Combine(root, "Медиатека");
            var photos = Path.Combine(root, "Фото семьи");
            var placeA = Path.Combine(root, "Копия на другом диске");
            var placeB = Path.Combine(root, "Внешний диск", "Pearl Backup");
            var placeBAway = Path.Combine(root, "Внешний диск", "Pearl Backup (отключён)");
            for (var number = 0; number < 1_500; number++)
            {
                TestImageFactory.CreatePng(Path.Combine(photos, $"{2003 + number / 100}", $"IMG_{number:0000}.png"), 120 + number % 400, 90 + number / 4 % 300);
            }

            Say($"Test data: {Directory.EnumerateFiles(photos, "*", SearchOption.AllDirectories).Count()} files in {photos}");
            var settingsFile = Path.Combine(root, "settings.json");
            await new AppSettingsService(settingsFile).SaveAsync(new AppSettings { OnboardingCompleted = true });
            var confirmations = new BackupsScreenT114Tests.RecordingConfirmations();
            var dialogs = new BackupsScreenT114Tests.RecordingDialogs();
            var viewModel = new LibraryShellViewModel(confirmationService: confirmations, appSettingsService: new AppSettingsService(settingsFile))
            {
                EnableBackgroundWork = true
            };
            viewModel.BackupsDialogs = dialogs;
            viewModel.BackupsRecycleBin = new BackupsScreenT114Tests.RecordingRecycleBin();
            var window = new MainWindow
            {
                DataContext = viewModel, Width = 1440, Height = 960, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
            };
            window.Show();
            try
            {
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(library);
                viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
                viewModel.ImportSourcePath = photos;
                await viewModel.AddFolderInPlaceAsync();
                await viewModel.BackupReminderCheck;
                await Settle();
                Say($"Folder added: reminder shown = {viewModel.IsBackupReminderVisible}");
                Save(window, Path.Combine(shots, "01-folder-added-reminder.png"));

                viewModel.BackupReminderSetUpCommand.Execute(null);
                await WaitAsync(() => viewModel.IsBackupsEmpty, 10);
                await Settle();
                Say($"Set up: page = {viewModel.CurrentPage}, empty = {viewModel.IsBackupsEmpty}, library size = {viewModel.BackupsLibrarySizeText}");
                Save(window, Path.Combine(shots, "02-backups-empty.png"));

                // Add a place… on the real engine.
                await ((AsyncRelayCommand)viewModel.AddBackupPlaceCommand).ExecuteAsync();
                var add = dialogs.Add!;
                add.Path = placeA;
                await add.Checking;
                Say($"Add A: refused = {add.IsRefused}, same drive = {add.IsSameDrive}, will copy = {add.WillCopyText}, free = {add.FreeText}");
                await SaveDialogAsync(add, Path.Combine(shots, "03-add-place-a.png"));
                await add.StartAsync();
                Say($"Started: {viewModel.BackupNotice}");

                // While it copies: the page, the line at the bottom left, the menu.
                var sawCopying = await WaitAsync(() => viewModel.BackupPlaces.Any(place => place.IsCopying), 30);
                if (sawCopying)
                {
                    await Settle();
                    Save(window, Path.Combine(shots, "04-copying.png"));
                    Say($"Copying: {viewModel.BackupPlaces[0].DetailText} | bottom left: {viewModel.Activity.CardLabel} {viewModel.Activity.CardCount} | tray: {viewModel.PhotoBackupTrayText}");
                }
                else
                {
                    Say("Copying went too fast to be seen.");
                }

                await WaitAsync(() => viewModel.BackupPlaces.FirstOrDefault()?.Status.State == PhotoBackupState.AllCopied, 300);
                await viewModel.RefreshBackupsScreenAsync();
                await Settle();
                Say($"A: {viewModel.BackupPlaces[0].StateText} — {viewModel.BackupPlaces[0].DetailText}; hero: {viewModel.BackupsHeroTitle} / {viewModel.BackupsHeroLine}; menu ok = {viewModel.IsBackupNavOk}");
                Save(window, Path.Combine(shots, "05-all-copied.png"));

                // What reached the place: the photos and the catalog, no previews (D44 4A).
                var copied = Directory.EnumerateFiles(placeA, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(placeA, file)).ToList();
                var notPhotos = copied.Where(file => !file.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToList();
                Say($"In A: {copied.Count} files; other than photos: {string.Join(", ", notPhotos)}");

                // A second place, then "unplugged" (its folder renamed); new photos meanwhile.
                await ((AsyncRelayCommand)viewModel.AddBackupPlaceCommand).ExecuteAsync();
                dialogs.Add!.Path = placeB;
                await dialogs.Add.Checking;
                await dialogs.Add.StartAsync();
                await WaitAsync(() => viewModel.BackupPlaces.Count == 2 && viewModel.BackupPlaces.All(place => place.Status.State == PhotoBackupState.AllCopied), 300);
                Say($"B added and copied: {viewModel.BackupPlaces[1].DetailText}");
                Directory.Move(placeB, placeBAway);
                for (var number = 0; number < 20; number++)
                {
                    TestImageFactory.CreatePng(Path.Combine(photos, "2026", $"NEW_{number:00}.png"), 300 + number, 200);
                }

                await new LibraryRootReconciler().ReconcileAsync(LibraryPaths.FromRoot(library), (await new LibraryFolderRepository(LibraryPaths.FromRoot(library)).ListAsync(false)).Single(folder => folder.Kind != LibraryFolderKind.InternalOriginals).Id);
                viewModel.PhotoBackups?.RequestPass();
                await WaitAsync(() => viewModel.BackupPlaces.Count == 2 && viewModel.BackupPlaces[1].Status.State == PhotoBackupState.Waiting
                                      && viewModel.BackupPlaces[0].Status.State == PhotoBackupState.AllCopied && viewModel.BackupPlaces[0].Status.FilesCopied >= 1_520, 120);
                await viewModel.RefreshBackupsScreenAsync();
                await Settle();
                Say($"B away: {viewModel.BackupPlaces[1].StateText} — {viewModel.BackupPlaces[1].DetailText}; hero: {viewModel.BackupsHeroLine}; menu dot = {viewModel.IsBackupNavAttention}; tray: {viewModel.PhotoBackupTrayText}");
                Save(window, Path.Combine(shots, "06-drive-away.png"));

                // Originals deleted and one changed: kept in the copy, and a previous version.
                foreach (var number in new[] { 1, 2, 3 })
                {
                    File.Delete(Path.Combine(photos, "2003", $"IMG_{number:0000}.png"));
                }

                var changed = Path.Combine(photos, "2003", "IMG_0010.png");
                TestImageFactory.CreatePng(changed, 777, 555);
                File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(1));
                await new LibraryRootReconciler().ReconcileAsync(LibraryPaths.FromRoot(library), (await new LibraryFolderRepository(LibraryPaths.FromRoot(library)).ListAsync(false)).Single(folder => folder.Kind != LibraryFolderKind.InternalOriginals).Id);
                viewModel.PhotoBackups?.RequestPass();
                await WaitAsync(() => viewModel.BackupPlaces[0].Status.FilesDeletedInOriginal >= 3 && viewModel.BackupPlaces[0].Status.State == PhotoBackupState.AllCopied, 120);
                await viewModel.RefreshBackupsScreenAsync();
                await Settle();
                Say($"Deleted kept: {viewModel.BackupDeletedText}; previous versions: {viewModel.BackupPreviousText}");
                var scroller = (System.Windows.Controls.ScrollViewer)window.FindName("BackupsScroller");
                scroller.ScrollToVerticalOffset(520);
                await Settle();
                Save(window, Path.Combine(shots, "07-deleted-and-previous.png"));
                scroller.ScrollToHome();

                confirmations.Answer = true;
                await ((AsyncRelayCommand)viewModel.RemoveBackupDeletedCommand).ExecuteAsync();
                Say($"Remove from copies: asked «{confirmations.Asked.Last().Title}» → {viewModel.BackupNotice}");
                await ((AsyncRelayCommand)viewModel.ClearPreviousVersionsCommand).ExecuteAsync();
                Say($"Clear previous versions: asked «{confirmations.Asked.Last().Title}» / {confirmations.Asked.Last().Message} → {viewModel.BackupNotice}");

                // Plugged in again: B catches up by itself.
                Directory.Move(placeBAway, placeB);
                viewModel.PhotoBackups?.RequestPass();
                var caughtUp = await WaitAsync(() => viewModel.BackupPlaces.Count == 2 && viewModel.BackupPlaces[1].Status.State == PhotoBackupState.AllCopied, 120);
                await viewModel.RefreshBackupsScreenAsync();
                await Settle();
                Say($"B back: caught up = {caughtUp}; {viewModel.BackupPlaces[1].DetailText}; hero: {viewModel.BackupsHeroTitle} / {viewModel.BackupsHeroLine}");
                Save(window, Path.Combine(shots, "08-back-all-copied.png"));

                // Forget B: asked, its folder stays.
                await viewModel.ForgetBackupPlaceAsync(viewModel.BackupPlaces[1]);
                Say($"Forget B: asked «{confirmations.Asked.Last().Title}» / {confirmations.Asked.Last().Message}; folder still there = {Directory.Exists(placeB)}; places now {viewModel.BackupPlaces.Count}");

                // Library health.
                viewModel.NavigateToPage(LibraryShellViewModel.LibraryHealthPage);
                await Settle();
                Save(window, Path.Combine(shots, "09-library-health.png"));
            }
            catch (Exception ex)
            {
                Say("FAILED: " + ex);
                throw;
            }
            finally
            {
                window.Close();
                await viewModel.ShutdownAsync();
                PearlLanguage.Apply(UiLanguage.English);
            }
        });
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, int seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return condition();
    }

    private static Task Settle() => WalkthroughUiTests.SettleAsync();

    private static async Task SaveDialogAsync(AddBackupPlaceViewModel dialog, string path)
    {
        var window = new AddBackupPlaceWindow(dialog)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        await Settle();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle((Brush)Application.Current.Resources["AppBackgroundBrush"], null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
            context.DrawRectangle(new VisualBrush(window), null, new Rect(0, 0, window.ActualWidth, window.ActualHeight));
        }

        bitmap.Render(visual);
        Write(bitmap, path);
        window.Close();
    }

    private static void Save(Window window, string path)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        Write(bitmap, path);
    }

    private static void Write(System.Windows.Media.Imaging.BitmapSource bitmap, string path)
    {
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
