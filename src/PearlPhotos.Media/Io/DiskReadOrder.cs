using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PearlPhotos.Media;

/// <summary>
/// Orders files for one reading pass over a hard disk (T88). On a hard disk most of a small file's read is the head
/// moving; reading the files in the order they lie on the platter instead of folder order made the measured pass 1.3–1.9
/// times faster. The position is the file's first cluster (FSCTL_GET_RETRIEVAL_POINTERS, which needs no administrator
/// rights and does not read the file). Only on a local NTFS hard disk that is not on USB: on an SSD, a network share, a USB
/// disk, another file system or when the call fails, files are read by folder and name. Files are never read or changed here.
/// </summary>
public static class DiskReadOrder
{
    private static readonly ConcurrentDictionary<string, bool> VolumeVerdicts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when files under <paramref name="path"/> are on a local NTFS hard disk that is worth ordering.</summary>
    public static bool IsLocalHardDisk(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        var root = VolumeRoot(path);
        return root is not null && VolumeVerdicts.GetOrAdd(root, ProbeVolume);
    }

    /// <summary>
    /// The items in reading order: on a local hard disk by position on the disk; everything else (an SSD, a network share,
    /// a USB disk, a file whose position cannot be read) after that, by folder and name, which is about the order a
    /// folder's files were written in. The catalog's own order is not used: files indexed together share one timestamp and
    /// come in random order (by id), the slowest order there is for a hard disk.
    /// </summary>
    public static IReadOnlyList<T> Order<T>(IReadOnlyList<T> items, Func<T, string?> pathOf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(pathOf);
        if (items.Count < 2)
        {
            return items;
        }

        var keys = new (long Position, string Path, int Index)[items.Count];
        var failuresByVolume = new Dictionary<string, (int Read, int Failed)>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < items.Count; index++)
        {
            if ((index & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var path = pathOf(items[index]) ?? string.Empty;
            long? position = null;
            if (path.Length > 0 && IsLocalHardDisk(path) && VolumeRoot(path) is { } root)
            {
                // A volume that answers no position for its first files (seen in T88: the call refused on a whole disk)
                // is not asked again for every file; its files keep folder order.
                var tally = failuresByVolume.GetValueOrDefault(root);
                if (tally.Read > 0 || tally.Failed < 32)
                {
                    position = FirstCluster(path);
                    failuresByVolume[root] = position is null ? (tally.Read, tally.Failed + 1) : (tally.Read + 1, tally.Failed);
                }
            }

            keys[index] = (position ?? long.MaxValue, path, index);
        }

        Array.Sort(keys, static (left, right) =>
        {
            var byPosition = left.Position.CompareTo(right.Position);
            if (byPosition != 0)
            {
                return byPosition;
            }

            var byPath = StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
            return byPath != 0 ? byPath : left.Index.CompareTo(right.Index);
        });
        return keys.Select(key => items[key.Index]).ToList();
    }

    /// <summary>
    /// The first cluster of the file's data on its volume; -1 for a file small enough to live in the volume's file table;
    /// null when it cannot be read.
    /// </summary>
    public static long? FirstCluster(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        // Attributes only: the call needs no more, and an open that cannot read data is not scanned by antivirus.
        using var handle = CreateFileW(path, FileReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }

        // STARTING_VCN_INPUT_BUFFER in; the start of RETRIEVAL_POINTERS_BUFFER out: extent count, starting VCN, then the
        // first extent's next VCN and LCN. One extent is enough, so "more data" is fine.
        var input = new long[1];
        var output = new long[4];
        if (DeviceIoControl(handle, FsctlGetRetrievalPointers, input, sizeof(long), output, output.Length * sizeof(long), out _, IntPtr.Zero))
        {
            return output[3];
        }

        return Marshal.GetLastWin32Error() switch
        {
            ErrorMoreData => output[3],
            ErrorHandleEof => -1,
            _ => null
        };
    }

    private static string? VolumeRoot(string path)
    {
        var buffer = new char[512];
        try
        {
            return GetVolumePathNameW(Path.GetFullPath(path), buffer, buffer.Length) ? new string(buffer).TrimEnd('\0') : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool ProbeVolume(string root)
    {
        try
        {
            if (GetDriveTypeW(root) != DriveFixed)
            {
                return false;
            }

            var fileSystem = new char[64];
            if (!GetVolumeInformationW(root, null, 0, out _, out _, out _, fileSystem, fileSystem.Length)
                || !string.Equals(new string(fileSystem).TrimEnd('\0'), "NTFS", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var device = @"\\.\" + root.TrimEnd('\\');
            using var handle = CreateFileW(device, 0, FileShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return false;
            }

            // STORAGE_PROPERTY_QUERY { PropertyId, QueryType = PropertyStandardQuery, AdditionalParameters }.
            var descriptor = new byte[1024];
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, [StorageDeviceProperty, 0, 0], 12, descriptor, descriptor.Length, out var read, IntPtr.Zero)
                || read < 32)
            {
                return false;
            }

            // STORAGE_DEVICE_DESCRIPTOR.BusType: a disk on USB, FireWire, SD or a virtual disk keeps folder order.
            var busType = BitConverter.ToInt32(descriptor, 28);
            if (busType is not (BusTypeScsi or BusTypeAtapi or BusTypeAta or BusTypeRaid or BusTypeSas or BusTypeSata or BusTypeSpaces or BusTypeNvme))
            {
                return false;
            }

            // DEVICE_SEEK_PENALTY_DESCRIPTOR.IncursSeekPenalty: only a disk whose head moves gains from the order.
            var seek = new byte[12];
            return DeviceIoControl(handle, IoctlStorageQueryProperty, [StorageDeviceSeekPenaltyProperty, 0, 0], 12, seek, seek.Length, out var seekRead, IntPtr.Zero)
                && seekRead >= 9
                && seek[8] != 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private const uint FileReadAttributes = 0x80;
    private const uint FileShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint DriveFixed = 3;
    private const uint FsctlGetRetrievalPointers = 0x00090073;
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int StorageDeviceProperty = 0;
    private const int StorageDeviceSeekPenaltyProperty = 7;
    private const int ErrorHandleEof = 38;
    private const int ErrorMoreData = 234;
    private const int BusTypeScsi = 1;
    private const int BusTypeAtapi = 2;
    private const int BusTypeAta = 3;
    private const int BusTypeRaid = 8;
    private const int BusTypeSas = 10;
    private const int BusTypeSata = 11;
    private const int BusTypeSpaces = 16;
    private const int BusTypeNvme = 17;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, long[] input, int inputSize, long[] output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, int[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNameW(string fileName, char[] volumePath, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveTypeW(string root);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(
        string root,
        char[]? volumeName,
        int volumeNameLength,
        out uint serialNumber,
        out uint maxComponentLength,
        out uint flags,
        char[] fileSystemName,
        int fileSystemNameLength);
}
