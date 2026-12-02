using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// The quick viewer's process (D21, T57a): Pearl started with a file shows that file and nothing else. No main window,
/// no first-run steps, no library chosen or opened; the library is only read to answer "is it in the library?". One
/// quick viewer process per user: a second double click hands its file to the open one (<see cref="PathChannel"/>),
/// which shows it in a window of its own (T124, <see cref="QuickViewWindows"/>).
/// </summary>
public static class QuickViewHost
{
    /// <summary>Developer timing (scripts): the milliseconds from the process start to the first photo on screen are written here.</summary>
    public const string TimingEnvironmentVariable = "PEARL_PHOTOS_QUICKVIEW_TIMING";

    private static PathChannel? channel;

    /// <summary>
    /// Hands <paramref name="path"/> to the quick viewer already open, if there is one. True when it took the file
    /// (this process then just ends); false when this process is the quick viewer.
    /// </summary>
    public static bool TryHandOver(string path)
    {
        channel = PathChannel.Acquire(PathChannel.NameFor(PathChannel.QuickViewName));
        if (channel.IsOwner)
        {
            return false;
        }

        if (PathChannel.TrySend(PathChannel.NameFor(PathChannel.QuickViewName), path, TimeSpan.FromSeconds(3)))
        {
            channel.Dispose();
            channel = null;
            return true;
        }

        // The open one did not answer (it is closing): this process shows the file itself.
        return false;
    }

    /// <summary>
    /// Starts decoding the first photo at once, while WPF loads its theme and builds the window: the two take about
    /// as long, so the photo is ready when the window first draws. Null for a file the viewer will not decode.
    /// </summary>
    public static Task<ViewerImage>? StartDecoding(string path)
    {
        if (QuickViewFormats.Kind(path) != QuickViewKind.Photo)
        {
            return null;
        }

        var limit = PrimaryScreenPixelLimit();
        var decode = Task.Run(() => QuickViewImageLoader.Load(path, limit));
        // A failure is reported by the viewer when it awaits the decode; never as an unobserved task.
        _ = decode.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        return decode;
    }

    public static void Show(Application application, string path, AppSettings settings, Task<ViewerImage>? startedDecode = null)
    {
        var libraryRoot = settings.LastLibraryPath;
        var set = new QuickViewWindows(
            () => new QuickViewWindow
            {
                DataContext = new QuickViewViewModel(
                    OpenInPearl,
                    string.IsNullOrWhiteSpace(libraryRoot) ? null : (file, cancellationToken) => LibraryFileLookup.FindAsync(libraryRoot, file, cancellationToken))
            },
            // Where it was last closed, its size, maximized or full screen: kept with the app's settings, never in a
            // library (T57b). With several windows, the one closed last.
            closing: window => SavePlacement(window.Placement),
            lastClosed: () =>
            {
                channel?.Dispose();
                channel = null;
                application.Shutdown();
            });

        var first = set.Show(path, settings.QuickViewerWindow, (window, viewModel) =>
        {
            viewModel.DisplayPixelLimit = ScreenPixelLimit(window);
            if (startedDecode is not null)
            {
                viewModel.StartedDecode = (path, startedDecode);
            }

            if (Environment.GetEnvironmentVariable(TimingEnvironmentVariable) is { Length: > 0 } timingFile)
            {
                viewModel.FirstImageShown += (_, _) => ReportFirstFrame(window, timingFile);
            }
        });
        application.MainWindow = first;
        if (channel is { IsOwner: true } owned)
        {
            // Each file handed over (a double click, each file of "Open with") gets its own window (T124).
            owned.Serve(received => first.Dispatcher.BeginInvoke(() =>
            {
                var window = set.Show(received, settings.QuickViewerWindow, (shown, viewModel) => viewModel.DisplayPixelLimit = ScreenPixelLimit(shown));
                window.BringToFront();
            }));
        }
    }

    /// <summary>
    /// "Open in Pearl": the running main window takes the file (it finds it in its library), or a new Pearl starts
    /// with the library and does the same. The quick viewer itself never opens the library.
    /// </summary>
    public static void OpenInPearl(string path)
    {
        if (PathChannel.TrySend(PathChannel.NameFor(PathChannel.MainWindowName), path, TimeSpan.FromMilliseconds(700)))
        {
            return;
        }

        if (Environment.ProcessPath is not { } executable)
        {
            return;
        }

        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        start.ArgumentList.Add("--reveal");
        start.ArgumentList.Add(path);
        using var _ = Process.Start(start);
    }

    /// <summary>
    /// Keeps the window's place in the app's settings file (the newest one read again first: the main window may have
    /// changed others meanwhile). A settings file that cannot be written only means the next window opens centred.
    /// </summary>
    private static void SavePlacement(WindowPlacement placement)
    {
        try
        {
            Task.Run(async () =>
            {
                await new PearlPhotos.Storage.AppSettingsService().SaveQuickViewerWindowAsync(placement).ConfigureAwait(false);
            }).Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException ex) when (ex.InnerException is IOException or UnauthorizedAccessException)
        {
            // Not kept this time.
        }
    }

    /// <summary>
    /// The longest side photos are decoded at: the screen's, in pixels (1920 to 3840). A 12 MP JPEG on a 1080p screen
    /// is then decoded at half size by the JPEG decoder itself, which is what makes the first picture fast.
    /// </summary>
    internal static int ScreenPixelLimit(Window window)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var longest = Math.Max(SystemParameters.PrimaryScreenWidth * dpi.DpiScaleX, SystemParameters.PrimaryScreenHeight * dpi.DpiScaleY);
        return (int)Math.Clamp(Math.Ceiling(longest), 1920, ViewerViewModel.DisplayPixelLimit);
    }

    /// <summary>The primary screen's longest side in pixels before any window exists (Pearl is system-DPI aware).</summary>
    private static int PrimaryScreenPixelLimit()
        => Math.Clamp(Math.Max(GetSystemMetrics(0 /* SM_CXSCREEN */), GetSystemMetrics(1 /* SM_CYSCREEN */)), 1920, ViewerViewModel.DisplayPixelLimit);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>After WPF has drawn the frame with the photo: the time from the process start, then the window closes.</summary>
    private static void ReportFirstFrame(Window window, string timingFile)
    {
        void OnRendering(object? sender, EventArgs e)
        {
            CompositionTarget.Rendering -= OnRendering;
            window.Dispatcher.BeginInvoke(() =>
            {
                var elapsed = DateTime.Now - Process.GetCurrentProcess().StartTime;
                File.AppendAllText(timingFile, elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + Environment.NewLine);
                window.Close();
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        CompositionTarget.Rendering += OnRendering;
    }
}
