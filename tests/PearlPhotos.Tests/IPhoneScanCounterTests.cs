using System.Text.Json;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// "Found N…" while an iPhone scan runs (T64): the helper reports the files found so far through a file next to its
/// request, the desktop passes the count on, and a scan that keeps reporting is never taken for one that stopped
/// answering, while a scan that goes quiet is ended. The real scanner runs over the fake iPhone; only the process is
/// played by the test.
/// </summary>
[Trait("Category", "Slow")]
public sealed class IPhoneScanCounterTests
{
    private static readonly TimeSpan Stall = TimeSpan.FromMilliseconds(700);

    [Fact]
    public async Task A_long_scan_reports_a_growing_count_and_is_not_cut_off()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(60);
        phone.PerObject = TimeSpan.FromMilliseconds(40);
        var runner = new ScanningRunner(phone, library.Paths);
        var counts = new List<int>();

        // 60 files at 40 ms each: about 2.4 s, much longer than the 0.7 s the desktop waits without news.
        var result = await Service(library, runner).ScanAsync(library.Paths.Root, found: Collect(counts));

        Assert.True(result.Ok, result.ErrorMessage);
        Assert.Equal(60, result.CandidateCount);
        Assert.False(runner.WasCancelled);
        lock (counts)
        {
            Assert.True(counts.Count >= 3, $"Only {counts.Count} report(s).");
            Assert.Equal(counts.Order(), counts);
            Assert.Equal(60, counts[^1]);
        }
    }

    [Fact]
    public async Task A_scan_whose_iphone_stops_answering_is_ended_and_says_so()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(60);
        phone.PerObject = TimeSpan.FromMilliseconds(10);
        phone.HangAfterFiles = 20;
        var runner = new ScanningRunner(phone, library.Paths);
        var counts = new List<int>();
        var started = DateTime.UtcNow;

        var result = await Service(library, runner).ScanAsync(library.Paths.Root, found: Collect(counts));

        Assert.True(runner.WasCancelled);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        Assert.Equal(IPhoneWpdHelperStatuses.TimedOut, result.Status);
        Assert.Contains("stopped answering", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("Nothing was copied", result.ErrorMessage, StringComparison.Ordinal);
        lock (counts)
        {
            Assert.Equal(20, counts[^1]);
        }
    }

    [Fact]
    public async Task Stopping_a_scan_that_is_still_counting_is_a_stop_not_a_hang()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(50);
        phone.PerObject = TimeSpan.FromMilliseconds(100);
        var runner = new ScanningRunner(phone, library.Paths);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(900));

        var result = await Service(library, runner).ScanAsync(library.Paths.Root, cancellationToken: stop.Token, found: Collect([]));

        Assert.True(runner.WasCancelled);
        Assert.Equal(IPhoneWpdHelperStatuses.Cancelled, result.Status);
    }

    [Fact]
    public async Task Only_a_scan_with_a_counter_drops_the_fixed_time_limit()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(3);
        var runner = new ScanningRunner(phone, library.Paths);
        var service = Service(library, runner);

        await service.ScanAsync(library.Paths.Root);
        Assert.Null(runner.Request!.ProgressFilePath);
        Assert.Equal(900, runner.Request.Options.TimeoutSeconds);

        await service.ScanAsync(library.Paths.Root, found: Collect([]));
        Assert.True(IPhoneImportProgressFile.IsBesideRequest(runner.RequestPath!, runner.Request!.ProgressFilePath));
        Assert.True(runner.Request.Options.TimeoutSeconds >= TimeSpan.FromHours(6).TotalSeconds);
        Assert.False(File.Exists(runner.Request.ProgressFilePath));
    }

    [Fact]
    public async Task The_last_count_is_written_even_when_the_file_was_being_read_just_then()
    {
        // -Quick once ended a 60-file scan on "58" (T72): the replace was refused while the file was open for reading,
        // and the helper took that count as written. Now a count is written until it lands, the last one tried again.
        var path = Path.Combine(Path.GetTempPath(), $"pearl-scan-progress-{Guid.NewGuid():N}.json");
        var progress = new WpdOperationProgress();
        using var stop = new CancellationTokenSource();
        var reporter = IPhoneScanProgressFile.ReportAsync(path, progress, stop.Token, TimeSpan.FromMilliseconds(20));
        try
        {
            progress.FileFound();
            await Task.Delay(100);
            Assert.Equal(1, IPhoneScanProgressFile.TryRead(path)?.Found);

            // The desktop reading the file just as the helper replaces it: Windows refuses the replace while it is open.
            var blocking = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            progress.FileFound();
            progress.FileFound();
            stop.Cancel();
            await Task.Delay(120);
            await blocking.DisposeAsync();
            await reporter.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(3, IPhoneScanProgressFile.TryRead(path)?.Found);
            // The refused attempts left no temporary files beside it.
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, $"{Path.GetFileName(path)}.*.tmp"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task The_wpd_layer_counts_files_not_folders()
    {
        await using var library = await IPhoneCampaignStageATests.TestLibrary.CreateAsync();
        var phone = RealisticFakeIPhone.WithPhotos(7).AddPhotos(5, startNumber: 1, folder: "101APPLE");
        phone.Progress = new WpdOperationProgress();

        var scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(library.Paths);

        Assert.Equal(12, scan.TotalFound);
        Assert.Equal(12, phone.Progress.Snapshot().FilesFound);
    }

    private static IPhoneWpdHelperProcessService Service(IPhoneCampaignStageATests.TestLibrary library, ScanningRunner runner)
    {
        var cli = Path.Combine(library.Paths.Root, "helper", "PearlPhotos.App.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(cli)!);
        File.WriteAllText(cli, "");
        return new IPhoneWpdHelperProcessService(cli, runner, importStallTimeout: Stall);
    }

    private static IProgress<int> Collect(List<int> counts)
        => new CallbackProgress<int>(count =>
        {
            lock (counts)
            {
                counts.Add(count);
            }
        });

    /// <summary>Plays the helper process: the real scanner over the fake iPhone, reporting as the helper does.</summary>
    private sealed class ScanningRunner(RealisticFakeIPhone phone, LibraryPaths paths) : IIPhoneWpdHelperProcessRunner
    {
        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

        public IPhoneHelperScanRequest? Request { get; private set; }

        public string? RequestPath { get; private set; }

        public bool WasCancelled { get; private set; }

        public async Task<IPhoneWpdHelperRawProcessResult> RunAsync(string executablePath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            RequestPath = arguments[arguments.ToList().IndexOf("--request-file") + 1];
            Request = await IPhoneHelperScanRequestFile.ReadAsync(RequestPath, cancellationToken);
            phone.Progress = new WpdOperationProgress();
            using var reporting = new CancellationTokenSource();
            var reporter = Request.ProgressFilePath is { } progressPath
                ? IPhoneScanProgressFile.ReportAsync(progressPath, phone.Progress, reporting.Token, TimeSpan.FromMilliseconds(50))
                : Task.CompletedTask;
            IPhoneMediaScanResult scan;
            try
            {
                scan = await phone.Pipeline().Scanner.ScanFirstAvailableAsync(paths, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                WasCancelled = true;
                throw;
            }
            finally
            {
                reporting.Cancel();
                await reporter;
            }

            var result = new IPhoneWpdHelperResult(
                Ok: true, Backend: "WPD", Status: IPhoneWpdHelperStatuses.Completed, ElapsedMs: 1, DeviceCount: 1, Devices: [],
                CandidateCount: scan.TotalFound, Candidates: [], Warnings: [], ErrorCode: null, ErrorMessage: null, DiagnosticLogPath: null,
                ImportSessionId: scan.ImportSessionId);
            return new IPhoneWpdHelperRawProcessResult(0, JsonSerializer.Serialize(result, JsonOptions), "", TimedOut: false, Killed: false);
        }
    }
}
