using System.Security.Cryptography;
using PearlPhotos.Core;

namespace PearlPhotos.Workers;

/// <summary>Size, modification time and attributes of a file at one moment.</summary>
public readonly record struct FileFacts(long Length, long MtimeTicks, FileAttributes Attributes)
{
    // FILE_ATTRIBUTE_RECALL_ON_OPEN and FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS: reading would fetch the file from the cloud.
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes CloudOnlyAttributes = FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess;

    /// <summary>A cloud-only placeholder (OneDrive "files on demand"); reading it would download it.</summary>
    public bool IsCloudOnly => (Attributes & CloudOnlyAttributes) != 0;

    /// <summary>When the file was made on this disk (UTC ticks; T129 shows it beside the copy).</summary>
    public long? CreationTicks { get; init; }

    public static FileFacts? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileFacts(info.Length, info.LastWriteTimeUtc.Ticks, info.Attributes) { CreationTicks = info.CreationTimeUtc.Ticks } : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>
/// Reads a whole file once to compute its SHA-256 (lowercase hex, as imports store it): sequential 1 MB reads that share
/// read, write and delete with other programs, cancellable between blocks, stepping aside for input on long files.
/// Never writes.
/// </summary>
public static class FileContentHasher
{
    public const int BufferSize = 1024 * 1024;

    private const long YieldEveryBytes = 64L * 1024 * 1024;

    public static async Task<string> ComputeSha256Async(string path, bool yieldToInput, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (yieldToInput)
        {
            // T128: background hashing reads behind the person's own reads (Windows' very low I/O priority).
            PearlPhotos.Storage.PhotoBackupDisk.LowerPriority(stream.SafeFileHandle);
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long sinceYield = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            sinceYield += read;
            if (yieldToInput && sinceYield >= YieldEveryBytes)
            {
                sinceYield = 0;
                await InteractionGovernor.WaitForQuietAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
