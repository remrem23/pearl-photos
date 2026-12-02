using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Core;
using PearlPhotos.Desktop.Views;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// T199, developer only (<c>--places-benchmark &lt;folder&gt;</c>): the "Places" map measured inside Pearl's own window,
/// on a synthetic library made under %TEMP% (or <c>--library</c> under %TEMP%), with Pearl's settings in a file of its
/// own (PEARL_PHOTOS_SETTINGS_PATH is required: the person's settings are never used). Writes places-benchmark.json and
/// pictures of the page into the folder:
/// <list type="bullet">
/// <item>time from choosing the page to the map with its 100 000 trial points, three opens (the first one cold);</item>
/// <item>memory of Pearl and of WebView2's processes before the map, with it, and after leaving the page;</item>
/// <item>frames per second while the map moves as a mouse would move it (flat and globe).</item>
/// </list>
/// </summary>
public static class PlacesBenchmarkRunner
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    public static async Task<int> RunAsync(DesktopStartupOptions options, string outputFolder)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppSettingsService.SettingsPathEnvironmentVariable)))
        {
            Console.WriteLine("Places benchmark: set PEARL_PHOTOS_SETTINGS_PATH to a settings file of its own (the person's settings are never used).");
            return 2;
        }

        var temp = Path.GetFullPath(Path.GetTempPath());
        var library = options.LibraryPath is { Length: > 0 } given ? Path.GetFullPath(given) : Path.Combine(temp, "pearl-places-benchmark", "Library");
        if (!library.StartsWith(temp, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Places benchmark: the library must be under %TEMP%.");
            return 2;
        }

        Directory.CreateDirectory(outputFolder);
        var shots = Path.Combine(outputFolder, "shots");
        Directory.CreateDirectory(shots);
        if (!Directory.Exists(library) || !Directory.EnumerateFileSystemEntries(library).Any())
        {
            Directory.CreateDirectory(library);
            await new SyntheticLibraryBuilder().CreateAsync(library, 2_000).ConfigureAwait(true);
        }

        var viewModel = new LibraryShellViewModel { EnableBackgroundWork = true };
        var window = new MainWindow { DataContext = viewModel, Width = 1600, Height = 1000, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
        Application.Current.MainWindow = window;
        var rendered = new TaskCompletionSource();
        window.ContentRendered += (_, _) => rendered.TrySetResult();
        window.Show();
        await rendered.Task.WaitAsync(StepTimeout).ConfigureAwait(true);
        await viewModel.StartAsync(library).ConfigureAwait(true);
        viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
        await Task.Delay(4000).ConfigureAwait(true);
        var map = window.PlacesPage;
        var report = new Dictionary<string, object?>
        {
            ["machine"] = $"{Environment.MachineName}, {Environment.ProcessorCount} logical CPUs",
            ["window"] = $"{window.ActualWidth:0} × {window.ActualHeight:0} (DPI scale {VisualTreeHelper.GetDpi(window).DpiScaleX:0.##})",
            ["library"] = $"{viewModel.PhotoTimelineTotalCount} synthetic photos",
            ["before"] = await MemoryAsync(null).ConfigureAwait(true)
        };

        var opens = new List<object>();
        var afters = new List<object>();
        for (var round = 1; round <= 3; round++)
        {
            var clock = Stopwatch.StartNew();
            viewModel.NavigateToPage(LibraryShellViewModel.PlacesPage);
            var timings = await map.MapReady.WaitAsync(StepTimeout).ConfigureAwait(true);
            var toMap = clock.Elapsed.TotalMilliseconds;
            await Task.Delay(2500).ConfigureAwait(true);
            var withMap = await MemoryAsync(map).ConfigureAwait(true);
            var browserIds = withMap.ProcessIds;
            opens.Add(new { round, msFromChoosingThePage = Math.Round(toMap), timings, memoryWithMap = withMap, requests = new { map.Requests.Served, map.Requests.Refused },
                networkConnections = await ConnectionsAsync([.. browserIds, Environment.ProcessId]).ConfigureAwait(true) });
            if (round == 3)
            {
                report["frames"] = await map.RunBenchmarkAsync().WaitAsync(TimeSpan.FromMinutes(3)).ConfigureAwait(true);
                report["memoryAfterMoving"] = await MemoryAsync(map).ConfigureAwait(true);
                report["networkConnectionsAfterMoving"] = await ConnectionsAsync([.. (await MemoryAsync(map).ConfigureAwait(true)).ProcessIds, Environment.ProcessId]).ConfigureAwait(true);
                await ShootAsync(window, map, shots).ConfigureAwait(true);
            }

            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            var gone = Stopwatch.StartNew();
            while (browserIds.Any(IsRunning) && gone.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(100).ConfigureAwait(true);
            }

            var exitedMs = gone.Elapsed.TotalMilliseconds;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(3000).ConfigureAwait(true);
            afters.Add(new { round, browserProcessesStillRunning = browserIds.Count(IsRunning), msUntilTheyExited = Math.Round(exitedMs), memory = await MemoryAsync(null).ConfigureAwait(true) });
        }

        report["opens"] = opens;
        report["afterLeaving"] = afters;
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        await File.WriteAllTextAsync(Path.Combine(outputFolder, "places-benchmark.json"), json).ConfigureAwait(true);
        Console.WriteLine(json);
        window.Close();
        await viewModel.ShutdownAsync().ConfigureAwait(true);
        return 0;
    }

    private sealed record Memory(long PearlWorkingSetMB, long PearlPrivateMB, long PearlManagedMB, long WebViewWorkingSetMB, long WebViewPrivateMB, long TotalWorkingSetMB, IReadOnlyList<string> WebViewProcesses)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public IReadOnlyList<int> ProcessIds { get; init; } = [];
    }

    private static async Task<Memory> MemoryAsync(PlacesMapView? map)
    {
        long webWs = 0, webPrivate = 0;
        var names = new List<string>();
        var ids = new List<int>();
        if (map?.Environment is { } environment)
        {
            foreach (var info in await environment.GetProcessExtendedInfosAsync().ConfigureAwait(true))
            {
                try
                {
                    using var process = Process.GetProcessById(info.ProcessInfo.ProcessId);
                    webWs += process.WorkingSet64;
                    webPrivate += process.PrivateMemorySize64;
                    ids.Add(process.Id);
                    names.Add($"{info.ProcessInfo.Kind} {process.WorkingSet64 / 1048576} MB (pid {process.Id})");
                }
                catch (ArgumentException)
                {
                    // Ended meanwhile.
                }
            }
        }

        using var self = Process.GetCurrentProcess();
        self.Refresh();
        return new Memory(self.WorkingSet64 / 1048576, self.PrivateMemorySize64 / 1048576, GC.GetTotalMemory(false) / 1048576,
            webWs / 1048576, webPrivate / 1048576, (self.WorkingSet64 + webWs) / 1048576, names) { ProcessIds = ids };
    }

    /// <summary>TCP connections of these processes now (netstat -ano), other than to this computer itself.</summary>
    private static async Task<IReadOnlyList<string>> ConnectionsAsync(IReadOnlyCollection<int> processIds)
    {
        var start = new ProcessStartInfo("netstat", "-ano -p TCP") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var netstat = Process.Start(start)!;
        var output = await netstat.StandardOutput.ReadToEndAsync().ConfigureAwait(true);
        await netstat.WaitForExitAsync().ConfigureAwait(true);
        var ids = processIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 5 && parts[0] == "TCP" && ids.Contains(parts[4]))
            .Where(parts => !parts[2].StartsWith("127.", StringComparison.Ordinal) && !parts[2].StartsWith("[::1]", StringComparison.Ordinal)
                            && !parts[2].StartsWith("0.0.0.0", StringComparison.Ordinal) && !parts[2].StartsWith("[::]", StringComparison.Ordinal))
            .Select(parts => $"{parts[1]} -> {parts[2]} {parts[3]} (pid {parts[4]})")
            .ToList();
    }

    private static bool IsRunning(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Pictures of the page as it looks: Pearl's window, with the map (drawn by WebView2 itself) in its place.</summary>
    private static async Task ShootAsync(MainWindow window, PlacesMapView map, string folder)
    {
        // T203: more views, PEARL_PLACES_EXTRA_VIEWS="name:lon,lat,zoom;..." (a country map's streets, for example).
        foreach (var view in (Environment.GetEnvironmentVariable("PEARL_PLACES_EXTRA_VIEWS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = view.Split(':', 2);
            var numbers = parts.Length == 2 ? parts[1].Split(',').Select(text => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture)).ToArray() : [];
            if (numbers.Length == 3)
            {
                await map.ShowViewAsync(numbers[0], numbers[1], numbers[2], globe: false).WaitAsync(StepTimeout).ConfigureAwait(true);
                await SaveAsync(window, map, Path.Combine(folder, $"places-{parts[0]}.png")).ConfigureAwait(true);
            }
        }

        await map.ShowViewAsync(10, 28, 1.5, globe: false).WaitAsync(StepTimeout).ConfigureAwait(true);
        await SaveAsync(window, map, Path.Combine(folder, "places-world-light.png")).ConfigureAwait(true);
        await map.ShowViewAsync(10, 48, 4.2, globe: false).WaitAsync(StepTimeout).ConfigureAwait(true);
        await SaveAsync(window, map, Path.Combine(folder, "places-europe-light.png")).ConfigureAwait(true);
        await map.ShowViewAsync(20, 30, 1.8, globe: true).WaitAsync(StepTimeout).ConfigureAwait(true);
        await SaveAsync(window, map, Path.Combine(folder, "places-globe-light.png")).ConfigureAwait(true);
        if (ThemeManager.Current is { } themes)
        {
            var before = themes.Choice;
            themes.Apply(AppTheme.Dark);
            await Task.Delay(800).ConfigureAwait(true);
            await map.ShowViewAsync(10, 28, 1.5, globe: false).WaitAsync(StepTimeout).ConfigureAwait(true);
            await SaveAsync(window, map, Path.Combine(folder, "places-world-dark.png")).ConfigureAwait(true);
            themes.Apply(before);
            await Task.Delay(800).ConfigureAwait(true);
        }
    }

    private static async Task SaveAsync(MainWindow window, PlacesMapView map, string file)
    {
        await Task.Delay(400).ConfigureAwait(true);
        if (map.Core is not { } core || map.WebView is not { } view)
        {
            return;
        }

        using var preview = new MemoryStream();
        await core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, preview).ConfigureAwait(true);
        preview.Position = 0;
        var mapImage = BitmapFrame.Create(preview, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var dpi = VisualTreeHelper.GetDpi(window);
        var content = (FrameworkElement)window.Content;
        var width = (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY);
        var page = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        page.Render(content);
        var at = view.TransformToAncestor(content).Transform(new Point(0, 0));
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawImage(page, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            context.DrawImage(mapImage, new Rect(at.X, at.Y, view.ActualWidth, view.ActualHeight));
        }

        var picture = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        picture.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        await using var output = File.Create(file);
        encoder.Save(output);
    }
}
