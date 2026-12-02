using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T171 (the owner: the installer came at ~100 KB/s and could not be stopped): Cancel stops the download at once and keeps
/// what came; the next Install goes on from there with an HTTP Range request, only for the same file; a server without
/// ranges starts it over without an error; the speed and the time left are said, and "Download in browser" when it would
/// take longer than ~3 minutes; Pearl closing stops a download without a question. GitHub is a server of the test's own.
/// </summary>
public sealed class UpdateDownloadT171Tests
{
    private static readonly UpdateOffer Offer = new()
    {
        Version = "0.9.99-beta.9",
        PageUrl = "https://github.com/remrem23/pearl-photos-releases/releases/tag/v0.9.99-beta.9",
        SetupName = "PearlPhotos-0.9.99-beta.9-setup.exe",
        SetupUrl = "https://github.com/remrem23/pearl-photos-releases/releases/download/v0.9.99-beta.9/PearlPhotos-0.9.99-beta.9-setup.exe",
        SetupSha256Url = "https://github.com/remrem23/pearl-photos-releases/releases/download/v0.9.99-beta.9/PearlPhotos-0.9.99-beta.9-setup.exe.sha256"
    };

    [Fact]
    public async Task Cancel_keeps_what_came_and_the_next_Install_goes_on_from_there()
    {
        var folder = NewFolder();
        try
        {
            var server = new Server(Installer(600_000)) { ChunkDelay = TimeSpan.FromMilliseconds(20) };
            var installer = new UpdateInstaller(folder, server);
            using var stop = new CancellationTokenSource();
            var progress = new SyncProgress(value =>
            {
                if (value.Received >= 200_000)
                {
                    stop.Cancel();
                }
            });

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.DownloadAsync(Offer, progress, stop.Token));
            var partial = Path.Combine(folder, Offer.SetupName! + UpdateInstaller.PartialSuffix);
            var kept = new FileInfo(partial).Length;
            Assert.InRange(kept, 200_000, 599_999);
            Assert.True(File.Exists(partial + UpdateInstaller.AboutSuffix));

            server.ChunkDelay = TimeSpan.Zero;
            var result = await new UpdateInstaller(folder, server).DownloadAsync(Offer);

            Assert.Equal(UpdateDownloadOutcome.Ready, result.Outcome);
            var resumed = server.SetupRequests.Last();
            Assert.Equal($"bytes={kept}-", resumed.Range);
            Assert.Equal("\"v1\"", resumed.IfRange);
            Assert.Equal(server.File, await File.ReadAllBytesAsync(result.InstallerPath!));
            Assert.Equal([result.InstallerPath!], Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_server_without_ranges_a_changed_file_or_a_dropped_connection_never_end_in_an_error()
    {
        var folder = NewFolder();
        try
        {
            // The connection drops halfway: Failed (said in words on the strip), what came is kept.
            var server = new Server(Installer(300_000)) { DropAfter = 120_000 };
            var first = await new UpdateInstaller(folder, server).DownloadAsync(Offer);
            Assert.Equal(UpdateDownloadOutcome.Failed, first.Outcome);
            var partial = Path.Combine(folder, Offer.SetupName! + UpdateInstaller.PartialSuffix);
            Assert.True(new FileInfo(partial).Length > 0);

            // A server that ignores Range sends the whole file: it starts over, no error.
            server.DropAfter = null;
            server.SupportsRange = false;
            var whole = await new UpdateInstaller(folder, server).DownloadAsync(Offer);
            Assert.Equal(UpdateDownloadOutcome.Ready, whole.Outcome);
            Assert.NotNull(server.SetupRequests.Last().Range);
            Assert.Equal(server.File, await File.ReadAllBytesAsync(whole.InstallerPath!));

            // An unfinished download of a file that changed on the server (another SHA-256) is not resumed.
            File.Delete(whole.InstallerPath!);
            server.DropAfter = 100_000;
            server.SupportsRange = true;
            await new UpdateInstaller(folder, server).DownloadAsync(Offer);
            server.DropAfter = null;
            server.Replace(Installer(250_000, seed: 7));
            var changed = await new UpdateInstaller(folder, server).DownloadAsync(Offer);
            Assert.Equal(UpdateDownloadOutcome.Ready, changed.Outcome);
            Assert.Null(server.SetupRequests.Last().Range);
            Assert.Equal(server.File, await File.ReadAllBytesAsync(changed.InstallerPath!));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_strip_says_the_speed_and_the_time_left_and_offers_the_browser_when_it_is_slow()
    {
        var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(NewFolder(), "settings.json")));
        var speed = new UpdateDownloadSpeed();
        long total = 100L * 1024 * 1024;

        // The first two seconds: no pace yet.
        speed.Add(TimeSpan.FromSeconds(0), 0);
        speed.Add(TimeSpan.FromSeconds(1), 100 * 1024);
        viewModel.ShowUpdateDownload(100 * 1024, total, speed);
        Assert.StartsWith("Downloading… 100.0 KB of 100.0 MB", viewModel.UpdateDownloadText, StringComparison.Ordinal);
        Assert.DoesNotContain("/s", viewModel.UpdateDownloadText, StringComparison.Ordinal);
        Assert.False(viewModel.IsUpdateDownloadSlow);

        // ~100 KB/s, as the owner had it: about 17 minutes left, slow.
        for (var second = 2; second <= 6; second++)
        {
            speed.Add(TimeSpan.FromSeconds(second), second * 100 * 1024);
        }

        viewModel.ShowUpdateDownload(600 * 1024, total, speed);
        Assert.Equal("Downloading… 600.0 KB of 100.0 MB · 100.0 KB/s · about 17 min left", viewModel.UpdateDownloadText.Replace(' ', ' '));
        Assert.True(viewModel.IsUpdateDownloadSlow);

        // Fast: under 3 minutes left, no hint.
        var fast = new UpdateDownloadSpeed();
        fast.Add(TimeSpan.Zero, 0);
        fast.Add(TimeSpan.FromSeconds(3), 30L * 1024 * 1024);
        viewModel.ShowUpdateDownload(30L * 1024 * 1024, total, fast);
        Assert.False(viewModel.IsUpdateDownloadSlow);
        Assert.EndsWith("less than a minute left", viewModel.UpdateDownloadText, StringComparison.Ordinal);

        var ru = new System.Globalization.CultureInfo("ru-RU");
        string Ru(string key) => PearlPhotos.Core.Localization.Strings.ResourceManager.GetString(key, ru)!;
        Assert.Equal("Загрузка… {0} из {1} · {2}/с · осталось {3}", Ru("Update_DownloadingDetails"));
        Assert.Equal("Отменить", Ru("Update_CancelDownload"));
        Assert.Equal("Скачать в браузере", Ru("Update_DownloadInBrowser"));
    }

    [Fact]
    public async Task Cancel_on_the_strip_and_Pearl_closing_stop_a_slow_download_at_once_without_a_question()
    {
        var folder = NewFolder();
        var settings = new AppSettingsService(Path.Combine(folder, "settings.json"));
        await settings.SaveAsync(AppSettings.CreateDefault() with { UpdateCheckConsent = true, UpdateAvailable = Offer });
        var server = new Server(Installer(2_000_000)) { ChunkDelay = TimeSpan.FromMilliseconds(30) };
        var confirm = new UpdateCheckT119Tests.Answers();
        var viewModel = new LibraryShellViewModel(confirmationService: confirm, appSettingsService: settings)
        {
            UpdateHttpHandler = server,
            IsInstalledCopy = () => true
        };
        await viewModel.StartAsync(null);
        try
        {
            Assert.True(viewModel.IsUpdateAvailable);

            // Cancel on the strip.
            var install = viewModel.InstallUpdateAsync();
            var partial = Path.Combine(viewModel.UpdatesFolder, Offer.SetupName! + UpdateInstaller.PartialSuffix);
            await WaitUntilAsync(() => viewModel.IsUpdateDownloading && File.Exists(partial) && new FileInfo(partial).Length > 50_000);
            Assert.False(viewModel.AreUpdateOfferActionsVisible);
            Assert.StartsWith("Downloading Pearl Photos 0.9.99 Beta 9… ", viewModel.UpdateTrayDownloadText, StringComparison.Ordinal);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            viewModel.CancelUpdateDownloadCommand.Execute(null);
            await install.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"stopped in {clock.Elapsed}");
            Assert.Equal("Download canceled. Install will pick up where it left off.", viewModel.UpdateNotice);
            Assert.False(viewModel.IsUpdateDownloading);
            Assert.Equal("", viewModel.UpdateTrayDownloadText);
            var stoppedAt = new FileInfo(partial).Length;
            Assert.True(stoppedAt is > 50_000 and < 2_000_000);
            Assert.True(File.Exists(partial + UpdateInstaller.AboutSuffix));

            // Pearl closing during a download: it stops, no question, only the file to resume stays.
            var again = viewModel.InstallUpdateAsync();
            await WaitUntilAsync(() => server.SetupRequests.Count == 2 && new FileInfo(partial).Length > stoppedAt + 50_000);
            await viewModel.ExitAsync();
            await again.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, confirm.Count);
            Assert.Equal(
                [Offer.SetupName + UpdateInstaller.PartialSuffix, Offer.SetupName + UpdateInstaller.PartialSuffix + UpdateInstaller.AboutSuffix],
                Directory.GetFiles(viewModel.UpdatesFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());
            // The second Install went on from where the first one stopped.
            Assert.Equal($"bytes={stoppedAt}-", server.SetupRequests.Last().Range);
        }
        finally
        {
            await viewModel.ShutdownAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string NewFolder()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static byte[] Installer(int length, int seed = 1)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "not there in 10 s");
            await Task.Delay(20);
        }
    }

