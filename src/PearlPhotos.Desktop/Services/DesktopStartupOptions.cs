namespace PearlPhotos.Desktop;

public sealed record DesktopStartupOptions(
    string? LibraryPath,
    bool SmokeExit,
    string? DesignCaptureDirectory = null,
    bool PerformanceRun = false,
    string? PerformanceReport = null,
    int PerformanceMinutes = 0,
    bool PerformanceAlbumEdits = false,
    bool WheelBenchmark = false,
    string? WheelBenchmarkSamples = null,
    int WheelBenchmarkPhotos = 0,
    (int Width, int Height)? WheelBenchmarkWindow = null,
    (string Ffmpeg, string Output)? WheelBenchmarkVideo = null,
    string? OpenFilePath = null,
    string? PerformanceImportFolder = null,
    bool PerformanceExtended = false,
    string? RevealPath = null,
    bool PerformanceImportDatesOnly = false,
    bool PerformanceImportListOnly = false,
    bool PerformanceImportExit = false,
    bool PerformanceScrollOnly = false,
    string? PlacesBenchmark = null)
{
    /// <summary>
    /// Started with a file (a double click in Explorer, "Open with"): only the quick viewer opens (T57a), unless the
    /// start is one of the developer runs (smoke, capture, benchmarks), which never take a file.
    /// </summary>
    public bool IsQuickView => OpenFilePath is not null && !SmokeExit && !PerformanceRun && !WheelBenchmark && DesignCaptureDirectory is null && PlacesBenchmark is null;

    public static DesktopStartupOptions Parse(IReadOnlyList<string> args)
    {
        string? libraryPath = null;
        var smokeExit = false;
        string? designCaptureDirectory = null;
        var performanceRun = false;
        string? performanceReport = null;
        var performanceMinutes = 0;
        var performanceAlbumEdits = false;
        var wheelBenchmark = false;
        string? wheelSamples = null;
        var wheelPhotos = 0;
        (int, int)? wheelWindow = null;
        (string, string)? wheelVideo = null;
        string? openFile = null;
        string? performanceImport = null;
        var performanceExtended = false;
        var performanceImportDatesOnly = false;
        var performanceImportListOnly = false;
        var performanceImportExit = false;
        var performanceScrollOnly = false;
        string? reveal = null;
        string? placesBenchmark = null;

        for (var index = 0; index < args.Count; index++)
        {
            var arg = args[index];
            if (string.Equals(arg, "--smoke-exit", StringComparison.Ordinal))
            {
                smokeExit = true;
                continue;
            }

            if (string.Equals(arg, "--library", StringComparison.Ordinal) && index + 1 < args.Count)
            {
                libraryPath = args[++index];
                continue;
            }

            if (string.Equals(arg, "--design-capture", StringComparison.Ordinal) && index + 1 < args.Count)
            {
                designCaptureDirectory = args[++index];
                continue;
            }

            if (string.Equals(arg, "--performance-run", StringComparison.Ordinal))
            {
                performanceRun = true;
                continue;
            }

            // Synthetic libraries only (qa-performance.ps1): the run also removes photos from an album and undoes it.
            if (string.Equals(arg, "--performance-album-edits", StringComparison.Ordinal))
            {
                performanceAlbumEdits = true;
                continue;
            }

            // Developer benchmark of the wheel animation (scripts/qa-wheel.ps1), on a temporary library only.
            if (string.Equals(arg, "--wheel-benchmark", StringComparison.Ordinal))
            {
                wheelBenchmark = true;
                continue;
            }

            if (string.Equals(arg, "--wheel-benchmark-prepare", StringComparison.Ordinal) && index + 2 < args.Count
                && int.TryParse(args[index + 2], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var photos))
            {
                wheelSamples = args[index + 1];
                wheelPhotos = Math.Clamp(photos, 1, 20000);
                index += 2;
                continue;
            }

            if (string.Equals(arg, "--wheel-benchmark-window", StringComparison.Ordinal) && index + 1 < args.Count)
            {
                var size = args[++index].Split('x');
                if (size.Length == 2 && int.TryParse(size[0], System.Globalization.CultureInfo.InvariantCulture, out var width)
                    && int.TryParse(size[1], System.Globalization.CultureInfo.InvariantCulture, out var height))
                {
                    wheelWindow = (width, height);
                }

                continue;
            }

            if (string.Equals(arg, "--wheel-benchmark-video", StringComparison.Ordinal) && index + 2 < args.Count)
            {
                wheelVideo = (args[index + 1], args[index + 2]);
                index += 2;
                continue;
            }

            // T07 (scripts/qa-library-large.ps1): the run first adds this folder to the (empty) library, as Add folder does,
            // and waits for its thumbnails and photo details; --performance-extended adds filters, search in Russian,
            // Select all, Duplicates, Library health and a catalog backup to the scenario.
            if (string.Equals(arg, "--performance-import", StringComparison.Ordinal) && index + 1 < args.Count)
            {
                performanceImport = args[++index];
                continue;
            }

            if (string.Equals(arg, "--performance-extended", StringComparison.Ordinal))
            {
                performanceExtended = true;
                continue;
            }

            // T87: the import waits only until every photo's details are read; thumbnails may still be running.
            if (string.Equals(arg, "--performance-import-dates-only", StringComparison.Ordinal))
            {
                performanceImportDatesOnly = true;
                continue;
            }

            // T94: only the folder walk is measured (rows in the catalog over time); the run ends when the walk does.
            if (string.Equals(arg, "--performance-import-list-only", StringComparison.Ordinal))
            {
                performanceImportListOnly = true;
                continue;
            }

            // T98: only idle scrolling in All Photos, with what UI Automation does meanwhile; then the run ends.
            if (string.Equals(arg, "--performance-scroll-only", StringComparison.Ordinal))
            {
                performanceScrollOnly = true;
                continue;
            }

            // T95: the run ends when the added folder's background work is done (no standard scenario after it).
            if (string.Equals(arg, "--performance-import-exit", StringComparison.Ordinal))
            {
                performanceImportExit = true;
                continue;
            }

            if (string.Equals(arg, "--performance-report", StringComparison.Ordinal) && index + 1 < args.Count)
            {
                performanceReport = args[++index];
                continue;
            }

            if (string.Equals(arg, "--performance-minutes", StringComparison.Ordinal) && index + 1 < args.Count
                && int.TryParse(args[++index], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var minutes))
            {
                performanceMinutes = Math.Clamp(minutes, 0, 240);
                continue;
            }

            // T199: the developer measure of the map inside Pearl (time, frames, memory before, with and after the map, pictures).
            if (string.Equals(arg, "--places-benchmark", StringComparison.Ordinal) && index + 1 < args.Count)
            {
                placesBenchmark = args[++index];
                continue;
            }

            // "Open in Pearl" from a quick viewer when no main window was running: open the library and find the file.
            if (string.Equals(arg, "--reveal", StringComparison.Ordinal) && index + 1 < args.Count)
            {
                reveal = QuickView.QuickViewPath.Normalize(args[++index]);
                continue;
            }

            // The file Windows hands over ("%1"): the first argument that is not an option. One file per start; a
            // second double click goes to the quick viewer already open (QuickView.PathChannel).
            if (openFile is null && !arg.StartsWith("--", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(arg))
            {
                openFile = QuickView.QuickViewPath.Normalize(arg) ?? arg;
            }
        }

        return new DesktopStartupOptions(libraryPath, smokeExit, designCaptureDirectory, performanceRun, performanceReport, performanceMinutes, performanceAlbumEdits,
            wheelBenchmark, wheelSamples, wheelPhotos, wheelWindow, wheelVideo, openFile, performanceImport, performanceExtended, reveal,
            performanceImportDatesOnly, performanceImportListOnly, performanceImportExit, performanceScrollOnly, placesBenchmark);
    }
}
