using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface IIPhoneMediaTransferService
{
    Task<IPhoneTransferResult> TransferToStagingAsync(
        LibraryPaths libraryPaths,
        IPhoneMediaCandidate candidate,
        string importSessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Transfers that follow until the result is disposed belong to one import (T71): the iPhone is looked up and opened
    /// once for all of them instead of once per file. Services that keep nothing open between files ignore it.
    /// </summary>
    IDisposable BeginTransfers() => NoTransferBatch.Instance;
}

internal sealed class NoTransferBatch : IDisposable
{
    public static readonly NoTransferBatch Instance = new();

    public void Dispose()
    {
    }
}

