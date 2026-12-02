using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PearlPhotos.Core;

/// <summary>The physical identity of a file: its volume and its file id on that volume (the same through any path).</summary>
public readonly record struct FileIdentity(ulong VolumeSerialNumber, ulong FileIdHigh, ulong FileIdLow)
{
    /// <summary>
    /// A short form: a 32-bit volume serial number or a file id whose upper 64 bits are zero. Windows gives this form
    /// through the classic file information (and some file systems or old network servers only give this one), while the
    /// same NTFS file read through FILE_ID_INFO has a 64-bit serial whose lower 32 bits are the classic serial and a
    /// 128-bit id whose lower 64 bits are the classic index.
    /// </summary>
    public bool HasShortForm => VolumeSerialNumber <= uint.MaxValue || FileIdHigh == 0;

    /// <summary>
    /// Whether two identities name the same file, whichever way each was read: when either is in the short form, the
    /// lower 32 bits of the serial and the lower 64 bits of the id are compared; otherwise all of them.
    /// </summary>
    public static bool SameFile(FileIdentity a, FileIdentity b)
        => a == b
           || ((a.HasShortForm || b.HasShortForm)
               && (uint)a.VolumeSerialNumber == (uint)b.VolumeSerialNumber
               && a.FileIdLow == b.FileIdLow);

    public override string ToString() => $"{VolumeSerialNumber:X16}:{FileIdHigh:X16}{FileIdLow:X16}";
}

/// <summary>
/// Links and physical identity on Windows. Two paths can name the same file (a <c>subst</c> drive letter, a network
/// share of a local folder, a junction, a symbolic link, a volume mount point); only the volume and file id tell. Files
/// are opened for attributes only (no read, so a cloud-only placeholder is not downloaded), shared with everyone.
/// </summary>
public static class FileSystemLinks
{
    private const uint FileReadAttributes = 0x80;
    private const uint FileShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const int FileIdInfoClass = 18;
    private const int FileAttributeTagInfoClass = 9;
    private const uint NameSurrogateBit = 0x20000000;

    /// <summary>
    /// The identity of the file or folder at <paramref name="path"/> after following every link, or null when it cannot be
    /// determined (missing, inaccessible, not Windows).
    /// </summary>
    public static FileIdentity? TryGetIdentity(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var handle = Open(path, openReparsePoint: false);
        if (handle is null)
        {
            return null;
        }

        if (GetFileInformationByHandleEx(handle, FileIdInfoClass, out FileIdInfo info, (uint)Marshal.SizeOf<FileIdInfo>()))
        {
            return new FileIdentity(info.VolumeSerialNumber, info.FileIdHigh, info.FileIdLow);
        }

        // File systems without 128-bit ids (for example FAT): the classic 64-bit index. Compare with SameFile.
        return ReadClassic(handle);
    }

    /// <summary>The classic (short) identity only; for tests that compare both forms of one file.</summary>
    internal static FileIdentity? TryGetClassicIdentity(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var handle = Open(path, openReparsePoint: false);
        return handle is null ? null : ReadClassic(handle);
    }

    private static FileIdentity? ReadClassic(SafeFileHandle handle)
        => GetFileInformationByHandle(handle, out var classic)
            ? new FileIdentity(classic.VolumeSerialNumber, 0, ((ulong)classic.FileIndexHigh << 32) | classic.FileIndexLow)
            : null;

    /// <summary>
    /// The real path of the file after following every link (<c>subst</c>, junctions, symbolic links, mapped drives), without
    /// the <c>\\?\</c> prefix; a network file starts with <c>\\</c>. Null when it cannot be resolved.
    /// </summary>
    public static string? TryGetFinalPath(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var handle = Open(path, openReparsePoint: false);
        if (handle is null)
        {
            return null;
        }

        var buffer = new char[1024];
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            return null;
        }

        var final = new string(buffer, 0, (int)length);
        if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + final[8..];
        }

        return final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..] : final;
    }

    /// <summary>
    /// The entry itself (not what it points to) is a junction, symbolic link or volume mount point: a "name surrogate"
    /// reparse point. Cloud-file placeholders (OneDrive) are reparse points too but not name surrogates, so they are not
    /// links. Null when the tag cannot be read.
    /// </summary>
    public static bool? IsLink(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                return new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        using var handle = Open(path, openReparsePoint: true);
        if (handle is null)
        {
            return null;
        }

        if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out FileAttributeTagInfo tag, (uint)Marshal.SizeOf<FileAttributeTagInfo>()))
        {
            return null;
        }

        return (tag.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0 && (tag.ReparseTag & NameSurrogateBit) != 0;
    }

    private static SafeFileHandle? Open(string path, bool openReparsePoint)
    {
        try
        {
            var handle = CreateFileW(
                path,
                FileReadAttributes,
                FileShareAll,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics | (openReparsePoint ? FileFlagOpenReparsePoint : 0),
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                return null;
            }

            return handle;
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    // BY_HANDLE_FILE_INFORMATION: FILETIME members are two DWORDs (4-byte aligned), so the struct is packed at 4 (52 bytes).
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass, out FileIdInfo lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass, out FileAttributeTagInfo lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, char[] lpszFilePath, uint cchFilePath, uint dwFlags);
}