    /// <summary>Reports at once on the caller's thread (Progress&lt;T&gt; would post it later).</summary>
    private sealed class SyncProgress(Action<(long Received, long Total)> report) : IProgress<(long Received, long Total)>
    {
        public void Report((long Received, long Total) value) => report(value);
    }

    /// <summary>
    /// GitHub's release download: the installer and its .sha256; Range and If-Range like GitHub's storage (or not), a
    /// pace (a delay per 16 KB), a connection that drops after some bytes.
    /// </summary>
    private sealed class Server(byte[] file) : HttpMessageHandler
    {
        private string etag = "\"v1\"";

        public byte[] File { get; private set; } = file;

        public bool SupportsRange { get; set; } = true;

        public TimeSpan ChunkDelay { get; set; }

        public long? DropAfter { get; set; }

        public List<(string? Range, string? IfRange)> SetupRequests { get; } = [];

        public void Replace(byte[] newFile)
        {
            File = newFile;
            etag = "\"v2\"";
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!.ToString();
            if (uri.EndsWith(".sha256", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Convert.ToHexString(SHA256.HashData(File)).ToLowerInvariant() + "  setup.exe\n")
                });
            }

            lock (SetupRequests)
            {
                SetupRequests.Add((request.Headers.Range?.ToString(), request.Headers.IfRange?.ToString()));
            }

