using System.Text.Json;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

/// <summary>
/// Reads the small preview picture an iPhone keeps for each of its photos (over WPD: the object's thumbnail
/// resource, usually a JPEG of a few kilobytes), never the original. Read only: nothing is written to the device.
/// </summary>
public interface IIPhoneThumbnailReader
{
    /// <summary>Opens the iPhone the scan session came from; null when it is not connected any more.</summary>
    Task<IIPhoneThumbnailSession?> OpenAsync(string? deviceKey, string? deviceName, CancellationToken cancellationToken = default);
}

/// <summary>One open iPhone, read object by object on the caller's thread.</summary>
public interface IIPhoneThumbnailSession : IDisposable
{
    /// <summary>
    /// The thumbnail's bytes, or null when the device keeps none for this object (or it is larger than
    /// <paramref name="maxBytes"/>). Throws when the device stops answering, is disconnected or denies access.
    /// </summary>
    byte[]? Read(string objectId, int maxBytes, CancellationToken cancellationToken = default);

    /// <summary>
    /// The scanned file's object id in this connection (T73b, F): the saved id when it still names that file (folder,
    /// name, size, date), else the file found in its folder; null when it isn't there. A reader that can't look objects
    /// up trusts the saved id.
    /// </summary>
    string? Locate(string? objectId, IPhoneMediaCandidate file, CancellationToken cancellationToken = default) => objectId;

    /// <summary>The start of the file itself (T73c: it says how the photo is turned); null when this reader can't read it.</summary>
    byte[]? ReadHead(string objectId, int maxBytes, CancellationToken cancellationToken = default) => null;
}

public static class IPhoneThumbnailStatuses
{
    /// <summary>The thumbnail was written to the output folder.</summary>
    public const string Ready = nameof(Ready);

    /// <summary>The iPhone has no thumbnail for the item (or one that is too large): Pearl shows its placeholder.</summary>
    public const string NoThumbnail = nameof(NoThumbnail);

    /// <summary>Reading it failed (the item is not in the session, or the device refused it).</summary>
    public const string Failed = nameof(Failed);

    /// <summary>The batch stopped before this item (Stop, the time limit, or the device went away).</summary>
    public const string NotStarted = nameof(NotStarted);
}

public static class IPhoneThumbnailBatchStatuses
{
    public const string Completed = nameof(Completed);
    public const string Stopped = nameof(Stopped);
    public const string DeviceNotConnected = nameof(DeviceNotConnected);

    /// <summary>A scan holds the iPhone right now; thumbnails wait for it.</summary>
    public const string Busy = nameof(Busy);

    public const string Failed = nameof(Failed);
}

public sealed record IPhoneThumbnailItemResult(string CandidateId, string Status, string? ErrorCode = null);

public sealed record IPhoneThumbnailBatchResult(
    bool Ok,
    string Status,
    IReadOnlyList<IPhoneThumbnailItemResult> Items,
    long ElapsedMs = 0,
    string? ErrorCode = null,
    string? ErrorMessage = null);

/// <summary>
/// What the desktop asks the isolated helper for: the thumbnails of some items of a scan session (the tiles on
/// screen), written into a folder of Pearl's temporary thumbnail cache. The stop file, next to the request, makes the
/// helper stop before the next item (the tiles scrolled away).
/// </summary>
public sealed record IPhoneHelperThumbnailRequest(
    int SchemaVersion,
    string SessionId,
    IReadOnlyList<string> CandidateIds,
    string OutputDirectory,
    string? StopFilePath,
    int MaxBytesPerItem,
    int TimeoutSeconds)
{
    public const int CurrentSchemaVersion = 1;
}

public static class IPhoneHelperThumbnailRequestFile
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    public static async Task WriteAsync(string path, IPhoneHelperThumbnailRequest request, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, request, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IPhoneHelperThumbnailRequest> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var request = await JsonSerializer.DeserializeAsync<IPhoneHelperThumbnailRequest>(stream, JsonOptions, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The iPhone thumbnail request is empty.");
        if (request.SchemaVersion != IPhoneHelperThumbnailRequest.CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Unsupported iPhone thumbnail request schema {request.SchemaVersion}.");
        }

        if (string.IsNullOrWhiteSpace(request.SessionId) || request.CandidateIds is null || request.CandidateIds.Count == 0)
        {
            throw new InvalidDataException("The iPhone thumbnail request names no session or no items.");
        }

        if (!IPhoneThumbnailCache.IsInside(request.OutputDirectory))
        {
            throw new InvalidDataException("iPhone thumbnails can only be written into Pearl's temporary thumbnail folder.");
        }

        if (request.StopFilePath is not null && !IPhoneImportProgressFile.IsBesideRequest(path, request.StopFilePath))
        {
            throw new InvalidDataException("The iPhone thumbnail stop file must be next to the request file.");
        }

        return request;
    }
}

