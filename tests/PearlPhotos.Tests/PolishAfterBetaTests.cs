using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T65, T42, T19: the polish after the beta. Temporary libraries and settings only.
/// </summary>
[Trait("Category", "Slow")]
public sealed class PolishAfterBetaTests
{
    /// <summary>
    /// T65: "Remove from Pearl" from start to end. A photo of a folder shown in place goes to Trash, then out of Pearl
    /// for good: the question says the file stays, the file is still in its folder, and Pearl no longer lists it
    /// anywhere. Saying no changes nothing.
    /// </summary>
    [Fact]
    public async Task Remove_from_Pearl_takes_a_photo_of_a_folder_out_of_Pearl_and_leaves_its_file()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(source);
        var photo = Path.Combine(source, "IMG_0001.png");
        TestImageFactory.CreatePng(photo, 320, 240);
        var before = File.ReadAllBytes(photo);
        var confirmations = new RecordingConfirmations();
        var viewModel = new LibraryShellViewModel(
            appSettingsService: new AppSettingsService(Path.Combine(root + "-settings", "settings.json")),
            confirmationService: confirmations);
        try
        {
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.AddFolderInPlaceAsync();
            var tile = Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));
            await viewModel.SelectAssetAsync(tile);
            confirmations.Answer = true;
            await viewModel.MoveSelectedToTrashAsync();
            confirmations.Titles.Clear();
            await viewModel.RefreshTrashAsync();
            Assert.Equal(0, viewModel.AssetCount);
            var row = Assert.Single(viewModel.TrashItems);

            // No: nothing changes.
            confirmations.Answer = false;
            viewModel.SelectedTrashItem = row;
            await viewModel.PermanentlyDeleteSelectedTrashItemAsync();
            Assert.Single(viewModel.TrashItems);

            // Yes: out of Pearl; the question was the one that says the file stays.
            confirmations.Answer = true;
            viewModel.SelectedTrashItem = viewModel.TrashItems.Single();
            await viewModel.PermanentlyDeleteSelectedTrashItemAsync();
            Assert.All(confirmations.Titles, title => Assert.Equal(PearlPhotos.Core.Localization.Strings.Library_RemoveFromPearlTitle, title));
            Assert.Equal(2, confirmations.Titles.Count);
            Assert.Empty(viewModel.TrashItems);
            Assert.Equal(0, viewModel.AssetCount);
            Assert.Empty(viewModel.TimelineGroups.SelectMany(group => group.Items));
            Assert.Equal(PearlText.Format(PearlPhotos.Core.Localization.Strings.Library_RemovedFromPearl, "IMG_0001.png"), viewModel.NoticeText);

            // The file is where it was, unchanged.
            Assert.True(File.Exists(photo));
            Assert.Equal(before, File.ReadAllBytes(photo));
        }
        finally
        {
            await viewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(root + "-settings");
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    /// <summary>T65, D20: "…how it was today at 1:00", not "on Today at 1:00"; a date keeps "on".</summary>
    [Fact]
    public void Restore_says_today_in_the_sentence_and_a_date_with_on()
    {
        var now = new DateTimeOffset(2026, 11, 5, 15, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 5, 15, 0, 0)));
        var today = new RestoreBackupDialogViewModel("x", now.AddHours(-2), "Manual", "1 MB", now);
        Assert.StartsWith("Pearl's catalog goes back to how it was today at ", today.WhatHappens, StringComparison.Ordinal);
        var yesterday = new RestoreBackupDialogViewModel("x", now.AddDays(-1), "Manual", "1 MB", now);
        Assert.StartsWith("Pearl's catalog goes back to how it was yesterday at ", yesterday.WhatHappens, StringComparison.Ordinal);
        var older = new RestoreBackupDialogViewModel("x", now.AddDays(-20), "Manual", "1 MB", now);
        Assert.StartsWith("Pearl's catalog goes back to how it was on ", older.WhatHappens, StringComparison.Ordinal);
    }

    /// <summary>
    /// T19: Import history shows a session's photos in the grid, filtered by its ImportSessionId: all of them, not the
    /// first 200 files of a list.
    /// </summary>
    [Fact]
    public void Import_history_opens_every_photo_of_a_large_import_in_the_grid()
        // On a UI thread of its own, as in the app: the history and the grid change their lists there only.
        => WalkthroughUiTests.RunUi(async () =>
        {
            const int count = 230;
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var source = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "Card");
            Directory.CreateDirectory(source);
            for (var number = 0; number < count; number++)
            {
                // Each a size of its own: no two are exact copies.
                TestImageFactory.CreatePng(Path.Combine(source, $"IMG_{number:0000}.png"), 8 + number, 8);
            }

            var confirmations = new RecordingConfirmations { Answer = true };
            var viewModel = new LibraryShellViewModel(
                appSettingsService: new AppSettingsService(Path.Combine(root + "-settings", "settings.json")),
                confirmationService: confirmations);
            try
            {
                await viewModel.OpenLibraryAsync(root);
                viewModel.ImportSourcePath = source;
                await viewModel.ScanImportFolderPreviewAsync();
                await viewModel.ImportFolderAsync();
                Assert.Equal(count, viewModel.AssetCount);

                viewModel.NavigateToPage(LibraryShellViewModel.RecentImportsPage);
                // The refreshes after the import (the history and the filters' list are rebuilt) are over before the card is used.
                await WaitUntil(() => !viewModel.IsBusy && viewModel.ImportHistoryItems.OfType<ImportHistoryCardViewModel>().Count() == 1);
                var card = Assert.Single(viewModel.ImportHistoryItems.OfType<ImportHistoryCardViewModel>());
                viewModel.ShowImportSessionPhotosCommand.Execute(card);
                Assert.Equal(LibraryShellViewModel.LibraryPage, viewModel.CurrentPage);
                await WaitUntil(() => viewModel.SelectedImportSessionFilter.ImportSessionId == card.SessionId && viewModel.PhotoTimelineTotalCount == count);
                Assert.Equal(count, viewModel.PhotoTimelineTotalCount);
            }
            finally
            {
                await viewModel.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(root);
                TestLibraryFactory.DeleteTempLibrary(root + "-settings");
                TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(source)!);
            }
        });

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not met in time.");
            await Task.Delay(25);
        }
    }

    /// <summary>
    /// Pictures of the T65/T42/T19 places, light and dark, in Russian: written only when PEARL_T124_SHOTS names a folder;
    /// PEARL_T124_SHOTS_PREFIX ("before", "after") starts their names.
    /// </summary>
    [Fact]
    public void Pictures_of_the_polished_places()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T124_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        var prefix = Environment.GetEnvironmentVariable("PEARL_T124_SHOTS_PREFIX") is { Length: > 0 } given ? given + "-" : "";
        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            PearlLanguage.Apply(UiLanguage.Russian);
            var themes = new ThemeManager(System.Windows.Application.Current.Resources, new LightSystem());
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var settingsFolder = TestLibraryFactory.CreateTempLibraryPath();
            var source = Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "Отпуск");
            Directory.CreateDirectory(source);
            var day = new DateTime(2024, 9, 14, 12, 0, 0);
            // Full days (rows of tiles beside the year scrubber) over three years, with videos among the photos.
            for (var number = 1; number <= 60; number++)
            {
                var file = Path.Combine(source, $"IMG_{number:0000}.png");
                TestImageFactory.CreatePng(file, 480, 360);
                File.SetLastWriteTime(file, day.AddDays(-(number / 12) * 190).AddMinutes(-number));
            }

            for (var number = 1; number <= 3; number++)
            {
                var video = Path.Combine(source, number == 1 ? "VID_20240914_семейная_поездка_на_море_длинное_имя.mp4" : $"VID_{number:0000}.mp4");
                LivePhotoFixtures.CreatePlainVideo(video);
                File.SetLastWriteTime(video, day.AddMinutes(number));
            }

            var settings = new AppSettingsService(Path.Combine(settingsFolder, "settings.json"));
            await settings.SaveAsync(new AppSettings { OnboardingCompleted = true });
            var viewModel = new LibraryShellViewModel(appSettingsService: settings);
            var window = new MainWindow
            {
                DataContext = viewModel, Width = 1440, Height = 900, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
            };
            window.Show();
            try
            {
                await viewModel.StartAsync(null);
                await viewModel.OpenLibraryAsync(root);
                viewModel.ImportSourcePath = source;
                await viewModel.AddFolderInPlaceAsync();
                await viewModel.RefreshAllAsync();
                foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                {
                    themes.Apply(theme);

                    // T42: the grid with videos, the year scrubber awake with its bubble.
                    viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
                    await WalkthroughUiTests.SettleAsync();
                    window.YearScrubber.SetHovered(true);
                    window.YearScrubber.ShowPosition(0.02, byUser: true);
                    window.YearScrubber.FlushThumbMove();
                    await WalkthroughUiTests.SettleAsync();
                    Save(window, Path.Combine(folder, $"{prefix}grid-{theme}.png"));
                    window.YearScrubber.SetHovered(false);

                    // T42: a video with a long name in the details panel: its kind's badge.
                    var video = viewModel.TimelineGroups.SelectMany(group => group.Items).First(tile => tile.OriginalFilename.StartsWith("VID_2024", StringComparison.Ordinal));
                    await viewModel.SelectAssetAsync(video);
                    await WalkthroughUiTests.SettleAsync();
                    Save(window, Path.Combine(folder, $"{prefix}details-video-{theme}.png"));
                    viewModel.ClearAssetSelection();

                    // T65: the pills of the folder import bar ("Выбрать другую").
                    viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
                    viewModel.ImportSourcePath = source;
                    await viewModel.ScanImportFolderPreviewAsync();
                    await WalkthroughUiTests.SettleAsync();
                    Save(window, Path.Combine(folder, $"{prefix}import-bar-{theme}.png"));

                    // T65: the restore question, its main button.
                    var now = DateTimeOffset.Now;
                    var restore = new RestoreBackupWindow(new RestoreBackupDialogViewModel("library_20261105.sqlite", now.AddHours(-3), "Еженедельная", "404 КБ", now))
                    {
                        Left = -20_000, Top = -20_000, ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual
                    };
                    restore.Show();
                    await WalkthroughUiTests.SettleAsync();
                    Save(restore, Path.Combine(folder, $"{prefix}restore-{theme}.png"));
                    restore.Close();

                    // T65: the quick viewer's panel over a photo.
                    var quick = new QuickViewWindow
                    {
                        DataContext = new PearlPhotos.Desktop.QuickView.QuickViewViewModel(_ => { }), Width = 1000, Height = 680,
                        Left = -20_000, Top = -20_000, ShowActivated = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual
                    };
                    quick.Show();
                    var model = (PearlPhotos.Desktop.QuickView.QuickViewViewModel)quick.DataContext;
                    model.Open(Path.Combine(source, "IMG_0001.png"));
                    for (var wait = 0; wait < 100 && model.ImageSource is null; wait++)
                    {
                        await Task.Delay(30);
                    }

                    model.WakeChrome(DateTime.UtcNow);
                    await WalkthroughUiTests.SettleAsync();
                    Save(quick, Path.Combine(folder, $"{prefix}quickview-{theme}.png"));
                    quick.Close();
                }
            }
            finally
            {
                themes.Apply(AppTheme.Light);
                PearlLanguage.Apply(UiLanguage.English);
                window.Close();
                await viewModel.ShutdownAsync();
                TestLibraryFactory.DeleteTempLibrary(root);
                TestLibraryFactory.DeleteTempLibrary(settingsFolder);
            }
        });
    }

    private static void Save(System.Windows.Window window, string path)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private sealed class LightSystem : ISystemThemeSource
    {
        public bool AppsUseDarkTheme => false;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }

    private sealed class RecordingConfirmations : IUserConfirmationService
    {
        public bool Answer { get; set; }

        public List<string> Titles { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            Titles.Add(title);
            return Answer;
        }
    }
}
