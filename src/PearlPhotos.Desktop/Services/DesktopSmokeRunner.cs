using PearlPhotos.Core;
using PearlPhotos.Storage;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PearlPhotos.Desktop;

public static class DesktopSmokeRunner
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        var options = DesktopStartupOptions.Parse(args);
        var screens = ReadOption(args, "--smoke-screens");
        if (screens is not null && !string.IsNullOrWhiteSpace(options.LibraryPath))
        {
            return await ScreensAsync(options.LibraryPath, screens).ConfigureAwait(true);
        }

        VerifyMainWindowXamlLoads();

        if (string.IsNullOrWhiteSpace(options.LibraryPath))
        {
            var viewModel = new LibraryShellViewModel();
            await viewModel.StartAsync(null, cancellationToken).ConfigureAwait(false);
            Console.WriteLine(viewModel.IsOnboardingVisible
                ? "Desktop smoke onboarding state: Onboarding required"
                : "Desktop smoke onboarding state: Welcome");
            Console.WriteLine($"Current library: {viewModel.CurrentLibraryPath ?? "-"}");
            return 0;
        }

        var coordinator = new DesktopLibraryCoordinator();
        LibraryPaths paths;
        try
        {
            paths = await coordinator.OpenOrCreateLibraryAsync(options.LibraryPath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (LibraryLockException ex)
        {
            Console.Error.WriteLine($"Desktop smoke library lock status: {ex.Message}");
            return 1;
        }

        var summary = await coordinator.GetSummaryAsync(paths, cancellationToken).ConfigureAwait(false);
        var timeline = await coordinator.GetTimelineAsync(
            paths,
            new LibraryCatalogQuery(Limit: 200),
            cancellationToken).ConfigureAwait(false);

        Console.WriteLine($"Desktop smoke loaded library: {paths.Root}");
        Console.WriteLine("Dashboard state: Library dashboard loaded");
        Console.WriteLine($"Asset count: {summary.TotalAssets}");
        Console.WriteLine($"Timeline group count: {timeline.Count}");
        var firstAsset = timeline.SelectMany(group => group.Items).FirstOrDefault();
        if (firstAsset is not null)
        {
            var details = await coordinator.GetAssetDetailsAsync(paths, firstAsset.AssetId, cancellationToken)
                .ConfigureAwait(false);
            Console.WriteLine($"First asset details loaded: {details?.OriginalFilename ?? "-"}");
            var viewerAsset = await coordinator.GetViewerAssetAsync(paths, firstAsset.AssetId, cancellationToken)
                .ConfigureAwait(false);
            Console.WriteLine($"First viewer mode: {viewerAsset?.ViewerMode.ToString() ?? "-"}");
        }

        return 0;
    }

    /// <summary>
    /// T12, --smoke-exit --library L --smoke-screens D: the real window opens library L as at a normal start and is saved
    /// to D\1-open.png. On the recovery screen it then does what "Restore latest backup" does and saves D\2-after-restore.png; with a library open, Settings is saved as D\3-settings.png.
    /// What the window says is printed. For checking a release package with a test library; nothing is clicked.
    /// </summary>
    private static async Task<int> ScreensAsync(string libraryPath, string folder)
    {
        Directory.CreateDirectory(folder);
        var viewModel = new LibraryShellViewModel();
        var window = new MainWindow { DataContext = viewModel, Width = 1280, Height = 860, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        window.Show();
        try
        {
            await viewModel.StartAsync(libraryPath).ConfigureAwait(true);
            await SettleAsync(window).ConfigureAwait(true);
            Save(window, Path.Combine(folder, "1-open.png"));
            Describe(viewModel, "Opened");
            if (viewModel.IsRecoveryVisible)
            {
                await ((AsyncRelayCommand)viewModel.TryLatestBackupCommand).ExecuteAsync().ConfigureAwait(true);
                await SettleAsync(window).ConfigureAwait(true);
                Save(window, Path.Combine(folder, "2-after-restore.png"));
                Describe(viewModel, "After restore");
            }

            if (viewModel.HasLibrary)
            {
                // Settings → General shows the version and channel ("0.9.0 Beta 1", T10).
                viewModel.NavigateToPage(LibraryShellViewModel.SettingsPage);
                await SettleAsync(window).ConfigureAwait(true);
                Save(window, Path.Combine(folder, "3-settings.png"));
                Console.WriteLine($"Settings version: {viewModel.AppVersion}");
            }

            return 0;
        }
        finally
        {
            await viewModel.ShutdownAsync().ConfigureAwait(true);
            window.Close();
        }
    }

    private static void Describe(LibraryShellViewModel viewModel, string when)
    {
        var screen = viewModel.IsRecoveryVisible ? "recovery screen" : viewModel.HasLibrary ? "library" : viewModel.IsOnboardingVisible ? "first run" : "no library";
        Console.WriteLine($"{when}: {screen}; library: {viewModel.CurrentLibraryPath ?? "-"}");
        if (viewModel.IsRecoveryVisible)
        {
            Console.WriteLine($"  {viewModel.RecoveryTitle}");
            Console.WriteLine($"  {viewModel.RecoveryReason}");
        }

        if (!string.IsNullOrWhiteSpace(viewModel.NoticeText))
        {
            Console.WriteLine($"  Notice: {viewModel.NoticeText}");
        }

        Console.WriteLine($"  Status: {viewModel.StatusMessage}");
        if (!string.IsNullOrWhiteSpace(viewModel.RecoveryResult))
        {
            Console.WriteLine($"  Recovery result: {viewModel.RecoveryResult.Replace(Environment.NewLine, " ")}");
        }
    }

    private static async Task SettleAsync(Window window)
    {
        await Task.Delay(800).ConfigureAwait(true);
        var idle = window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
        await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(true);
    }

    private static void Save(Window window, string path)
    {
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)content.ActualWidth), Math.Max(1, (int)content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        Console.WriteLine($"Screen saved: {path}");
    }

    private static string? ReadOption(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static void VerifyMainWindowXamlLoads()
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA || Application.Current is null)
        {
            return;
        }

        var window = new MainWindow
        {
            DataContext = new LibraryShellViewModel()
        };
        window.Close();
    }
}