/// <summary>
/// Where iPhone preview thumbnails live: Pearl's temporary folder, one folder per scan session, never the library.
/// Emptied when a new scan starts and when Pearl closes.
/// </summary>
public static class IPhoneThumbnailCache
{
    public static string Root => Path.Combine(Path.GetTempPath(), "PearlPhotos", "IPhoneThumbnails");

    /// <summary>A session's folder: "session-" and the id, under <paramref name="root"/> (Pearl's temporary folder by default).</summary>
    public static string SessionDirectory(string sessionId, string? root = null)
        => Path.Combine(root ?? Root, SessionPrefix + SafeName(sessionId));

    /// <summary>Only folders with this prefix are a session's thumbnails; cleaning up removes nothing else.</summary>
    public const string SessionPrefix = "session-";

    public static string FileFor(string directory, string candidateId)
        => Path.Combine(directory, SafeName(candidateId) + ".thumb");

    public static bool IsInside(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root)) + Path.DirectorySeparatorChar;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && full.Length > root.Length;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>A file name made of the id's letters and digits only (ids are Pearl's own, but never trusted as paths).</summary>
    public static string SafeName(string value)
    {
        var name = new string(value.Where(char.IsAsciiLetterOrDigit).Take(80).ToArray());
        return name.Length == 0 ? "item" : name;
    }
}

/// <summary>
/// Reads the thumbnails of some items of an iPhone scan session and writes each into the output folder as soon as it
/// is read (a temporary name, then renamed, so a reader never sees half a file). The items' device objects come from
/// the session in the library (what the scan saw); the device is only read, the library only read, and nothing but the
/// output folder is written. Stops before the next item when the stop file appears or the token is cancelled.
/// </summary>
public sealed class IPhonePreviewThumbnailFetcher
{
    /// <summary>A thumbnail is a few kilobytes; anything far larger is not one and is not kept.</summary>
    public const int DefaultMaxBytesPerItem = 1024 * 1024;

    private readonly IIPhoneThumbnailReader reader;

