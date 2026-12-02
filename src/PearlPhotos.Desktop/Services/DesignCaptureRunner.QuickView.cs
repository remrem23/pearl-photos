using System.IO;
using System.Windows;
using PearlPhotos.Core;
using PearlPhotos.Desktop.QuickView;

namespace PearlPhotos.Desktop;

public static partial class DesignCaptureRunner
{
    /// <summary>
    /// The quick viewer (T57a, T57b, -Only quickview): a photo of the capture library's own originals with the panel (in
    /// the library), the same photo once the panel has gone, zoomed to 200 %, the info card; then, in a folder of copies
    /// of the samples beside the library, a video on its first frame, a Live Photo, and a file that is not there; and
    /// Settings → General. Only read: the quick viewer never writes, and the registration is in memory (T57a).
    /// </summary>
    private static async Task CaptureQuickViewAsync(MainWindow mainWindow, LibraryShellViewModel shell, string libraryPath, string outputDirectory)
    {
        // A photo of the library (not in Trash), the same in every theme: the first by its own name.
        var photo = (await new PearlPhotos.Storage.AssetRepository(LibraryPaths.FromRoot(libraryPath)).ListAsync().ConfigureAwait(true))
            .Where(asset => asset.MediaType == MediaType.Photo && !asset.IsDeleted && asset.OriginalFilename.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
            .OrderBy(asset => asset.OriginalFilename, StringComparer.OrdinalIgnoreCase)
            .Select(asset => Path.Combine(libraryPath, asset.LibraryPath.Replace('/', Path.DirectorySeparatorChar)))
            .Skip(3)
            .FirstOrDefault(File.Exists);
        if (photo is null)
        {
            Console.WriteLine("Design capture skipped the quick viewer: no photo in the capture library.");
            return;
        }

        var viewModel = new QuickViewViewModel(_ => { }, (file, token) => LibraryFileLookup.FindAsync(libraryPath, file, token));
        var window = new QuickViewWindow
        {
            DataContext = viewModel,
            Width = CaptureWidth,
            Height = CaptureHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            ShowActivated = false,
            IgnoresPointer = true
        };
        window.Show();

        // The pointer is parked outside so that it never wakes the panel by itself; the panel's fade takes a quarter of a second.
        async Task SaveAsync(string name)
        {
            ParkPointerOutside(window);
            await Task.Delay(500).ConfigureAwait(true);
            Save(window, Path.Combine(outputDirectory, $"quickview-{name}.png"));
            Console.WriteLine($"Design capture saved: quickview-{name}.png  '{viewModel.Title}' {viewModel.PositionText}, zoom {viewModel.ZoomLabel}, "
                + $"panel {viewModel.IsChromeVisible}, library '{viewModel.LibraryText}', video {viewModel.IsVideo}, live {viewModel.IsLivePhoto}, error '{viewModel.ErrorTitle}'");
        }

        // Awake "an hour ahead" keeps the panel for the shots; resting is then judged from two hours ahead.
        void Rest() => viewModel.UpdateChromeIdle(DateTime.UtcNow + TimeSpan.FromHours(2), isPointerOverChrome: false);

        void Wake() => viewModel.WakeChrome(DateTime.UtcNow + TimeSpan.FromHours(1));

        try
        {
            viewModel.Open(photo);
            await WaitForQuickViewAsync(() => viewModel.ImageSource is not null && viewModel.IsFolderListed && viewModel.LibraryText.Length > 0).ConfigureAwait(true);
            await WaitForQuickViewAsync(() => viewModel.StripItems.Take(8).All(item => item.HasThumbnail || item.IsVideo)).ConfigureAwait(true);
            Wake();
            await SaveAsync("photo").ConfigureAwait(true);

            ParkPointerOutside(window);
            await Task.Delay(300).ConfigureAwait(true);
            Rest();
            await SaveAsync("photo-no-panel").ConfigureAwait(true);

            Wake();
            viewModel.ZoomBy(2.0 / viewModel.ZoomScale);
            await WaitForQuickViewAsync(() => viewModel.IsFullResolution).ConfigureAwait(true);
            await SaveAsync("zoom-200").ConfigureAwait(true);
            viewModel.ZoomToFit();

            viewModel.IsInfoOpen = true;
            await WaitForQuickViewAsync(() => true).ConfigureAwait(true);
            await SaveAsync("info").ConfigureAwait(true);
            viewModel.IsInfoOpen = false;

            // The folder of copies made by the capture script (scripts/capture-design.ps1 -Only quickview).
            if (DesignCaptureLibrary.TryGetWorkRoot(libraryPath) is { } workRoot && Directory.Exists(Path.Combine(workRoot, "Quick viewer")))
            {
                var folder = Path.Combine(workRoot, "Quick viewer");
                var video = Path.Combine(folder, "IMG_0274.MOV");
                if (File.Exists(video))
                {
                    viewModel.Open(video);
                    await WaitForQuickViewAsync(() => viewModel.VideoFrameWidth > 300 && viewModel.VideoDuration > TimeSpan.Zero).ConfigureAwait(true);
                    await Task.Delay(600).ConfigureAwait(true);
                    Wake();
                    await SaveAsync("video").ConfigureAwait(true);
                }

                var live = Path.Combine(folder, "IMG_2024_0501_175942.JPG");
                viewModel.Open(live);
                await WaitForQuickViewAsync(() => viewModel.ImageSource is not null && viewModel.IsFolderListed && viewModel.IsLivePhoto).ConfigureAwait(true);
                await WaitForQuickViewAsync(() => viewModel.StripItems.All(item => item.HasThumbnail || item.IsVideo)).ConfigureAwait(true);
                Wake();
                await SaveAsync("live-photo").ConfigureAwait(true);

                viewModel.Open(Path.Combine(folder, "IMG_9999 (moved away).jpg"));
                await WaitForQuickViewAsync(() => viewModel.HasError).ConfigureAwait(true);
                await SaveAsync("missing").ConfigureAwait(true);
            }
        }
        finally
        {
            window.Close();
        }

        shell.NavigateToPage(LibraryShellViewModel.SettingsPage);
        shell.SettingsSectionCommand.Execute(LibraryShellViewModel.SettingsGeneralSection);
        await WaitForIdleAsync(shell).ConfigureAwait(true);
        Save(mainWindow, Path.Combine(outputDirectory, "quickview-settings-general.png"));
        Console.WriteLine($"Design capture saved: quickview-settings-general.png  '{shell.OpenWithStatusText}'");
    }

    private static async Task WaitForQuickViewAsync(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!ready() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50).ConfigureAwait(true);
        }

        await Task.Delay(300).ConfigureAwait(true);
        await System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }
}
