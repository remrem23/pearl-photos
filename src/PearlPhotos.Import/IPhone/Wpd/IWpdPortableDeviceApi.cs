namespace PearlPhotos.Import;

public interface IWpdPortableDeviceApi
{
    Task<IReadOnlyList<WpdDeviceInfo>> ListDevicesAsync(CancellationToken cancellationToken = default);

    Task<WpdObjectTraversalResult> ListObjectsAsync(
        string deviceId,
        int maxDepth,
        int maxItems,
        CancellationToken cancellationToken = default);

    Task<long> CopyObjectToFileAsync(
        string deviceId,
        string objectId,
        string destinationPath,
        long? expectedBytes = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One object's properties (name, size, dates), to check that an object id still names the file that was scanned
    /// before reading it (T58: iOS object ids are small session-local numbers, so another iPhone has the same ids for
    /// other files). An object that isn't there comes back unreadable. Implementations that can't tell throw
    /// <see cref="NotSupportedException"/>.
    /// </summary>
    Task<WpdObjectInfo> GetObjectInfoAsync(string deviceId, string objectId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    /// <summary>
    /// The device opened once (read-only, as every open) for many reads in a row: an import's files (T71). Opening an
    /// iPhone for each file cost the iPhone XS session tens of milliseconds per file. Implementations that can't keep a
    /// device open get one open per call, as before.
    /// </summary>
    IWpdReadSession OpenReadSession(string deviceId) => new PerCallReadSession(this, deviceId);

    /// <summary>
    /// The device opened once (read-only) for a scan that reads folder by folder and saves as it goes (T73b).
    /// Implementations that can't throw <see cref="NotSupportedException"/>, and the whole-device scan is used.
    /// </summary>
    IWpdScanSession OpenScanSession(string deviceId) => throw new NotSupportedException();
}

/// <summary>A photo folder in this connection: its path as scans name it ("Internal Storage/202501__") and its object id now.</summary>
public sealed record WpdPhotoFolder(string Path, string ObjectId);

/// <summary>
/// Reads an iPhone folder by folder (T73b). Listing a folder's ids is cheap (T73a: 0.3 ms an object, cold); reading an
/// object's properties the first time in a connection is what costs (13 ms on the iPhone XS, 47 ms on the 15 Pro).
/// </summary>
public interface IWpdScanSession : IDisposable
{
    /// <summary>The folders that hold photos, known by their names (month or 1nnAPPLE folders) without reading a file.</summary>
    Task<IReadOnlyList<WpdPhotoFolder>> ListPhotoFoldersAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ListIdsAsync(WpdPhotoFolder folder, CancellationToken cancellationToken = default);

    /// <summary>The scan's properties of these objects of the folder, in their order; files that can't be read come back unreadable.</summary>
    Task<IReadOnlyList<WpdObjectInfo>> ReadObjectsAsync(WpdPhotoFolder folder, IReadOnlyList<string> ids, CancellationToken cancellationToken = default);

    /// <summary>Whether any of these numbers outside a listing is a photo, a video or a photo folder (T73c: the listing is short).</summary>
    Task<bool> AnyMissingFromListingAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default) => Task.FromResult(false);
}

/// <summary>Reads from one opened device. Disposing it closes the device.</summary>
public interface IWpdReadSession : IDisposable
{
    Task<long> CopyObjectToFileAsync(string objectId, string destinationPath, long? expectedBytes = null, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IWpdPortableDeviceApi.GetObjectInfoAsync"/>
    Task<WpdObjectInfo> GetObjectInfoAsync(string objectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The files in a folder of this connection, found by the path a scan saw ("Internal Storage/202501__"), with their
    /// properties; null when the folder isn't there. An iPhone numbers its objects anew on each connection (T73a), so a
    /// file an earlier scan saw is found again here by folder, name and size (T75). Each folder is read once a session.
    /// Implementations that can't list throw <see cref="NotSupportedException"/>.
    /// </summary>
    Task<IReadOnlyList<WpdObjectInfo>?> ListFolderAsync(string folderPath, CancellationToken cancellationToken = default);
}

internal sealed class PerCallReadSession(IWpdPortableDeviceApi api, string deviceId) : IWpdReadSession
{
    public Task<long> CopyObjectToFileAsync(string objectId, string destinationPath, long? expectedBytes = null, CancellationToken cancellationToken = default)
        => api.CopyObjectToFileAsync(deviceId, objectId, destinationPath, expectedBytes, cancellationToken);

    public Task<WpdObjectInfo> GetObjectInfoAsync(string objectId, CancellationToken cancellationToken = default)
        => api.GetObjectInfoAsync(deviceId, objectId, cancellationToken);

    public Task<IReadOnlyList<WpdObjectInfo>?> ListFolderAsync(string folderPath, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public void Dispose()
    {
    }
}
