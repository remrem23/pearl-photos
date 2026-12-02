using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using PearlPhotos.Core;

namespace PearlPhotos.Desktop.Places.CountryMaps;

public enum CountryMapState
{
    /// <summary>Not on this computer, nothing asked.</summary>
    NotDownloaded,

    /// <summary>Asked for; waits for the country before it.</summary>
    Queued,

    Downloading,

    /// <summary>The person paused it: nothing more comes until they continue.</summary>
    Paused,

    /// <summary>No internet or the connection dropped: Pearl continues from the same place by itself.</summary>
    Interrupted,

    /// <summary>Every part has come: the whole map is checked (SHA-256).</summary>
    Verifying,

    /// <summary>Stopped for a reason a new try may not change (see <see cref="CountryMapProblem"/>).</summary>
    Failed,

    /// <summary>On this computer and checked: the map shows it, without the internet.</summary>
    Installed
}

public enum CountryMapProblem
{
    None,
    NoInternet,
    ConnectionLost,
    /// <summary>The server answered with an error (busy, or the file is not there).</summary>
    Server,
    /// <summary>What came is not the published file (SHA-256), twice.</summary>
    Damaged,
    NotEnoughSpace,
    /// <summary>The disk would not take the file (full, removed, no rights).</summary>
    Disk
}

/// <summary>A country's map on this computer or on its way.</summary>
public sealed record CountryMapStatus(
    string Id,
    CountryMapState State,
    long Received,
    long Total,
    CountryMapProblem Problem = CountryMapProblem.None,
    string? Detail = null,
    DateTimeOffset? InstalledAt = null,
    double? BytesPerSecond = null,
    TimeSpan? Remaining = null);

/// <summary>A country map the map page can read (checked; the file is in the library's Maps folder).</summary>
public sealed record InstalledCountryMap(string Id, string File, double[] Bounds, int MaxZoom);

/// <summary>
/// T203 (D54, D56): detailed country maps, downloaded only when the person asks ("Download"), one country after another.
/// Each part of a map comes from the release on GitHub into one file beside the library (Maps\&lt;ID&gt;.pmtiles.download),
/// at its place; after a pause, a dropped connection or a closed Pearl it continues from the byte it reached (HTTP Range,
/// If-Range with the server's ETag: a part that changed on the server starts again). Each part and then the whole map is
/// checked against the SHA-256 Pearl ships (<see cref="CountryMapCatalog"/>); a part that does not match is fetched once
/// more, then the download stops as damaged. Only then the map becomes Maps\&lt;ID&gt;.pmtiles and the map page uses it.
/// Without the internet the download waits and tries again by itself; the map and the maps already here work as usual.
/// What was asked survives a restart (Maps\&lt;ID&gt;.json); nothing else is ever downloaded.
/// </summary>
public sealed class CountryMapDownloads : IAsyncDisposable
{
    public const string FolderName = "Maps";

    /// <summary>Kept free on the disk beyond what a map still needs.</summary>
    public const long SpaceMargin = 200L * 1024 * 1024;

    private readonly CountryMapCatalog catalog;
    private readonly HttpClient client;
    private readonly object gate = new();
    private readonly Dictionary<string, CountryMapStatus> live = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UpdateDownloadSpeed> speeds = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim wake = new(0);
    private readonly CancellationTokenSource stopping = new();
    private CancellationTokenSource? current;
    private string? currentId;
    private Task? loop;

    /// <param name="handler">Tests give a pretend GitHub; null uses a handler without cookies (as the update check).</param>
    public CountryMapDownloads(string libraryRoot, CountryMapCatalog catalog, HttpMessageHandler? handler = null)
    {
        Folder = Path.Combine(libraryRoot, FolderName);
        this.catalog = catalog;
        client = UpdateChecker.CreateClient(handler);
        // What the folder says, read once; every change after goes through Set.
        foreach (var country in catalog.Countries)
        {
            live[country.Id] = ReadStatus(country.Id);
        }
    }

    public string Folder { get; }

    public CountryMapCatalog Catalog => catalog;

    /// <summary>How long Pearl waits before trying again after no internet or a dropped connection.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>No byte for this long: the connection is taken as dropped.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Tests: the disk space, by folder (null: the real drive).</summary>
    public Func<string, long>? FreeSpace { get; init; }