    public IPhonePreviewThumbnailFetcher(IIPhoneThumbnailReader reader)
    {
        this.reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    public async Task<IPhoneThumbnailBatchResult> FetchAsync(
        LibraryPaths paths,
        IPhoneHelperThumbnailRequest request,
        Action<string>? onReady = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(request);
        if (!IPhoneThumbnailCache.IsInside(request.OutputDirectory))
        {
            throw new InvalidDataException("iPhone thumbnails can only be written into Pearl's temporary thumbnail folder.");
        }

        var started = System.Diagnostics.Stopwatch.StartNew();
        var session = await new ImportSessionRepository(paths).GetByIdAsync(request.SessionId, cancellationToken).ConfigureAwait(false);
        if (session is null || !string.Equals(session.SourceType, nameof(ImportSourceType.IPhone), StringComparison.Ordinal))
        {
            return Result(false, IPhoneThumbnailBatchStatuses.Failed, request.CandidateIds.Select(NotStarted).ToList(), "SessionNotFound", "The scan session is not in the library.");
        }

        var objects = (await new ImportSessionItemRepository(paths).ListBySessionIdAsync(request.SessionId, cancellationToken).ConfigureAwait(false))
            .ToDictionary(item => item.Id, StringComparer.Ordinal);
        using var device = await reader.OpenAsync(session.SourcePath, session.SourceName, cancellationToken).ConfigureAwait(false);
        if (device is null)
        {
            return Result(false, IPhoneThumbnailBatchStatuses.DeviceNotConnected, request.CandidateIds.Select(NotStarted).ToList(), "DeviceNotConnected", "The iPhone is not connected.");
        }

        Directory.CreateDirectory(request.OutputDirectory);
        var maxBytes = request.MaxBytesPerItem > 0 ? request.MaxBytesPerItem : DefaultMaxBytesPerItem;
        var items = new List<IPhoneThumbnailItemResult>(request.CandidateIds.Count);
        var status = IPhoneThumbnailBatchStatuses.Completed;
        string? errorCode = null;
        string? errorMessage = null;

        // The device session stays on this one thread: WPD's objects are used where they were opened.
        await Task.Factory.StartNew(
                () =>
                {
                    foreach (var candidateId in request.CandidateIds)
                    {
                        if (status != IPhoneThumbnailBatchStatuses.Completed
                            || cancellationToken.IsCancellationRequested
                            || (request.StopFilePath is not null && File.Exists(request.StopFilePath)))
                        {
                            if (status == IPhoneThumbnailBatchStatuses.Completed)
                            {
                                status = IPhoneThumbnailBatchStatuses.Stopped;
                            }

                            items.Add(NotStarted(candidateId));
                            continue;
                        }

                        if (!objects.TryGetValue(candidateId, out var item))
                        {
                            items.Add(new IPhoneThumbnailItemResult(candidateId, IPhoneThumbnailStatuses.Failed, "NotInSession"));
                            continue;
                        }

                        try
                        {
                            // By the file, not by its number: after a reconnect the saved number may name another photo (T73b, F).
                            var objectId = device.Locate(item.SourcePath, IPhoneImportExecutor.ReconstructCandidate(session, item), cancellationToken);
                            if (string.IsNullOrWhiteSpace(objectId))
                            {
                                items.Add(new IPhoneThumbnailItemResult(candidateId, IPhoneThumbnailStatuses.Failed, "NotOnIPhone"));
                                continue;
                            }

                            var bytes = device.Read(objectId, maxBytes, cancellationToken);
                            if (bytes is null || bytes.Length == 0)
                            {
                                items.Add(new IPhoneThumbnailItemResult(candidateId, IPhoneThumbnailStatuses.NoThumbnail));
                                continue;
                            }

                            // A stub of a few hundred bytes is the iPhone's "not yet": the picture comes when asked again later.
                            if (bytes.Length < StubBytes)
                            {
                                items.Add(new IPhoneThumbnailItemResult(candidateId, IPhoneThumbnailStatuses.Failed, "Stub"));
                                continue;
                            }

                            if (IPhoneThumbnailOrientation.MayCarryTurn(item.SourceName) && item.FileSize is <= IPhoneThumbnailOrientation.LargestFileRead)
                            {
                                bytes = IPhoneThumbnailOrientation.Apply(bytes, ReadTurn(device, objectId, cancellationToken));
                            }

                            var target = IPhoneThumbnailCache.FileFor(request.OutputDirectory, candidateId);
                            var temporary = target + ".part";
                            File.WriteAllBytes(temporary, bytes);
                            File.Move(temporary, target, overwrite: true);
                            items.Add(new IPhoneThumbnailItemResult(candidateId, IPhoneThumbnailStatuses.Ready));
                            onReady?.Invoke(candidateId);
                        }
                        catch (OperationCanceledException)
                        {
                            status = IPhoneThumbnailBatchStatuses.Stopped;
                            items.Add(NotStarted(candidateId));
                        }
                        catch (WpdPortableDeviceException ex) when (ex.ErrorCode == DiagnosticEventCodes.IPhoneWpdDeviceDisconnected)
                        {
                            // The device went away: the rest is not tried in this batch.
                            status = IPhoneThumbnailBatchStatuses.DeviceNotConnected;
                            errorCode = ex.ErrorCode;
                            errorMessage = ex.Message;
                            items.Add(new IPhoneThumbnailItemResult(candidateId, IPhoneThumbnailStatuses.Failed, ex.ErrorCode));
                        }
                        catch (WpdPortableDeviceException ex)
                        {
                            // Only this file's thumbnail: the others are still tried (T73c: one first-read fault cost a whole batch).
                            items.Add(new IPhoneThumbnailItemResult(candidateId, IPhoneThumbnailStatuses.Failed, ex.ErrorCode));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            items.Add(new IPhoneThumbnailItemResult(candidateId, IPhoneThumbnailStatuses.Failed, ex.GetType().Name));
                        }
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default)
            .ConfigureAwait(false);

        return Result(
            status is IPhoneThumbnailBatchStatuses.Completed or IPhoneThumbnailBatchStatuses.Stopped,
            status,
            items,
            errorCode,
            errorMessage) with { ElapsedMs = started.ElapsedMilliseconds };
    }

    private const int StubBytes = 1024;

    /// <summary>Only for tiles on screen. A file that can't say how it is turned just shows its thumbnail as it came.</summary>
    private static IPhoneFileOrientation? ReadTurn(IIPhoneThumbnailSession device, string objectId, CancellationToken cancellationToken)
    {
        try
        {
            return device.ReadHead(objectId, IPhoneThumbnailOrientation.HeadBytes, cancellationToken) is { } head
                ? IPhoneThumbnailOrientation.FromFileHead(head)
                : null;
        }
        catch (Exception ex) when (ex is WpdPortableDeviceException or IOException)
        {
            return null;
        }
    }

    private static IPhoneThumbnailItemResult NotStarted(string candidateId) => new(candidateId, IPhoneThumbnailStatuses.NotStarted);

    private static IPhoneThumbnailBatchResult Result(bool ok, string status, IReadOnlyList<IPhoneThumbnailItemResult> items, string? errorCode, string? errorMessage)
        => new(ok, status, items, 0, errorCode, errorMessage);
}
