using System.IO;
using System.Windows;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public partial class App : System.Windows.Application
{
    /// <summary>The longest the hidden process may take to finish after the window closed.</summary>
    private static readonly TimeSpan ExitTimeLimit = TimeSpan.FromMinutes(2);

    private bool isSmokeExitMode;
    private QuickView.PathChannel? mainChannel;
    private ShowWindowSignal? showSignal;
    private TrayController? tray;
    private bool exitStarted;
    private bool mainWindowClosing;

    /// <summary>T119: the new version's installer, started once Pearl has closed (null: none).</summary>
    private string? installerAfterExit;

    protected override async void OnStartup(StartupEventArgs e)
    {
        RegisterExceptionLogging();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        // T110: the work log's first line of the session.
        PearlLog.Started("Pearl Photos" + (e.Args.Length > 0 ? $" ({string.Join(" ", e.Args.Where(arg => arg.StartsWith("--", StringComparison.Ordinal)))})" : ""));
        if (e.Args.Contains(OpenPhotosWithPearl.StartupFlag, StringComparer.Ordinal))
        {
            // T111: the installer's last page ("Open photos with Pearl Photos"): the same as Yes to the first-run question,
            // then this process ends (the installer starts Pearl itself when asked to).
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await OpenPhotosWithPearl.SayYesAsync(
                    QuickView.FileAssociationRegistrar.ForCurrentUser(),
                    Environment.ProcessPath ?? "PearlPhotos.Desktop.exe",
                    OpenWindowsSettingsPage,
                    new PearlPhotos.Storage.AppSettingsService())
                .ConfigureAwait(true);
            PearlLog.Flush();
            Shutdown(0);
            return;
        }

        if (e.Args.Contains(OpenPhotosWithPearl.RemoveFlag, StringComparer.Ordinal))
        {
            // T111: the uninstaller takes away this copy's registration for photos (never another copy's).
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                OpenPhotosWithPearl.RemoveIfThisCopy(QuickView.FileAssociationRegistrar.ForCurrentUser(), Environment.ProcessPath ?? "PearlPhotos.Desktop.exe");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                PearlLog.Warning("open-with", "Uninstall: the registration could not be removed.", ex);
            }

            PearlLog.Flush();
            Shutdown(0);
            return;
        }

        var options = DesktopStartupOptions.Parse(e.Args);
        // A second double click in Explorer: the quick viewer already open shows the file; this process ends at once.
        if (options.IsQuickView && QuickView.QuickViewHost.TryHandOver(options.OpenFilePath!))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(0);
            return;
        }

        // T88: ImageMagick's security policy must be set before its first use (a thumbnail, the viewer); off the UI thread,
        // and every use of ImageMagick waits for it.
        _ = System.Threading.Tasks.Task.Run(PearlPhotos.Media.MagickGuard.EnsureInitialized);

        var firstPhoto = options.IsQuickView ? QuickView.QuickViewHost.StartDecoding(options.OpenFilePath!) : null;
        // The theme (T14b) before any window: the saved choice; the design capture of each theme forces one.
        var themes = ThemeManager.Install(this);
        if (Enum.TryParse<AppTheme>(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_THEME"), out var capturedTheme))
        {
            themes.ForcedChoice = capturedTheme;
        }

        AppSettings settings;
        try
        {
            settings = await new PearlPhotos.Storage.AppSettingsService().LoadAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            settings = AppSettings.CreateDefault();
        }

        themes.Apply(settings.Theme);
        // The language (T86) before any window: every word Pearl shows comes from the resources in this language. The
        // design capture of each language forces one.
        var language = Enum.TryParse<PearlPhotos.Core.Localization.UiLanguage>(Environment.GetEnvironmentVariable("PEARL_PHOTOS_DESIGN_CAPTURE_LANGUAGE"), out var capturedLanguage)
            ? capturedLanguage
            : settings.UiLanguage;
        PearlPhotos.Core.Localization.PearlLanguage.Apply(language);
        // Numbers and times as that language writes them, on every page (T151), before any window.
        RegionalSettings.Apply();
        if (options.IsQuickView)
        {
            // Only the quick viewer: nothing of the library opens, nothing is written (D21).
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            QuickView.QuickViewHost.Show(this, options.OpenFilePath!, settings, firstPhoto);
            return;
        }

        isSmokeExitMode = options.SmokeExit;
        if (options.SmokeExit)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = await DesktopSmokeRunner.RunAsync(e.Args).ConfigureAwait(true);
            Shutdown(exitCode);
            return;
        }

        if (options.WheelBenchmark)
        {
            isSmokeExitMode = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var wheelExitCode = options.WheelBenchmarkSamples is not null
                ? await WheelBenchmarkRunner.PrepareAsync(options).ConfigureAwait(true)
                : await WheelBenchmarkRunner.RunAsync(options).ConfigureAwait(true);
            Shutdown(wheelExitCode);
            return;
        }

        if (options.PerformanceRun)
        {
            isSmokeExitMode = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var performanceExitCode = await PerformanceRunner.RunAsync(options).ConfigureAwait(true);
            Shutdown(performanceExitCode);
            return;
        }

        if (options.PlacesBenchmark is { } placesOutput)
        {
            isSmokeExitMode = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var placesExitCode = await PlacesBenchmarkRunner.RunAsync(options, placesOutput).ConfigureAwait(true);
            Shutdown(placesExitCode);
            return;
        }

        if (!string.IsNullOrWhiteSpace(options.DesignCaptureDirectory))
        {
            isSmokeExitMode = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var captureExitCode = await DesignCaptureRunner.RunAsync(options).ConfigureAwait(true);
            Shutdown(captureExitCode);
            return;
        }

        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // T123: one Pearl per Windows user. A second start (a shortcut, the exe) while Pearl runs, in the tray or not,
        // shows the running window; a file to find ("Open in Pearl") goes to it as before. This process then ends.
        mainChannel = QuickView.PathChannel.Acquire(QuickView.PathChannel.NameFor(QuickView.PathChannel.MainWindowName));
        if (!mainChannel.IsOwner)
        {
            var handedOver = options.RevealPath is { } handOverPath
                ? QuickView.PathChannel.TrySend(QuickView.PathChannel.NameFor(QuickView.PathChannel.MainWindowName), handOverPath, TimeSpan.FromSeconds(2))
                : ShowWindowSignal.TrySignal();
            if (handedOver)
            {
                PearlLog.Info("start", "Pearl Photos is already running: its window was shown.");
                mainChannel.Dispose();
                mainChannel = null;
                Shutdown(0);
                return;
            }

            // T134: no one listened: the running Pearl is closing (it stops listening first). This start waits for it to
            // end, then opens as usual; if it is still running after its exit time, this start ends.
            if (!mainChannel.TryTakeOwnership(ExitTimeLimit + TimeSpan.FromSeconds(15)))
            {
                PearlLog.Info("start", "Pearl Photos is still closing: this start ended.");
                mainChannel.Dispose();
                mainChannel = null;
                Shutdown(0);
                return;
            }

            PearlLog.Info("start", "The Pearl that was closing has ended: this one opens.");
        }

        // Exit (the tray menu, or closing the window when Settings say so) closes the window; the process then finishes
        // its work (stopping background work, the weekly catalog backup when it is due) and exits by itself, never
        // waiting longer than ExitTimeLimit.
        var viewModel = new LibraryShellViewModel
        {
            // Folder watching, background previews and metadata run for the interactive app.
            EnableBackgroundWork = true,
            EnableHealthAutoCheck = true,
            // Settings → General → Open photos with Pearl writes the current user's real registration (T57a).
            FileAssociations = QuickView.FileAssociationRegistrar.ForCurrentUser(),
            OpenWindowsSettings = OpenWindowsSettingsPage,
            // T110: "Open photos with Pearl Photos?" once, in Pearl's own dialog.
            AskToOpenPhotosWithPearl = AskToOpenPhotos,
            // Report a problem (T112): the developer's bot opens in the person's browser.
            OpenLink = uri => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose(),
            // T119 (D42): once a day, only with the person's yes.
            EnableUpdateChecks = true
        };
        var window = new MainWindow
        {
            DataContext = viewModel
        };
        window.Closed += async (_, _) =>
        {
            var fromTray = tray?.ExitChosenInTray == true;
            StopTakingHandOvers();
            tray?.Dispose();
            tray = null;
            if (exitStarted)
            {
                return;
            }

            exitStarted = true;
            // T137: why Pearl closes, recorded at once for the next start if this exit does not get to its end.
            viewModel.NoteClosing(installerAfterExit is not null ? "a new version is being installed" : fromTray ? "Exit in the tray" : "the window was closed");
            try
            {
                await viewModel.ExitAsync().WaitAsync(ExitTimeLimit).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                // A copy still running is left unfinished: its temporary file is cleaned up by the next backup.
            }
            finally
            {
                Shutdown();
            }
        };
        MainWindow = window;
        window.Show();

        // T123: the tray icon; closing the window hides Pearl there (Settings → General can make it close Pearl).
        try
        {
            tray = new TrayController(window, viewModel, new WindowsTrayIcon());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            // No tray (a session without Explorer): closing the window closes Pearl, as before.
            PearlLog.Warning("tray", "No tray icon: closing the window closes Pearl.", ex);
        }

        // T119: "Install" a new version: Pearl closes as Exit in the tray does (the person was asked already), then its
        // installer starts, with its windows.
        viewModel.CloseAndRunInstaller = installer =>
        {
            installerAfterExit = installer;
            if (tray is { } controller)
            {
                controller.ExitWithoutAsking();
            }
            else
            {
                window.Close();
            }
        };

        // Windows is shutting down or the person signs out: Pearl closes cleanly (the iPhone helper, the work log, the
        // catalog session), within the few seconds Windows gives.
        SessionEnding += (_, args) => ExitForSessionEnd(viewModel, args.ReasonSessionEnding);

        // "Open in Pearl" from a quick viewer reaches this window while it runs (only a file path, T57a).
        // A path that arrives while the library is still opening waits for it.
        var libraryOpened = new TaskCompletionSource();
        if (mainChannel.IsOwner)
        {
            showSignal = ShowWindowSignal.Listen(() => window.Dispatcher.BeginInvoke(() => OpenMainWindow(window)));
            mainChannel.Serve(path => window.Dispatcher.BeginInvoke(async () =>
            {
                OpenMainWindow(window);
                await libraryOpened.Task.ConfigureAwait(true);
                await viewModel.RevealFileAsync(path).ConfigureAwait(true);
            }));
        }

        if (settings.OpenWithRegistered && Environment.ProcessPath is { } executable)
        {
            // A portable Pearl that moved takes its registration along (only when the user registered it).
            _ = Task.Run(() =>
            {
                try
                {
                    QuickView.FileAssociationRegistrar.ForCurrentUser().FollowMovedExecutable(userRegistered: true, executable);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    // Left as it is: Settings → General shows the registration and can register again.
                }
            });
        }

        try
        {
            await viewModel.StartAsync(options.LibraryPath).ConfigureAwait(true);
        }
        finally
        {
            libraryOpened.TrySetResult();
        }

        if (options.RevealPath is { } reveal)
        {
            await viewModel.RevealFileAsync(reveal).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// T134: Pearl is closing (Exit, the setting, Windows ending the session): a second start or "Open in Pearl" is no
    /// longer taken (it waits and starts its own Pearl after this one), and nothing touches the closed window.
    /// </summary>
    private void StopTakingHandOvers()
    {
        mainWindowClosing = true;
        showSignal?.Dispose();
        showSignal = null;
        mainChannel?.StopServing();
    }

    /// <summary>The window comes back from the tray (or to the front) where the person left it.</summary>
    private void OpenMainWindow(Window window)
    {
        if (mainWindowClosing || exitStarted)
        {
            // A request that was already on its way when Pearl began closing (T134: Window.Show on a closed window).
            PearlLog.Info("start", "Asked to show the window while Pearl was closing: ignored.");
            return;
        }

        if (tray is { } controller)
        {
            controller.Open();
        }
        else
        {
            QuickView.WindowActivation.BringToFront(window);
        }
    }

    /// <summary>
    /// Windows ends the session: the exit runs now, with the dispatcher pumping, for at most 4 s (Windows shows "Pearl is
    /// preventing shutdown" after about 5). The window's Closed then has nothing left to do.
    /// </summary>
    private void ExitForSessionEnd(LibraryShellViewModel viewModel, ReasonSessionEnding reason)
    {
        if (exitStarted)
        {
            return;
        }

        exitStarted = true;
        StopTakingHandOvers();
        var why = SessionEndReason(reason);
        PearlLog.Info("start", $"Windows is ending the session ({why}): Pearl Photos closes.");
        viewModel.NoteClosing(why);
        tray?.ExitForSessionEnd();
        tray?.Dispose();
        tray = null;
        var exit = viewModel.ExitAsync(sessionEnding: true);
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = exit.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        var limit = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(4), System.Windows.Threading.DispatcherPriority.Send, (_, _) => frame.Continue = false, Dispatcher);
        limit.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        limit.Stop();
        // T132: the library's session is marked closed now: Windows may end the process before OnExit runs, and the next
        // start then took it for a crash ("previous session ended Abnormal").
        PearlPhotos.Storage.LibrarySessionRegistry.CloseAll();
        PearlLog.Info("start", exit.IsCompleted ? "Closed for the end of the session." : "Closed for the end of the session (some work cut short).");
        PearlLog.Flush();
    }

    /// <summary>
    /// T137: who ends the session. An installer (Inno Setup's "close applications", Windows' Restart Manager) asks with the
    /// same message as a shutdown, while Windows itself is not shutting down.
    /// </summary>
    internal static string SessionEndReason(ReasonSessionEnding reason)
        => reason == ReasonSessionEnding.Logoff
            ? "the person signs out"
            : GetSystemMetrics(SmShuttingDown) != 0
                ? "Windows shuts down or restarts"
                : "an installer or update asks Pearl to close (Restart Manager)";

    private const int SmShuttingDown = 0x2000;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private static void OpenWindowsSettingsPage(string uri)
        => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();

    private static bool AskToOpenPhotos()
    {
        var window = new PearlDialogWindow(OpenPhotosQuestion());
        PearlDialogScrim.ShowModal(window);
        return window.Confirmed;
    }

    /// <summary>The first-run question's words (T110).</summary>
    internal static PearlDialogViewModel OpenPhotosQuestion()
        => new(
            OpenPhotosWithPearl.Title,
            OpenPhotosWithPearl.Message,
            OpenPhotosWithPearl.YesText,
            ConfirmationKind.Normal,
            PearlIconKind.Photos,
            cancelText: OpenPhotosWithPearl.NotNowText);

    protected override void OnExit(ExitEventArgs e)
    {
        // Records a normal close for the open library, so the next start does not treat this session as a crash.
        PearlPhotos.Storage.LibrarySessionRegistry.CloseAll();
        tray?.Dispose();
        showSignal?.Dispose();
        mainChannel?.Dispose();
        PearlLog.Info("start", $"Pearl Photos closed (exit code {e.ApplicationExitCode}).");
        if (installerAfterExit is { } installer)
        {
            try
            {
                UpdateInstaller.Start(installer);
                PearlLog.Info("update", $"The installer {System.IO.Path.GetFileName(installer)} was started.");
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                PearlLog.Warning("update", $"The installer {installer} could not be started.", ex);
            }
        }

        PearlLog.Flush();
        base.OnExit(e);
    }

    private static void RegisterExceptionLogging()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                DesktopCrashLogger.Write(DiagnosticEventCodes.DesktopUnhandledException, exception);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            DesktopCrashLogger.Write(DiagnosticEventCodes.DesktopUnobservedTaskException, args.Exception);
            args.SetObserved();
        };
    }

    private static void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        var app = Current as App;
        var logPath = DesktopCrashLogger.Write(DiagnosticEventCodes.DesktopDispatcherUnhandledException, e.Exception);
        if (app?.isSmokeExitMode == true)
        {
            Console.Error.WriteLine($"Desktop smoke failed: {e.Exception}");
            if (logPath is not null)
            {
                Console.Error.WriteLine($"Crash log: {logPath}");
            }

            e.Handled = true;
            app.Shutdown(1);
            return;
        }

        e.Handled = true;
        // In Pearl's own dialog once the theme is there (T66); a failure before it falls back to Windows' message box.
        if (app?.TryFindResource("SurfaceBrush") is not null && app.TryFindResource("PearlFontFamily") is not null)
        {
            try
            {
                var window = new PearlDialogWindow(CrashDialog(logPath));
                PearlDialogScrim.ShowModal(window);
                if (window.Confirmed)
                {
                    OpenCrashLogFolder(logPath);
                }

                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Windows.Markup.XamlParseException or ResourceReferenceKeyNotFoundException)
            {
                // The dialog itself could not be shown: Windows' message box says it instead.
            }
        }

        MessageBox.Show(
            logPath is null
                ? Strings.Shell_CrashBoxNoLog
                : PearlText.Format(Strings.Shell_CrashBoxWithLog, logPath),
            "Pearl Photos",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    /// <summary>The crash dialog's words (T66): what happened, where the log is, the way to it, and Close.</summary>
    internal static PearlDialogViewModel CrashDialog(string? logPath)
        => new(
            Strings.Shell_CrashTitle,
            logPath is null
                ? Strings.Shell_CrashNoLogMessage
                : Strings.Shell_CrashLogMessage,
            Strings.Shell_CrashOpenFolder,
            ConfirmationKind.Info,
            PearlIconKind.Warning,
            logPath is null ? null : [new ConfirmationLine(PearlIconKind.File, Path.GetFileName(logPath), logPath)]);

    /// <summary>Explorer, at the crash log (or the folder crash logs go to, when none could be written).</summary>
    private static void OpenCrashLogFolder(string? logPath)
    {
        try
        {
            var start = logPath is not null && File.Exists(logPath)
                ? new System.Diagnostics.ProcessStartInfo(WindowsExplorer.ExecutablePath, $"/select,\"{logPath}\"")
                : new System.Diagnostics.ProcessStartInfo(
                    WindowsExplorer.ExecutablePath,
                    $"\"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PearlPhotos", "Logs", "DesktopCrashes")}\"");
            using var _ = System.Diagnostics.Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Explorer could not be started: the log stays where it is.
        }
    }
}