            long from = 0;
            var partial = false;
            if (SupportsRange && request.Headers.Range?.Ranges.SingleOrDefault() is { From: { } start }
                && (request.Headers.IfRange is null || request.Headers.IfRange.EntityTag?.ToString() == etag))
            {
                from = start;
                partial = true;
            }

            var length = File.Length - from;
            var response = new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new SlowContent(File, (int)from, ChunkDelay, DropAfter)
            };
            response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
            response.Content.Headers.ContentLength = length;
            if (partial)
            {
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, File.Length - 1, File.Length);
            }

            return Task.FromResult(response);
        }
    }

    private sealed class SlowContent(byte[] data, int from, TimeSpan delay, long? dropAfter) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new SlowStream(data, from, delay, dropAfter));

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => new SlowStream(data, from, delay, dropAfter).CopyToAsync(stream);

        protected override bool TryComputeLength(out long length)
        {
            length = data.Length - from;
            return true;
        }
    }

    private sealed class SlowStream(byte[] data, int from, TimeSpan delay, long? dropAfter) : Stream
    {
        private int position = from;
        private long sent;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            if (dropAfter is { } limit && sent >= limit)
            {
                throw new IOException("The connection dropped.");
            }

            var count = Math.Min(Math.Min(buffer.Length, 16 * 1024), data.Length - position);
            data.AsMemory(position, count).CopyTo(buffer);
            position += count;
            sent += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => data.Length - from;

        public override long Position { get => position - from; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
