using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed class WindowsIPhoneMediaTransferService : IIPhoneMediaTransferService
{
    private readonly IStagingPathService stagingPathService;
    private readonly IIPhoneMediaTransferService wpdTransferService;

    public WindowsIPhoneMediaTransferService(
        IStagingPathService? stagingPathService = null,
        IIPhoneMediaTransferService? wpdTransferService = null)
    {
        this.stagingPathService = stagingPathService ?? new StagingPathService();
        this.wpdTransferService = wpdTransferService ?? new WpdIPhoneMediaTransferService(stagingPathService: this.stagingPathService);
    }

    public IDisposable BeginTransfers() => wpdTransferService.BeginTransfers();

    public async Task<IPhoneTransferResult> TransferToStagingAsync(
        LibraryPaths libraryPaths,
        IPhoneMediaCandidate candidate,
        string importSessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        ArgumentNullException.ThrowIfNull(candidate);
        if (string.IsNullOrWhiteSpace(importSessionId))
        {
            throw new ArgumentException("Import session id cannot be empty.", nameof(importSessionId));
        }

        var startedAt = DateTimeOffset.UtcNow;
        var stagingPath = stagingPathService.GetCandidateStagingPath(
            libraryPaths,
            importSessionId,
            candidate.CandidateId,
            candidate.OriginalFilename);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stagingPath)!);
            TryDelete(libraryPaths, stagingPath);

            if (candidate.AccessStatus == IPhoneMediaAccessStatus.ICloudOnlyPossible)
            {
                return Fail(
                    candidate,
                    startedAt,
                    IPhoneImportErrorCodes.PossiblyInICloud,
                    "The iPhone media item appears unavailable locally. The original may need to be downloaded on the iPhone first.",
                    stagingPath: null);
            }

            if (string.IsNullOrWhiteSpace(candidate.SourcePath))
            {
                return await wpdTransferService.TransferToStagingAsync(libraryPaths, candidate, importSessionId, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!File.Exists(candidate.SourcePath))
            {
                return await wpdTransferService.TransferToStagingAsync(libraryPaths, candidate, importSessionId, cancellationToken)
                    .ConfigureAwait(false);
            }

            var sourceInfo = new FileInfo(candidate.SourcePath);
            await using var source = new FileStream(
                candidate.SourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 128 * 1024,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var destination = new FileStream(
                stagingPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 128 * 1024,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan);

            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            var bytesWritten = destination.Length;
            return new IPhoneTransferResult(
                CandidateId: candidate.CandidateId,
                Success: true,
                StagingPath: stagingPath,
                BytesExpected: candidate.FileSize ?? sourceInfo.Length,
                BytesWritten: bytesWritten,
                StartedAtUtc: startedAt,
                FinishedAtUtc: DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException)
        {
            TryDelete(libraryPaths, stagingPath);
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            TryDelete(libraryPaths, stagingPath);
            return Fail(candidate, startedAt, IPhoneImportErrorCodes.AccessDenied, ex.Message, stagingPath: null);
        }
        catch (IOException ex)
        {
            TryDelete(libraryPaths, stagingPath);
            return Fail(candidate, startedAt, ClassifyIoError(ex.Message), ex.Message, stagingPath: null);
        }
    }

    private static string ClassifyIoError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return IPhoneImportErrorCodes.CopyFailed;
        }

        var normalized = message.ToLowerInvariant();
        if (normalized.Contains("disconnect", StringComparison.Ordinal)
            || normalized.Contains("not ready", StringComparison.Ordinal)
            || normalized.Contains("device", StringComparison.Ordinal))
        {
            return IPhoneImportErrorCodes.DeviceDisconnected;
        }

        if (normalized.Contains("cloud", StringComparison.Ordinal)
            || normalized.Contains("offline", StringComparison.Ordinal)
            || normalized.Contains("placeholder", StringComparison.Ordinal)
            || normalized.Contains("unavailable", StringComparison.Ordinal))
        {
            return IPhoneImportErrorCodes.PossiblyInICloud;
        }

        return IPhoneImportErrorCodes.CopyFailed;
    }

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
