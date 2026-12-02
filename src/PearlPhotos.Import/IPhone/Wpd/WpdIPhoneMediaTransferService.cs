using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed class WpdIPhoneMediaTransferService : IIPhoneMediaTransferService
{
    private readonly IWpdPortableDeviceApi api;
    private readonly IStagingPathService stagingPathService;
    private Connection? kept;
    private bool inBatch;

    public WpdIPhoneMediaTransferService(
        IWpdPortableDeviceApi? api = null,
        IStagingPathService? stagingPathService = null)
    {
        this.api = api ?? new WpdPortableDeviceApi();
        this.stagingPathService = stagingPathService ?? new StagingPathService();
    }

    /// <summary>
    /// Until disposed, the iPhone found and opened for the first file stays open for the next ones (T71). The iPhone XS
    /// session paid a device lookup and an open for every file. Any device error closes it; the next file looks again.
    /// </summary>
    public IDisposable BeginTransfers()
    {
        inBatch = true;
        return new Batch(this);
    }

    public async Task<IPhoneTransferResult> TransferToStagingAsync(
        LibraryPaths libraryPaths,
        IPhoneMediaCandidate candidate,
        string importSessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        ArgumentNullException.ThrowIfNull(candidate);

        var startedAt = DateTimeOffset.UtcNow;
        var stagingPath = stagingPathService.GetCandidateStagingPath(
            libraryPaths,
            importSessionId,
            candidate.CandidateId,
            candidate.OriginalFilename);

        // A file from the saved list (T73b) has no number of this connection: it is found by folder, name and size.
        var objectId = candidate.SourceObjectId ?? candidate.SourcePath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(objectId) && string.IsNullOrWhiteSpace(candidate.ParentPath))
        {
            return Fail(candidate, startedAt, IPhoneImportErrorCodes.SourceUnavailable, "The WPD media object id is missing.", null);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stagingPath)!);
            TryDelete(libraryPaths, stagingPath);

            var reused = kept is not null;
            try
            {
                return await CopyAsync(candidate, objectId, stagingPath, startedAt, cancellationToken).ConfigureAwait(false);
            }
            catch (WpdPortableDeviceException ex) when (reused && ex.ErrorCode == DiagnosticEventCodes.IPhoneWpdDeviceDisconnected)
            {
                // The iPhone kept open since an earlier file may have been unplugged and plugged in again, or swapped. It
                // is looked up again as for a first file (gone, another iPhone, or the same one back) and this file read once more.
                TryDelete(libraryPaths, stagingPath);
                return await CopyAsync(candidate, objectId, stagingPath, startedAt, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            TryDelete(libraryPaths, stagingPath);
            throw;
        }
        catch (WpdPortableDeviceException ex)
        {
            TryDelete(libraryPaths, stagingPath);
            return Fail(candidate, startedAt, MapErrorCode(ex.ErrorCode), ex.Message, null);
        }
        catch (UnauthorizedAccessException ex)
        {
            TryDelete(libraryPaths, stagingPath);
            return Fail(candidate, startedAt, IPhoneImportErrorCodes.AccessDenied, ex.Message, null);
        }
        catch (IOException ex)
        {
            TryDelete(libraryPaths, stagingPath);
            return Fail(candidate, startedAt, IPhoneImportErrorCodes.CopyFailed, ex.Message, null);
        }
        finally
        {
            if (!inBatch)
            {
                Close();
            }
        }
    }

    private async Task<IPhoneTransferResult> CopyAsync(
        IPhoneMediaCandidate candidate,
        string objectId,
        string stagingPath,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        try
        {
            var connection = await ConnectAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (connection is null)
            {
                return Fail(candidate, startedAt, IPhoneImportErrorCodes.DeviceNotConnected, "WPD did not expose the iPhone during transfer.", null);
            }

            // Every file is checked in this connection before it is read (T75). An iPhone numbers its files anew on each
            // connection, and after a replug the scanned number often names another file (iPhone XS: 166 of 177).
            var (current, searchedEverywhere) = await FindScannedFileEverywhereAsync(connection.Session, objectId, candidate, cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                return connection.IsScannedDevice
                    ? searchedEverywhere
                        // T133: in no folder of the iPhone: deleted on the phone.
                        ? Fail(candidate, startedAt, IPhoneImportErrorCodes.NotOnIPhone, IPhoneImportErrorAdvisor.NotOnIPhoneMessage, null)
                        : Fail(candidate, startedAt, IPhoneImportErrorCodes.FileChangedOnIPhone, IPhoneImportErrorAdvisor.FileChangedOnIPhoneMessage, null)
                    // T58, MULTI-02: another iPhone than the scanned one, and the file isn't on it; read nothing.
                    : Fail(
                        candidate,
                        startedAt,
                        IPhoneImportErrorCodes.DeviceChanged,
                        "This isn't the iPhone that was scanned. Connect that iPhone, or scan this one, then import.",
                        null);
            }

            var bytes = await connection.Session
                .CopyObjectToFileAsync(current, stagingPath, candidate.FileSize, cancellationToken)
                .ConfigureAwait(false);
            // T133: a busy iPhone sometimes hands over nothing at all; the file is read again, up to twice.
            for (var again = 0; again < EmptyCopyRetries && bytes == 0; again++)
            {
                await Task.Delay(EmptyCopyPause, cancellationToken).ConfigureAwait(false);
                File.Delete(stagingPath);
                bytes = await connection.Session.CopyObjectToFileAsync(current, stagingPath, candidate.FileSize, cancellationToken).ConfigureAwait(false);
            }
            return new IPhoneTransferResult(
                CandidateId: candidate.CandidateId,
                Success: true,
                StagingPath: stagingPath,
                BytesExpected: candidate.FileSize,
                BytesWritten: bytes,
                StartedAtUtc: startedAt,
                FinishedAtUtc: DateTimeOffset.UtcNow);
        }
        catch (WpdPortableDeviceException)
        {
            Close();
            throw;
        }
    }

    /// <summary>The iPhone for this file: the one kept open for the files before it, or found and opened now.</summary>
    private async Task<Connection?> ConnectAsync(IPhoneMediaCandidate candidate, CancellationToken cancellationToken)
    {
        if (kept is { } open && string.Equals(open.ScannedDeviceKey, candidate.DeviceId, StringComparison.Ordinal))
        {
            return open;
        }

        Close();
        var devices = await api.ListDevicesAsync(cancellationToken).ConfigureAwait(false);
        var device = WpdDeviceMatcher.FindBestDevice(devices, candidate.DeviceId, candidate.DeviceDisplayName);
        if (device is null)
        {
            return null;
        }

        kept = new Connection(
            candidate.DeviceId,
            WpdDeviceMatcher.IsScannedDevice(device, candidate.DeviceId),
            api.OpenReadSession(device.DeviceId));
        return kept;
    }

    private void Close()
    {
        kept?.Session.Dispose();
        kept = null;
    }

    internal const int EmptyCopyRetries = 2;

    internal static TimeSpan EmptyCopyPause { get; set; } = TimeSpan.FromMilliseconds(700);

    /// <summary>
    /// T133: the scanned file in this connection, in its folder or (after a reconnect the iPhone may file it elsewhere)
    /// in any folder of photos on the iPhone. <c>SearchedEverywhere</c>: every folder was read and it is in none.
    /// </summary>
    internal static async Task<(string? ObjectId, bool SearchedEverywhere)> FindScannedFileEverywhereAsync(
        IWpdReadSession session,
        string objectId,
        IPhoneMediaCandidate candidate,
        CancellationToken cancellationToken)
    {
        if (await FindScannedFileAsync(session, objectId, candidate, cancellationToken).ConfigureAwait(false) is { } found)
        {
            return (found, false);
        }

        if (session is not IWpdScanSession everyFolder)
        {
            return (null, false);
        }

        IReadOnlyList<WpdPhotoFolder> folders;
        try
        {
            folders = await everyFolder.ListPhotoFoldersAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            return (null, false);
        }

        var matches = new List<WpdObjectInfo>();
        var readEveryFolder = folders.Count > 0;
        foreach (var folder in folders)
        {
            IReadOnlyList<WpdObjectInfo>? files;
            try
            {
                files = await session.ListFolderAsync(folder.Path, cancellationToken).ConfigureAwait(false);
            }
            catch (NotSupportedException)
            {
                return (null, false);
            }

            if (files is null)
            {
                readEveryFolder = false; // a folder that answered nothing: the file may be in it
                continue;
            }

            matches.AddRange(files.Where(file => IsTheScannedFile(file, candidate)));
        }

        // One file fits: that is it. Two: which one is not known. None, every folder read: it is not on the iPhone.
        return matches.DistinctBy(file => file.ObjectId).ToList() switch
        {
            [var only] => (only.ObjectId, false),
            [] => (null, readEveryFolder),
            _ => (null, false),
        };
    }

    /// <summary>
    /// The scanned file's object id in this connection: the scanned id when it still names that file, else the one file
    /// in the scanned folder with the same name, size and date; null when there is none or more than one. An API that
    /// can't look an object up is trusted, as before.
    /// </summary>
    internal static async Task<string?> FindScannedFileAsync(IWpdReadSession session, string objectId, IPhoneMediaCandidate candidate, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(objectId))
        {
            WpdObjectInfo info;
            try
            {
                info = await session.GetObjectInfoAsync(objectId, cancellationToken).ConfigureAwait(false);
            }
            catch (NotSupportedException)
            {
                return objectId;
            }

            if (IsTheScannedFile(info, candidate))
            {
                return objectId;
            }
        }

        if (string.IsNullOrWhiteSpace(candidate.ParentPath))
        {
            return null;
        }

        IReadOnlyList<WpdObjectInfo>? files;
        try
        {
            files = await session.ListFolderAsync(candidate.ParentPath, cancellationToken).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            return null;
        }

        var matches = files?.Where(file => IsTheScannedFile(file, candidate)).Take(2).ToList();
        return matches is { Count: 1 } ? matches[0].ObjectId : null;
    }

    /// <summary>
    /// The same name and creation date as the scan saw, and the same size when there is no date to tell them apart (what
    /// is unknown on either side isn't compared). T133: with Transfer to Mac or PC set to Automatic the iPhone converts
    /// HEIC to JPEG while it is read, and the size of that conversion changes from one read to the next: with the name
    /// and the date the same, another size is the same photo; the copy is then judged by its own structure.
    /// </summary>
    internal static bool IsTheScannedFile(WpdObjectInfo info, IPhoneMediaCandidate candidate)
    {
        if (!info.IsReadable || !string.Equals(info.OriginalFilename ?? info.Name, candidate.OriginalFilename, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var datesKnown = candidate.CreatedAtUtc is not null && info.CreatedAtUtc is not null;
        if (datesKnown && Math.Abs((info.CreatedAtUtc!.Value - candidate.CreatedAtUtc!.Value).TotalSeconds) >= 2)
        {
            return false;
        }

        return datesKnown || candidate.FileSize is null || info.Size is null || info.Size == candidate.FileSize;
    }

    /// <summary>The iPhone as found for the files so far: whether it is the scanned one, and its open device.</summary>
    private sealed record Connection(string? ScannedDeviceKey, bool IsScannedDevice, IWpdReadSession Session);

    private sealed class Batch(WpdIPhoneMediaTransferService owner) : IDisposable
    {
        public void Dispose()
        {
            owner.inBatch = false;
            owner.Close();
        }
    }

    private static string MapErrorCode(string code)
        => code switch
        {
            DiagnosticEventCodes.IPhoneWpdAccessDenied => IPhoneImportErrorCodes.AccessDenied,
            DiagnosticEventCodes.IPhoneWpdDeviceDisconnected => IPhoneImportErrorCodes.DeviceDisconnected,
            DiagnosticEventCodes.IPhoneWpdUnsupportedBackend => IPhoneImportErrorCodes.UnsupportedBackend,
            _ => code
        };

    private static IPhoneTransferResult Fail(
        IPhoneMediaCandidate candidate,
        DateTimeOffset startedAt,
        string errorCode,
        string errorMessage,
        string? stagingPath)
        => new(
            CandidateId: candidate.CandidateId,
            Success: false,
            StagingPath: stagingPath,
            BytesExpected: candidate.FileSize,
            BytesWritten: 0,
            StartedAtUtc: startedAt,
            FinishedAtUtc: DateTimeOffset.UtcNow,
            ErrorCode: errorCode,
            ErrorMessage: errorMessage);

    private static void TryDelete(LibraryPaths paths, string path)
    {
        try
        {
            ImportSourceSafetyGuard.EnsureSafeStagingCleanup(paths, path);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
