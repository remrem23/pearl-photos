using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T123 (the owner's walkthrough): closing the window hides Pearl in the tray and background work goes on (once, a
/// Windows notification says so); Settings → General can make closing close Pearl; the icon's tooltip and menu; one
/// Pearl per user; a clean exit, also when Windows shuts down; no start with Windows.
/// </summary>
[Collection("WPF design captures")]
[Trait("Category", "Slow")]
public sealed class TrayT123Tests
{
    [Fact]
    public void Closing_the_window_hides_it_in_the_tray_and_the_work_goes_on()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        var settingsPath = Path.Combine(folder, "settings.json");
        try
        {
            RunSta(async () =>
            {
                var viewModel = await OpenLibraryAsync(folder, settingsPath);
                var window = NewWindow();
                var closed = 0;
                window.Closed += (_, _) => closed++;
                var icon = new FakeTrayIcon();
                using var tray = new TrayController(window, viewModel, icon);
                Assert.True(icon.IsShown);
                Assert.StartsWith("Pearl Photos — ", icon.ToolTip, StringComparison.Ordinal);

                // Close: hidden, not closed; the library stays open, its work goes on; the notification once.
                window.Close();
                await SettleAsync();
                Assert.Equal(0, closed);
                Assert.False(window.IsVisible);
                Assert.True(tray.IsInTray);
                Assert.False(tray.IsExiting);
                Assert.True(viewModel.HasLibrary);
                Assert.Equal([("Pearl keeps working in the background", Strings.Tray_NoticeText)], icon.Notifications);
                Assert.Contains("background", Strings.Tray_NoticeTitle, StringComparison.OrdinalIgnoreCase);
                await viewModel.SettingsSave;
                await Task.Delay(200);
                Assert.Contains("\"tray_notice_shown\": true", File.ReadAllText(settingsPath), StringComparison.Ordinal);

                // A double click on the icon: the same window (its page as it was), shown and not minimized.
                icon.DoubleClick();
                Assert.True(window.IsVisible);
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.False(tray.IsInTray);
                // Closed from the taskbar while minimized: it comes back as it was before minimizing.
                window.WindowState = WindowState.Minimized;
                window.Close();
                icon.DoubleClick();
                Assert.Equal(WindowState.Normal, window.WindowState);
                window.Close();
                Assert.Single(icon.Notifications);
                Assert.Equal(0, closed);

                // The notice is not shown again after a restart either: it is in the settings.
                Assert.True((await new AppSettingsService(settingsPath).LoadAsync()).TrayNoticeShown);

                tray.RequestExit();
                Assert.Equal(1, closed);
                await viewModel.ShutdownAsync();
            });
        }
        catch
        {
            // The test's own failure is the one to read: a catalog still open after it is only its consequence.
            try
            {
                TestLibraryFactory.DeleteTempLibrary(folder);
            }
            catch (IOException)
            {
            }

            throw;
        }

        TestLibraryFactory.DeleteTempLibrary(folder);
    }

    [Fact]
    public void With_Close_Pearl_chosen_closing_the_window_closes_Pearl()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        var settingsPath = Path.Combine(folder, "settings.json");
        try
        {
            RunSta(async () =>
            {
                var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(settingsPath));
                await viewModel.StartAsync(null);
                Assert.True(viewModel.CloseWindowToTray);
                Assert.True(viewModel.IsCloseToTray);

                viewModel.SetCloseBehaviorCommand.Execute("Exit");
                await viewModel.SettingsSave;
                Assert.False(viewModel.CloseWindowToTray);
                Assert.True(viewModel.IsCloseExits);
                Assert.True(viewModel.IsCloseBehaviorSaved);
                Assert.Contains("\"close_window_to_tray\": false", File.ReadAllText(settingsPath), StringComparison.Ordinal);

                var window = NewWindow();
                var closed = false;
                window.Closed += (_, _) => closed = true;
                var icon = new FakeTrayIcon();
                using var tray = new TrayController(window, viewModel, icon);
                window.Close();
                Assert.True(closed);
                Assert.True(tray.IsExiting);
                // T137: the window closed Pearl, not Exit in the tray (the reason kept for the next start).
                Assert.False(tray.ExitChosenInTray);
                Assert.Empty(icon.Notifications);

                // And back: a fresh start reads the choice.
                viewModel.SetCloseBehaviorCommand.Execute("ToTray");
                await viewModel.SettingsSave;
                Assert.True((await new AppSettingsService(settingsPath).LoadAsync()).CloseWindowToTray);
                await viewModel.ShutdownAsync();
            });
        }
        catch
        {
            // The test's own failure is the one to read: a catalog still open after it is only its consequence.
            try
            {
                TestLibraryFactory.DeleteTempLibrary(folder);
            }
            catch (IOException)
            {
            }

            throw;
        }

        TestLibraryFactory.DeleteTempLibrary(folder);

        // Settings → General has the row, with both choices.
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var general = xaml[xaml.IndexOf("x:Name=\"SettingsGeneral\"", StringComparison.Ordinal)..];
        general = general[..general.IndexOf("x:Name=\"SettingsOpenWith\"", StringComparison.Ordinal)];
        Assert.Contains("x:Name=\"CloseBehaviorChoice\"", general, StringComparison.Ordinal);
        Assert.Contains("Strings.Settings_Close_ToTray", general, StringComparison.Ordinal);
        Assert.Contains("Strings.Settings_Close_Exit", general, StringComparison.Ordinal);
        Assert.Contains("CommandParameter=\"Exit\"", general, StringComparison.Ordinal);
    }

    [Fact]
    public void The_tooltip_and_the_menu_say_what_Pearl_does_and_pause_report_and_exit()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        var settingsPath = Path.Combine(folder, "settings.json");
        try
        {
            RunSta(async () =>
            {
                var confirm = new Confirmations { Result = false };
                var viewModel = await OpenLibraryAsync(folder, settingsPath, confirm);
                viewModel.TrayWorkForTests = new BackgroundWorkCounts(ThumbnailsReady: 12_400, ThumbnailsWaiting: 50_144, ThumbnailsFailed: 0, DetailsTotal: 62_544, DetailsWaiting: 62_544, JobsFailed: 0);
                var window = NewWindow();
                var closed = false;
                window.Closed += (_, _) => closed = true;
                var icon = new FakeTrayIcon();
                using var tray = new TrayController(window, viewModel, icon);
                // The numbers as Windows writes them (12,400 or 12 400).
                var counts = PearlText.Format("{0:N0} of {1:N0}", 12_400, 62_544);
                Assert.Equal("Pearl Photos — finishing previews: " + counts, icon.ToolTip);

                var menu = tray.MenuItems();
                Assert.Equal(["Open Pearl Photos", "Finishing previews: " + counts, "Pause background work", "Report a problem", "Exit"], menu.Select(item => item.Text));
                Assert.False(menu[1].IsEnabled);
                Assert.Null(menu[1].Run);
                Assert.True(menu[1].SeparatorBefore);

                // Pause: the status says so, the line becomes Resume; Resume undoes it.
                menu[2].Run!();
                Assert.True(viewModel.IsBackgroundWorkPaused);
                tray.RefreshStatus();
                Assert.Equal("Pearl Photos — background work paused", icon.ToolTip);
                Assert.Equal("Resume background work", tray.MenuItems()[2].Text);
                Assert.Equal("Background work paused", tray.MenuItems()[1].Text);
                tray.MenuItems()[2].Run!();
                Assert.False(viewModel.IsBackgroundWorkPaused);

                // Details after previews; all done when nothing waits.
                viewModel.TrayWorkForTests = new BackgroundWorkCounts(62_544, 0, 0, 62_544, 1_000, 0);
                Assert.Equal("reading photo details: " + PearlText.Format("{0:N0} of {1:N0}", 61_544, 62_544), viewModel.TrayStatusText);
                viewModel.TrayWorkForTests = new BackgroundWorkCounts(62_544, 0, 0, 62_544, 0, 0);
                tray.RefreshStatus();
                Assert.Equal("Pearl Photos — all done", icon.ToolTip);

                // Exit while work runs: asked first; Keep working leaves Pearl as it is.
                viewModel.TrayWorkForTests = new BackgroundWorkCounts(12_400, 50_144, 0, 62_544, 0, 0);
                window.Close();
                Assert.False(tray.RequestExit());
                Assert.Equal(1, confirm.Count);
                Assert.Equal("Exit Pearl Photos?", confirm.LastTitle);
                Assert.Equal("Background work will stop and go on at the next start.", confirm.LastMessage);
                Assert.Equal(("Exit", "Keep working"), (confirm.LastConfirm, confirm.LastCancel));
                Assert.False(closed);

                // Paused or all done: no question. Exit closes the (hidden) window: the App's usual exit runs.
                viewModel.TrayWorkForTests = new BackgroundWorkCounts(62_544, 0, 0, 62_544, 0, 0);
                tray.MenuItems()[4].Run!();
                Assert.Equal(1, confirm.Count);
                Assert.True(closed);
                Assert.True(tray.IsExiting);
                Assert.True(tray.ExitChosenInTray);
                await viewModel.ShutdownAsync();
            });
        }
        catch
        {
            // The test's own failure is the one to read: a catalog still open after it is only its consequence.
            try
            {
                TestLibraryFactory.DeleteTempLibrary(folder);
            }
            catch (IOException)
            {
            }

            throw;
        }

        TestLibraryFactory.DeleteTempLibrary(folder);
    }

    [Fact]
    public void The_tray_words_are_in_Russian()
    {
        var ru = new CultureInfo("ru-RU");
        string Ru(string key) => Strings.ResourceManager.GetString(key, ru)!;
        Assert.Equal("Pearl Photos — доделывает превью: 12 400 из 62 544",
            string.Format(ru, Ru(nameof(Strings.Tray_TooltipFormat)), string.Format(ru, Ru(nameof(Strings.Tray_StatusPreviews)), 12_400, 62_544)).Replace(' ', ' '));
        Assert.Equal("всё готово", Ru(nameof(Strings.Tray_StatusAllDone)));
        Assert.Equal("Открыть Pearl Photos", Ru(nameof(Strings.Tray_Open)));
        Assert.Equal("Приостановить фоновую работу", Ru(nameof(Strings.Tray_Pause)));
        Assert.Equal("Продолжить", Ru(nameof(Strings.Tray_Resume)));
        Assert.Equal("Выйти", Ru(nameof(Strings.Tray_Exit)));
        Assert.Equal("Фоновая работа остановится и продолжится при следующем запуске.", Ru(nameof(Strings.Tray_ExitMessage)));
        Assert.StartsWith("Pearl продолжает работать в фоне", Ru(nameof(Strings.Tray_NoticeTitle)), StringComparison.Ordinal);
        Assert.Contains("Значок — в трее", Ru(nameof(Strings.Tray_NoticeText)), StringComparison.Ordinal);
        Assert.Equal("При закрытии окна", Ru(nameof(Strings.Settings_Close_Title)));
        Assert.Equal("Сворачивать в трей", Ru(nameof(Strings.Settings_Close_ToTray)));
        Assert.Equal("Закрывать Pearl", Ru(nameof(Strings.Settings_Close_Exit)));
    }

    [Fact]
    public void A_second_start_shows_the_running_window_instead_of_a_second_copy()
    {
        var name = $@"Local\PearlPhotos.Tests.Show.{Guid.NewGuid():N}";
        Assert.False(ShowWindowSignal.TrySignal(name));
        using var shown = new SemaphoreSlim(0);
        using (ShowWindowSignal.Listen(() => shown.Release(), name))
        {
            Assert.True(ShowWindowSignal.TrySignal(name));
            Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(ShowWindowSignal.TrySignal(name));
            Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));
        }

        Assert.False(ShowWindowSignal.TrySignal(name));

        // The App hands over before it makes a library window: a file to find by the path channel, else the signal.
        var app = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "PearlPhotos.Desktop", "App.xaml.cs"));
        var handOver = app.IndexOf("ShowWindowSignal.TrySignal()", StringComparison.Ordinal);
        Assert.True(handOver > 0);
        Assert.True(handOver < app.IndexOf("new LibraryShellViewModel", StringComparison.Ordinal), "the hand-over comes before the window");
        Assert.True(app.IndexOf("options.IsQuickView", StringComparison.Ordinal) < handOver, "the quick viewer keeps its own channel");
        Assert.Contains("QuickView.PathChannel.TrySend(QuickView.PathChannel.NameFor(QuickView.PathChannel.MainWindowName), handOverPath", app, StringComparison.Ordinal);
        Assert.Contains("ShowWindowSignal.Listen(", app, StringComparison.Ordinal);
    }

    [Fact]
    public void Pearl_exits_cleanly_on_Exit_and_when_Windows_shuts_down_and_never_starts_with_Windows()
    {
        var root = RepositoryRoot();
        var app = File.ReadAllText(Path.Combine(root, "src", "PearlPhotos.Desktop", "App.xaml.cs"));
        // Windows ending the session: the same exit (iPhone helper, catalog session), pumped for at most 4 s, then the log.
        Assert.Contains("SessionEnding += (_, args) => ExitForSessionEnd(viewModel, args.ReasonSessionEnding);", app, StringComparison.Ordinal);
        var sessionEnd = app[app.IndexOf("private void ExitForSessionEnd", StringComparison.Ordinal)..];
        sessionEnd = sessionEnd[..sessionEnd.IndexOf("private static void OpenWindowsSettingsPage", StringComparison.Ordinal)];
        Assert.Contains("viewModel.ExitAsync(sessionEnding: true)", sessionEnd, StringComparison.Ordinal);
        Assert.Contains("TimeSpan.FromSeconds(4)", sessionEnd, StringComparison.Ordinal);
        Assert.Contains("PearlLog.Flush()", sessionEnd, StringComparison.Ordinal);
        // One exit only: the window's Closed does nothing after the session's exit.
        Assert.Contains("if (exitStarted)", app, StringComparison.Ordinal);
        // The icon goes with Pearl.
        Assert.Contains("tray?.Dispose();", app[app.IndexOf("protected override void OnExit", StringComparison.Ordinal)..], StringComparison.Ordinal);

        // No autostart anywhere: not in the app, not in the installer.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                     .Append(Path.Combine(root, "installer", "PearlPhotos.iss")))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain(@"CurrentVersion\Run", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("{userstartup}", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("{commonstartup}", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Paused_backlog_thumbnails_wait_and_go_on_when_resumed()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            for (var index = 0; index < 4; index++)
            {
                using var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.CornflowerBlue, 320, 240) { Format = ImageMagick.MagickFormat.Jpeg };
                image.Write(Path.Combine(root, $"photo-{index}.jpg"));
            }
        });
        {
            await using var service = new PearlPhotos.Workers.ThumbnailService(fixture.Paths, options: new PearlPhotos.Workers.ThumbnailServiceOptions { EnableBacklog = true });
            service.IsBacklogPaused = true;
            await service.StartAsync();
            await Task.Delay(1500);
            Assert.Equal("", string.Join(", ", ThumbnailFiles(fixture.Paths)));

            service.IsBacklogPaused = false;
            await service.WaitForIdleAsync(TimeSpan.FromSeconds(60));
            Assert.Equal(4, CountThumbnails(fixture.Paths));
        }
    }

    private static int CountThumbnails(LibraryPaths paths) => ThumbnailFiles(paths).Count;

    private static List<string> ThumbnailFiles(LibraryPaths paths)
        => Directory.Exists(paths.ThumbnailCache)
            ? Directory.EnumerateFiles(paths.ThumbnailCache, "*", SearchOption.AllDirectories)
                .Where(file => !file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) // Pearl's own markers
                .Select(file => Path.GetRelativePath(paths.ThumbnailCache, file)).ToList()
            : [];

    private static async Task<LibraryShellViewModel> OpenLibraryAsync(string folder, string settingsPath, IUserConfirmationService? confirm = null)
    {
        var viewModel = new LibraryShellViewModel(confirmationService: confirm, appSettingsService: new AppSettingsService(settingsPath));
        await viewModel.StartAsync(null);
        await viewModel.ContinueOnboardingAsync();
        viewModel.OnboardingLibraryPath = Path.Combine(folder, "Library");
        await viewModel.ContinueOnboardingAsync();
        Assert.True(viewModel.HasLibrary);
        return viewModel;
    }

    private static Window NewWindow()
    {
        var window = new Window
        {
            Width = 400,
            Height = 300,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    private static void RunSta(Func<Task> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            _ = RunAsync().ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();

            async Task RunAsync()
            {
                try
                {
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                // Work the view model started (the health check, catalog reads) finishes on this dispatcher before it
                // ends, so nothing keeps the catalog open.
                for (var pass = 0; pass < 20; pass++)
                {
                    await Task.Delay(100);
                    await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)), "the tray test did not finish");
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private static async Task SettleAsync()
    {
        await Task.Delay(30);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PearlPhotos.sln")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("PearlPhotos.sln");
    }

    private sealed class FakeTrayIcon : ITrayIcon
    {
        public event EventHandler? OpenRequested;

        public event EventHandler<Point>? MenuRequested;

        public bool IsShown { get; private set; }

        public string ToolTip { get; private set; } = "";

        public List<(string Title, string Text)> Notifications { get; } = [];

        public void Show(string toolTip)
        {
            IsShown = true;
            ToolTip = toolTip;
        }

        public void SetToolTip(string toolTip) => ToolTip = toolTip;

        public void ShowNotification(string title, string text) => Notifications.Add((title, text));

        public void DoubleClick() => OpenRequested?.Invoke(this, EventArgs.Empty);

        public void RightClick() => MenuRequested?.Invoke(this, new Point(0, 0));

        public void Dispose() => IsShown = false;
    }

    private sealed class Confirmations : IUserConfirmationService
    {
        public bool Result { get; set; }

        public int Count { get; private set; }

        public string LastTitle { get; private set; } = "";

        public string LastMessage { get; private set; } = "";

        public string LastConfirm { get; private set; } = "";

        public string LastCancel { get; private set; } = "";

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
            => Confirm(title, TestConfirmation.Text(message, lines), confirmText, "Cancel", kind);

        public bool Confirm(string title, string message, string confirmText, string cancelText, ConfirmationKind kind)
        {
            Count++;
            LastTitle = title;
            LastMessage = message;
            LastConfirm = confirmText;
            LastCancel = cancelText;
            return Result;
        }
    }
}