    /// <summary>Raised (on a worker thread) with the country whose state changed.</summary>
    public event EventHandler<string>? Changed;

    /// <summary>The set of maps the map page can read changed (one was installed or deleted).</summary>
    public event EventHandler? InstalledChanged;

    public CountryMapStatus Status(string id)
    {
        lock (gate)
        {
            return live.TryGetValue(id, out var status) ? status : new CountryMapStatus(id, CountryMapState.NotDownloaded, 0, 0);
        }
    }

    public IReadOnlyList<CountryMapStatus> Statuses() => catalog.Countries.Select(country => Status(country.Id)).ToList();

    public IReadOnlyList<InstalledCountryMap> Installed()
        => catalog.Countries
            .Where(country => Status(country.Id).State == CountryMapState.Installed)
            .Select(country => new InstalledCountryMap(country.Id, MapFile(country.Id), country.Bounds, country.MaxZoom))
            .ToList();

    /// <summary>The checked map of a country, or null (the map page reads only these).</summary>
    public string? InstalledFile(string id)
        => catalog.Find(id) is { } entry && Status(entry.Id).State == CountryMapState.Installed ? MapFile(entry.Id) : null;

    /// <summary>Bytes the maps take on the disk (whole maps and parts on their way).</summary>
    public long UsedBytes()
    {
        try
        {
            return Directory.Exists(Folder) ? new DirectoryInfo(Folder).EnumerateFiles("*.pmtiles*").Sum(file => file.Length) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    public long FreeBytes() => SpaceOf(Folder);

    /// <summary>"Download": the person's yes. Refused (Failed, NotEnoughSpace) when the disk cannot take the map.</summary>
    public CountryMapStatus Start(string id)
    {
        var entry = catalog.Find(id) ?? throw new ArgumentException($"No country map {id}.", nameof(id));
        var status = Status(entry.Id);
        if (status.State is CountryMapState.Installed or CountryMapState.Downloading or CountryMapState.Queued or CountryMapState.Verifying)
        {
            return status;
        }

        Directory.CreateDirectory(Folder);
        var have = PartialLength(entry.Id);
        if (SpaceOf(Folder) < entry.Size - have + SpaceMargin)
        {
            return Set(entry.Id, new CountryMapStatus(entry.Id, CountryMapState.Failed, have, entry.Size, CountryMapProblem.NotEnoughSpace), persist: true);
        }

        PearlLog.Info("places", $"Country map {entry.Id} asked for ({entry.Size} bytes, {entry.Parts.Count} part(s)).");
        status = Set(entry.Id, new CountryMapStatus(entry.Id, CountryMapState.Queued, have, entry.Size), persist: true);
        EnsureLoop();
        wake.Release();
        return status;
    }

    /// <summary>"Pause": what came stays; nothing more until "Continue".</summary>
    public void Pause(string id)
    {
        var status = Status(id);
        if (status.State is CountryMapState.Queued or CountryMapState.Downloading or CountryMapState.Interrupted or CountryMapState.Verifying)
        {
            Set(id, status with { State = CountryMapState.Paused, Problem = CountryMapProblem.None, BytesPerSecond = null, Remaining = null }, persist: true);
            StopCurrent(id);
        }
    }

    /// <summary>"Continue" / "Continue now": a paused, interrupted or failed download goes on from where it is.</summary>
    public CountryMapStatus Continue(string id)
    {
        var status = Status(id);
        if (status.State is CountryMapState.Paused or CountryMapState.Interrupted or CountryMapState.Failed)
        {
            Set(id, status with { State = CountryMapState.NotDownloaded }, persist: false);
            return Start(id);
        }

        return status;
    }

    /// <summary>"Cancel": the download stops and what came is deleted.</summary>
    public async Task CancelAsync(string id)
    {
        // Not asked any more first, so the download being stopped does not queue itself again.
        var notAsked = new CountryMapStatus(id, CountryMapState.NotDownloaded, 0, catalog.Find(id)?.Size ?? 0);
        Set(id, notAsked, persist: false);
        StopCurrent(id);
        await WaitNotCurrentAsync(id).ConfigureAwait(false);
        TryDelete(PartialFile(id));
        TryDelete(StateFile(id));
        Set(id, notAsked, persist: false);
    }

    /// <summary>"Delete": the country's map leaves the computer (it can be downloaded again).</summary>
    public async Task DeleteAsync(string id)
    {
        var wasInstalled = Status(id).State == CountryMapState.Installed;
        await CancelAsync(id).ConfigureAwait(false);
        TryDelete(MapFile(id));
        PearlLog.Info("places", $"Country map {id} deleted.");
        if (wasInstalled)
        {
            InstalledChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>When Pearl starts: what the person asked for and did not pause goes on (nothing new is started).</summary>
    public void ResumeAsked()
    {
        var any = false;
        foreach (var country in catalog.Countries)
        {
            var status = Status(country.Id);
            if (status.State is CountryMapState.Queued or CountryMapState.Downloading or CountryMapState.Interrupted or CountryMapState.Verifying)
            {
                Set(country.Id, status with { State = CountryMapState.Queued, Problem = CountryMapProblem.None }, persist: false);
                any = true;
            }
        }

        if (any)
        {
            PearlLog.Info("places", "Country maps asked for before go on.");
            EnsureLoop();
            wake.Release();
        }
    }

    /// <summary>"Continue now" after no internet: the waiting downloads try at once.</summary>
    public void RetryNow()
    {
        foreach (var status in Statuses().Where(status => status.State == CountryMapState.Interrupted))
        {
            Set(status.Id, status with { State = CountryMapState.Queued }, persist: false);
        }

        EnsureLoop();
        wake.Release();
    }

    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        current?.Cancel();
        wake.Release();
        if (loop is { } running)
        {
            try
            {
                await running.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Closing.
            }
        }

        client.Dispose();
        stopping.Dispose();
    }

    /// <summary>Tests: until no country is queued or downloading (or the time is up).</summary>
    internal async Task WhenIdleAsync(TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until && Statuses().Any(status => status.State is CountryMapState.Queued or CountryMapState.Downloading or CountryMapState.Verifying))
        {
            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    private void EnsureLoop()
    {
        lock (gate)
        {
            if (loop is null || loop.IsCompleted)
            {
                loop = Task.Run(RunAsync);
            }
        }
    }

    private async Task RunAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            var next = Statuses().FirstOrDefault(status => status.State == CountryMapState.Queued);
            if (next is null)
            {
                // Nothing to do: wait to be asked; with a download waiting for the internet, try again after a while.
                var waiting = Statuses().Any(status => status.State == CountryMapState.Interrupted);
                var woken = await wake.WaitAsync(waiting ? RetryDelay : Timeout.InfiniteTimeSpan, stopping.Token).ConfigureAwait(false);
                if (!woken)
                {
                    foreach (var status in Statuses().Where(status => status.State == CountryMapState.Interrupted))
                    {
                        Set(status.Id, status with { State = CountryMapState.Queued }, persist: false);
                    }
                }

                continue;
            }

            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            lock (gate)
            {
                current = cancel;
                currentId = next.Id;
            }

            try
            {
                await DownloadAsync(catalog.Find(next.Id)!, cancel.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (gate)
                {
                    current = null;
                    currentId = null;
                }
            }
        }
    }

    private async Task DownloadAsync(CountryMapEntry entry, CancellationToken cancellationToken)
    {
        var id = entry.Id;
        var record = ReadRecord(id) ?? new StateRecord { Id = id };
        if (!string.Equals(record.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            // Another version of the map than what came before: start again.
            TryDelete(PartialFile(id));
            record = new StateRecord { Id = id, Sha256 = entry.Sha256, Size = entry.Size, Asked = DateTimeOffset.UtcNow };
        }

        record.Paused = false;
        record.State = nameof(CountryMapState.Downloading);
        WriteRecord(record);
        lock (gate)
        {
            speeds[id] = new UpdateDownloadSpeed();
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        long receivedNow = 0;
        try
        {
            Directory.CreateDirectory(Folder);
            await using (var file = new FileStream(PartialFile(id), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1 << 16))
            {
                // The parts checked before that are still whole in the file are kept; the file never has holes.
                var verified = 0;
                var start = 0L;
                while (verified < record.VerifiedParts && verified < entry.Parts.Count && start + entry.Parts[verified].Size <= file.Length)
                {
                    start += entry.Parts[verified].Size;
                    verified++;
                }

                record.VerifiedParts = verified;
                if (verified < entry.Parts.Count && file.Length > start + entry.Parts[verified].Size)
                {
                    file.SetLength(start + entry.Parts[verified].Size);
                }

                for (var index = verified; index < entry.Parts.Count; index++)
                {
                    var part = entry.Parts[index];
                    var end = start + part.Size;
                    for (var attempt = 1; ; attempt++)
                    {
                        receivedNow += await FetchPartAsync(entry, index, part, start, file, record, clock, cancellationToken).ConfigureAwait(false);
                        SetActive(id, new CountryMapStatus(id, CountryMapState.Verifying, file.Length, entry.Size));
                        cancellationToken.ThrowIfCancellationRequested();
                        if (string.Equals(await HashAsync(file, start, part.Size, cancellationToken).ConfigureAwait(false), part.Sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }

                        PearlLog.Warning("places", $"Country map {id}: part {index + 1} did not match its SHA-256 (try {attempt}).");
                        file.SetLength(start);
                        record.ETags.Remove(part.File);
                        WriteRecord(record);
                        if (attempt >= 2)
                        {
                            throw new DamagedException();
                        }
                    }

                    record.VerifiedParts = index + 1;
                    WriteRecord(record);
                    start = end;
                }

                SetActive(id, new CountryMapStatus(id, CountryMapState.Verifying, file.Length, entry.Size));
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.Equals(await HashAsync(file, 0, entry.Size, cancellationToken).ConfigureAwait(false), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    file.SetLength(0);
                    record.VerifiedParts = 0;
                    record.ETags.Clear();
                    WriteRecord(record);
                    throw new DamagedException();
                }
            }

            File.Move(PartialFile(id), MapFile(id), overwrite: true);
            record.State = nameof(CountryMapState.Installed);
            record.InstalledAt = DateTimeOffset.UtcNow;
            record.ETags.Clear();
            WriteRecord(record);
            Set(id, new CountryMapStatus(id, CountryMapState.Installed, entry.Size, entry.Size, InstalledAt: record.InstalledAt), persist: false);
            PearlLog.Info("places", $"Country map {id} downloaded and checked ({entry.Size} bytes, {receivedNow} came this time, {clock.Elapsed.TotalSeconds:0} s).");
            InstalledChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Paused, cancelled or Pearl closing: what came stays (Cancel deletes it).
            var status = Status(id);
            if (status.State is CountryMapState.Downloading or CountryMapState.Verifying)
            {
                // Pearl closing: still asked for, it goes on at the next start.
                Set(id, status with { State = CountryMapState.Queued, Received = PartialLength(id), BytesPerSecond = null, Remaining = null }, persist: true);
            }
            else if (status.State == CountryMapState.Paused)
            {
                // Written again after this download's own last write (its ETag), so the pause is what stays on disk.
                Set(id, status with { Received = PartialLength(id) }, persist: true);
            }
        }
        catch (DamagedException)
        {
            PearlLog.Warning("places", $"Country map {id}: what came is not the published map; the download stopped.");
            Set(id, new CountryMapStatus(id, CountryMapState.Failed, PartialLength(id), entry.Size, CountryMapProblem.Damaged), persist: true);
        }
        catch (ServerException ex)
        {
            PearlLog.Warning("places", $"Country map {id}: the server answered {ex.Message}; Pearl tries again later.");
            Set(id, new CountryMapStatus(id, CountryMapState.Interrupted, PartialLength(id), entry.Size, CountryMapProblem.Server, ex.Message), persist: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException && !stopping.IsCancellationRequested)
        {
            if (ex is IOException io && IsDiskProblem(io))
            {
                PearlLog.Warning("places", $"Country map {id}: the disk did not take it.", ex);
                var full = SpaceOf(Folder) < SpaceMargin;
                Set(id, new CountryMapStatus(id, CountryMapState.Failed, PartialLength(id), entry.Size, full ? CountryMapProblem.NotEnoughSpace : CountryMapProblem.Disk, ex.Message), persist: true);
                return;
            }

            var problem = receivedNow == 0 && ex is HttpRequestException ? CountryMapProblem.NoInternet : CountryMapProblem.ConnectionLost;
            PearlLog.Info("places", $"Country map {id}: {problem} ({ex.GetType().Name}: {ex.Message}); it goes on from {PartialLength(id)} bytes later.");
            Set(id, new CountryMapStatus(id, CountryMapState.Interrupted, PartialLength(id), entry.Size, problem, ex.Message), persist: true);
        }
    }

    /// <summary>One part from where the file is (Range); returns the bytes that came.</summary>
    private async Task<long> FetchPartAsync(CountryMapEntry entry, int index, CountryMapPart part, long start, FileStream file, StateRecord record,
        System.Diagnostics.Stopwatch clock, CancellationToken cancellationToken)
    {
        var have = file.Length - start;
        if (have >= part.Size)
        {
            return 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, catalog.PartAddress(part));
        if (have > 0)
        {
            request.Headers.Range = new RangeHeaderValue(have, null);
            if (record.ETags.TryGetValue(part.File, out var etag) && EntityTagHeaderValue.TryParse(etag, out var tag))
            {
                request.Headers.IfRange = new RangeConditionHeaderValue(tag);
            }
        }

        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(StallTimeout);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // What is here is no longer a beginning of the file on the server: this part starts again.
            file.SetLength(start);
            record.ETags.Remove(part.File);
            WriteRecord(record);
            throw new ServerException("416");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new ServerException($"{(int)response.StatusCode} {response.ReasonPhrase}");
        }

        if (response.StatusCode == HttpStatusCode.OK || response.Content.Headers.ContentRange?.From is not { } from || from != have)
        {
            // The whole file (no ranges, or it changed on the server): the part starts again.
            have = 0;
        }

        file.SetLength(start + have);
        file.Position = start + have;
        if (response.Headers.ETag is { } newTag)
        {
            record.ETags[part.File] = newTag.ToString();
            WriteRecord(record);
        }

        await using var body = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
        var buffer = new byte[1 << 20];
        long came = 0;
        var lastReport = TimeSpan.Zero;
        while (have < part.Size)
        {
            stall.CancelAfter(StallTimeout);
            var read = await body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, part.Size - have)), stall.Token).ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("The connection ended before the part did.");
            }

            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            have += read;
            came += read;
            if (clock.Elapsed - lastReport > TimeSpan.FromMilliseconds(250) || have == part.Size)
            {
                lastReport = clock.Elapsed;
                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                Report(entry, file.Length, clock.Elapsed);
            }
        }

        await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        return came;
    }

    private void Report(CountryMapEntry entry, long received, TimeSpan at)
    {
        UpdateDownloadSpeed? speed;
        lock (gate)
        {
            speeds.TryGetValue(entry.Id, out speed);
        }

        speed?.Add(at, received);
        SetActive(entry.Id, new CountryMapStatus(entry.Id, CountryMapState.Downloading, received, entry.Size, BytesPerSecond: speed?.BytesPerSecond, Remaining: speed?.Remaining(entry.Size)));
    }

    /// <summary>The download's own news, only while it is still on (a pause or a cancel that came meanwhile wins).</summary>
    private void SetActive(string id, CountryMapStatus status)
    {
        lock (gate)
        {
            if (!live.TryGetValue(id, out var now) || now.State is not (CountryMapState.Queued or CountryMapState.Downloading or CountryMapState.Verifying))
            {
                return;
            }

            live[id] = status;
        }

        Changed?.Invoke(this, id);
    }

    private static async Task<string> HashAsync(FileStream file, long offset, long length, CancellationToken cancellationToken)
    {
        await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        file.Position = offset;
        var left = length;
        while (left > 0)
        {
            var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return "";
            }

            sha.AppendData(buffer, 0, read);
            left -= read;
        }

        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    private CountryMapStatus Set(string id, CountryMapStatus status, bool persist)
    {
        lock (gate)
        {
            live[id] = status;
        }

        if (persist)
        {
            var record = ReadRecord(id) ?? new StateRecord { Id = id, Sha256 = catalog.Find(id)?.Sha256 ?? "", Size = status.Total, Asked = DateTimeOffset.UtcNow };
            record.State = status.State.ToString();
            record.Paused = status.State == CountryMapState.Paused;
            record.Problem = status.Problem.ToString();
            WriteRecord(record);
        }

        Changed?.Invoke(this, id);
        return status;
    }

    private void StopCurrent(string id)
    {
        lock (gate)
        {
            if (string.Equals(currentId, id, StringComparison.OrdinalIgnoreCase))
            {
                current?.Cancel();
            }
        }
    }

    private async Task WaitNotCurrentAsync(string id)
    {
        for (var i = 0; i < 500; i++)
        {
            lock (gate)
            {
                if (!string.Equals(currentId, id, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    /// <summary>What the folder says (Pearl just started, or a country not touched since).</summary>
    private CountryMapStatus ReadStatus(string id)
    {
        var entry = catalog.Find(id);
        var total = entry?.Size ?? 0;
        var record = ReadRecord(id);
        if (File.Exists(MapFile(id)) && entry is not null && new FileInfo(MapFile(id)).Length == entry.Size
            && (record is null || string.Equals(record.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase)))
        {
            return new CountryMapStatus(id, CountryMapState.Installed, total, total, InstalledAt: record?.InstalledAt ?? new DateTimeOffset(File.GetLastWriteTimeUtc(MapFile(id)), TimeSpan.Zero));
        }

        if (record is null || entry is null)
        {
            return new CountryMapStatus(id, CountryMapState.NotDownloaded, 0, total);
        }

        var have = PartialLength(id);
        var state = Enum.TryParse<CountryMapState>(record.State, out var saved) ? saved : CountryMapState.Queued;
        if (state == CountryMapState.Installed)
        {
            // Its file went (deleted by hand): not here any more.
            return new CountryMapStatus(id, CountryMapState.NotDownloaded, 0, total);
        }

        var problem = Enum.TryParse<CountryMapProblem>(record.Problem, out var savedProblem) ? savedProblem : CountryMapProblem.None;
        return new CountryMapStatus(id, record.Paused ? CountryMapState.Paused : state, have, total, problem);
    }

    private string MapFile(string id) => Path.Combine(Folder, id.ToUpperInvariant() + ".pmtiles");

    private string PartialFile(string id) => Path.Combine(Folder, id.ToUpperInvariant() + ".pmtiles.download");

    private string StateFile(string id) => Path.Combine(Folder, id.ToUpperInvariant() + ".json");

    private long PartialLength(string id)
    {
        try
        {
            var file = new FileInfo(PartialFile(id));
            return file.Exists ? file.Length : 0;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private long SpaceOf(string folder)
    {
        if (FreeSpace is { } given)
        {
            return given(folder);
        }

        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return long.MaxValue;
        }
    }

    private static bool IsDiskProblem(IOException ex)
        => ex is DirectoryNotFoundException or PathTooLongException or DriveNotFoundException
           || (ex.HResult & 0xFFFF) is 0x70 or 0x27 or 0x15 or 0x13; // disk full, handle disk full, device not ready, write protected

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PearlLog.Warning("places", $"Could not delete {Path.GetFileName(path)}.", ex);
        }
    }

    private StateRecord? ReadRecord(string id)
    {
        try
        {
            return File.Exists(StateFile(id)) ? JsonSerializer.Deserialize<StateRecord>(File.ReadAllText(StateFile(id))) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WriteRecord(StateRecord record)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = StateFile(record.Id) + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(record));
            File.Move(temp, StateFile(record.Id), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PearlLog.Warning("places", $"The state of country map {record.Id} could not be saved.", ex);
        }
    }

    /// <summary>Maps\&lt;ID&gt;.json: what was asked, how far it is checked, the server's ETag of each part.</summary>
    private sealed class StateRecord
    {
        public string Id { get; set; } = "";

        public string Sha256 { get; set; } = "";

        public long Size { get; set; }

        public string State { get; set; } = nameof(CountryMapState.Queued);

        public bool Paused { get; set; }

        public string Problem { get; set; } = nameof(CountryMapProblem.None);

        public int VerifiedParts { get; set; }

        public Dictionary<string, string> ETags { get; set; } = new(StringComparer.Ordinal);

        public DateTimeOffset Asked { get; set; }

        public DateTimeOffset? InstalledAt { get; set; }
    }

    private sealed class DamagedException : Exception;

    private sealed class ServerException(string message) : Exception(message);
}
