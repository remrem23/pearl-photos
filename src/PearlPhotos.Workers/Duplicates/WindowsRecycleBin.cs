using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Workers;

/// <summary>
/// The Windows Recycle Bin through the Shell's <c>IFileOperation</c> (the API Explorer uses), with three safeguards
/// against the Shell's silent fallback of deleting permanently on volumes without a Recycle Bin (removable and network
/// drives, <c>subst</c> drives, a disabled or too small Recycle Bin):
/// <list type="number">
/// <item><see cref="Check"/>, on the file's real volume (its final path after every link, then that path's volume
/// mount point): a local fixed volume with a known volume GUID, <c>SHQueryRecycleBin</c> succeeds, the Recycle Bin is
/// not turned off (NoRecycleFiles policy, NukeOnDelete) and the file is smaller than its maximum size (RecycleBinSize
/// policy, else MaxCapacity, else a conservative 5 % of the volume). Anything unknown means "not available".</item>
/// <item>During the operation a progress sink refuses (<c>E_ABORT</c>) any delete the Shell does not mark as
/// "recycle" (<c>TSF_DELETE_RECYCLE_IF_POSSIBLE</c>), so nothing is ever deleted permanently.</item>
/// <item>Afterwards a file counts as recycled only if the Shell reports the new item in the Recycle Bin and the file is
/// gone from its path; a file that is gone without that report is reported as an incident.</item>
/// </list>
/// The files of one copy (photo and Live Photo movie) are deleted by their real paths in one operation. Flags:
/// FOFX_RECYCLEONDELETE | FOF_ALLOWUNDO, and FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI so no Windows dialog
/// opens over Pearl. Runs on its own STA thread, as IFileOperation requires, with a time limit. No NuGet dependency.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRecycleBin : IRecycleBin
{
    private const uint DriveFixed = 3;
    private const uint FofSilent = 0x0004;
    private const uint FofNoConfirmation = 0x0010;
    private const uint FofAllowUndo = 0x0040;
    private const uint FofNoErrorUi = 0x0400;
    private const uint FofxRecycleOnDelete = 0x00080000;
    private const uint FofxEarlyFailure = 0x00100000;
    private const uint TsfDeleteRecycleIfPossible = 0x0080;
    private const uint SigdnFileSysPath = 0x80058000;
    private const int EAbort = unchecked((int)0x80004004);

    /// <summary>When the Recycle Bin's maximum size is not set for a volume, assume this share of the volume.</summary>
    private const double DefaultCapacityShare = 0.05;

    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromMinutes(2);

    private readonly bool checkVolumeFirst;
    private readonly bool resolveFinalPath;
    private readonly TimeSpan timeout;
    private readonly Func<IReadOnlyList<string>, IReadOnlyList<RecycleOutcome>>? operationForTest;

    public WindowsRecycleBin()
        : this(checkVolumeFirst: true)
    {
    }

    /// <summary>
    /// Safety tests only: skip safeguard 1, hand the Shell the path as given instead of the real one (so a <c>subst</c>
    /// path reaches it and safeguard 2 must act), change the time limit, or replace the Shell operation.
    /// </summary>
    internal WindowsRecycleBin(
        bool checkVolumeFirst,
        TimeSpan? timeout = null,
        Func<IReadOnlyList<string>, IReadOnlyList<RecycleOutcome>>? operationForTest = null,
        bool resolveFinalPath = true)
    {
        this.checkVolumeFirst = checkVolumeFirst;
        this.resolveFinalPath = resolveFinalPath;
        this.timeout = timeout ?? DefaultTimeout;
        this.operationForTest = operationForTest;
    }

    public RecycleBinAvailability Check(string path, long size)
    {
        var final = PearlPhotos.Core.FileSystemLinks.TryGetFinalPath(path);
        if (final is null)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleUnknownLocation);
        }

        if (final.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleNetworkLocation);
        }

        var volumeBuffer = new char[1024];
        if (!GetVolumePathNameW(final, volumeBuffer, volumeBuffer.Length))
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleUnknownDrive);
        }

        var volume = new string(volumeBuffer).TrimEnd('\0');
        if (!volume.EndsWith('\\'))
        {
            volume += '\\';
        }

        if (GetDriveTypeW(volume) != DriveFixed)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleRemovableDrive);
        }

        var guidBuffer = new char[64];
        if (!GetVolumeNameForVolumeMountPointW(volume, guidBuffer, guidBuffer.Length))
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleUnknownBin);
        }

        var volumeName = new string(guidBuffer).TrimEnd('\0');
        var start = volumeName.IndexOf('{');
        var end = volumeName.IndexOf('}');
        if (start < 0 || end <= start)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleUnknownBin);
        }

        var info = new ShQueryRbInfo { cbSize = Marshal.SizeOf<ShQueryRbInfo>() };
        if (SHQueryRecycleBinW(volume, ref info) != 0)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleNoBinOnDrive);
        }

        var policy = ReadPolicy();
        if (policy.NoRecycleFiles)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleTurnedOffPc);
        }

        using var settings = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{volumeName[start..(end + 1)]}");
        if (settings?.GetValue("NukeOnDelete") is int nuke && nuke != 0)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleTurnedOffDrive);
        }

        if (!GetDiskFreeSpaceExW(volume, out _, out var volumeBytes, out _) || volumeBytes == 0)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleUnknownSize);
        }

        // The policy wins over the per-drive setting; without either, assume the default share of the volume.
        double capacity = policy.RecycleBinSizePercent is { } percent
            ? volumeBytes * (percent / 100.0)
            : settings?.GetValue("MaxCapacity") is int megabytes && megabytes > 0
                ? megabytes * 1024.0 * 1024.0
                : volumeBytes * DefaultCapacityShare;
        if (size >= capacity)
        {
            return RecycleBinAvailability.Unavailable(Strings.DuplicateRemoval_RecycleFileTooLarge);
        }

        return RecycleBinAvailability.Available;
    }

    public IReadOnlyList<RecycleOutcome> MoveToRecycleBin(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return [];
        }

        IReadOnlyList<RecycleOutcome>? outcomes = null;
        Exception? failure = null;
        var finished = new TaskCompletionSource<IReadOnlyList<RecycleOutcome>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                outcomes = operationForTest is not null ? operationForTest(paths) : RecycleTogether(paths);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                finished.TrySetResult(outcomes is not null && failure is null ? outcomes : ByDisk(paths, failure));
            }
        })
        {
            IsBackground = true,
            Name = "Pearl Recycle Bin"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(timeout))
        {
            // The Shell may still finish later; whatever it does, it can only recycle (safeguard 2 stays in place).
            // Its real outcomes arrive through LateResult.
            return paths.Select(path => new RecycleOutcome(path, RecycleStatus.TimedOut, "Windows did not finish moving the file to the Recycle Bin in time.")
                {
                    LateResult = finished.Task
                })
                .ToList();
        }

        return outcomes is not null && failure is null ? outcomes : ByDisk(paths, failure);
    }

    /// <summary>An error inside the Shell operation: each file reported by what is on disk now.</summary>
    private static IReadOnlyList<RecycleOutcome> ByDisk(IReadOnlyList<string> paths, Exception? failure)
    {
        var reason = PearlText.Format(Strings.DuplicateRemoval_RecycleOperationFailed, failure?.Message ?? Strings.DuplicateRemoval_RecycleNoResult);
        return paths.Select(path => File.Exists(path)
                ? new RecycleOutcome(path, RecycleStatus.NotMoved, reason)
                : new RecycleOutcome(path, RecycleStatus.GoneWithoutConfirmation, reason))
            .ToList();
    }

    private IReadOnlyList<RecycleOutcome> RecycleTogether(IReadOnlyList<string> paths)
    {
        // Resolve each file to its real path (no subst letter, junction or symbolic link in it) and check it first.
        var finals = new List<string>();
        foreach (var path in paths)
        {
            var final = resolveFinalPath ? PearlPhotos.Core.FileSystemLinks.TryGetFinalPath(path) : Path.GetFullPath(path);
            if (!File.Exists(path) || final is null)
            {
                return NotMoved(paths, PearlText.Format(Strings.DuplicateRemoval_RecycleFileNotThere, Path.GetFileName(path)));
            }

            if (checkVolumeFirst)
            {
                var availability = Check(final, new FileInfo(final).Length);
                if (!availability.IsAvailable)
                {
                    return NotMoved(paths, availability.Reason);
                }
            }

            finals.Add(final);
        }

        IFileOperation? operation = null;
        var items = new List<IShellItem>();
        var sink = new RecycleOnlySink();
        try
        {
            operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"), throwOnError: true)!)!;
            operation.SetOperationFlags(FofxRecycleOnDelete | FofAllowUndo | FofSilent | FofNoConfirmation | FofNoErrorUi | FofxEarlyFailure);
            foreach (var final in finals)
            {
                var hr = SHCreateItemFromParsingName(final, IntPtr.Zero, typeof(IShellItem).GUID, out var item);
                if (hr != 0 || item is null)
                {
                    return NotMoved(paths, PearlText.Format(Strings.DuplicateRemoval_RecycleCouldNotOpen, Path.GetFileName(final), hr));
                }

                items.Add(item);
            }

            var cookie = operation.Advise(sink);
            try
            {
                foreach (var item in items)
                {
                    operation.DeleteItem(item, null);
                }

                operation.PerformOperations();
            }
            finally
            {
                operation.Unadvise(cookie);
            }
        }
        finally
        {
            foreach (var item in items)
            {
                Marshal.FinalReleaseComObject(item);
            }

            if (operation is not null)
            {
                Marshal.FinalReleaseComObject(operation);
            }
        }

        return paths.Select((path, index) =>
        {
            var final = finals[index];
            if (File.Exists(final))
            {
                return new RecycleOutcome(path, RecycleStatus.NotMoved, sink.RefusedPermanentDelete.Contains(final)
                    ? Strings.DuplicateRemoval_RecycleWouldDelete
                    : Strings.DuplicateRemoval_RecycleNotMoved);
            }

            return sink.Recycled.Contains(final)
                ? new RecycleOutcome(path, RecycleStatus.Recycled, null)
                : new RecycleOutcome(path, RecycleStatus.GoneWithoutConfirmation, "The file left its folder but Windows did not confirm it is in the Recycle Bin.");
        }).ToList();
    }

    private static IReadOnlyList<RecycleOutcome> NotMoved(IReadOnlyList<string> paths, string? reason)
        => paths.Select(path => new RecycleOutcome(path, RecycleStatus.NotMoved, reason)).ToList();

    private static (bool NoRecycleFiles, int? RecycleBinSizePercent) ReadPolicy()
    {
        const string policy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        var noRecycle = false;
        int? percent = null;
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var key = hive.OpenSubKey(policy);
            if (key?.GetValue("NoRecycleFiles") is int value && value != 0)
            {
                noRecycle = true;
            }

            if (percent is null && key?.GetValue("RecycleBinSize") is int size && size >= 0)
            {
                percent = Math.Min(size, 100);
            }
        }

        return (noRecycle, percent);
    }

    private static string? DisplayPath(IShellItem item)
    {
        try
        {
            item.GetDisplayName(SigdnFileSysPath, out var path);
            return path;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>Lets a delete through only when the Shell is going to recycle it; records what happened to each file.</summary>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class RecycleOnlySink : IFileOperationProgressSink
    {
        public HashSet<string> RefusedPermanentDelete { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Recycled { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int PreDeleteItem(uint dwFlags, IShellItem psiItem)
        {
            if ((dwFlags & TsfDeleteRecycleIfPossible) == 0)
            {
                if (DisplayPath(psiItem) is { } path)
                {
                    RefusedPermanentDelete.Add(path);
                }

                return EAbort;
            }

            return 0;
        }

        public int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated)
        {
            // Success codes of the copy engine are not only S_OK: a recycled file reports
            // COPYENGINE_S_DONT_PROCESS_CHILDREN (0x00270008). The new item is the file in the Recycle Bin.
            if (hrDelete >= 0 && psiNewlyCreated is not null && DisplayPath(psiItem) is { } path)
            {
                Recycled.Add(path);
            }

            return 0;
        }

        public int StartOperations() => 0;

        public int FinishOperations(int hrResult) => 0;

        public int PreRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName) => EAbort;

        public int PostRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName, int hrRename, IShellItem? psiNewlyCreated) => 0;

        public int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => EAbort;

        public int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrMove, IShellItem? psiNewlyCreated) => 0;

        public int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => EAbort;

        public int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated) => 0;

        public int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName) => EAbort;

        public int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName, string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem) => 0;

        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => 0;

        public int ResetTimer() => 0;

        public int PauseTimer() => 0;

        public int ResumeTimer() => 0;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ShQueryRbInfo
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveTypeW(string lpRootPathName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string lpszFileName, char[] lpszVolumePathName, int cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string lpszVolumeMountPoint, char[] lpszVolumeName, int cchBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string lpDirectoryName, out ulong lpFreeBytesAvailable, out ulong lpTotalNumberOfBytes, out ulong lpTotalNumberOfFreeBytes);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string pszRootPath, ref ShQueryRbInfo pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);
}

[ComImport]
[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[ComVisible(true)]
public interface IShellItem
{
    void BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);

    void GetParent(out IShellItem ppsi);

    void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);

    void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);

    void Compare(IShellItem psi, uint hint, out int piOrder);
}

[ComImport]
[Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[ComVisible(true)]
public interface IFileOperation
{
    uint Advise(IFileOperationProgressSink pfops);

    void Unadvise(uint dwCookie);

    void SetOperationFlags(uint dwOperationFlags);

    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);

    void SetProgressDialog(IntPtr popd);

    void SetProperties(IntPtr pproparray);

    void SetOwnerWindow(IntPtr hwndOwner);

    void ApplyPropertiesToItem(IShellItem psiItem);

    void ApplyPropertiesToItems([MarshalAs(UnmanagedType.Interface)] object punkItems);

    void RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IFileOperationProgressSink? pfopsItem);

    void RenameItems([MarshalAs(UnmanagedType.Interface)] object pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);

    void MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IFileOperationProgressSink? pfopsItem);

    void MoveItems([MarshalAs(UnmanagedType.Interface)] object punkItems, IShellItem psiDestinationFolder);

    void CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszCopyName, IFileOperationProgressSink? pfopsItem);

    void CopyItems([MarshalAs(UnmanagedType.Interface)] object punkItems, IShellItem psiDestinationFolder);

    void DeleteItem(IShellItem psiItem, IFileOperationProgressSink? pfopsItem);

    void DeleteItems([MarshalAs(UnmanagedType.Interface)] object punkItems);

    void NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, IFileOperationProgressSink? pfopsItem);

    [PreserveSig]
    int PerformOperations();

    void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
}

[ComImport]
[Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[ComVisible(true)]
public interface IFileOperationProgressSink
{
    [PreserveSig]
    int StartOperations();

    [PreserveSig]
    int FinishOperations(int hrResult);

    [PreserveSig]
    int PreRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);

    [PreserveSig]
    int PostRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrRename, IShellItem? psiNewlyCreated);

    [PreserveSig]
    int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);

    [PreserveSig]
    int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrMove, IShellItem? psiNewlyCreated);

    [PreserveSig]
    int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);

    [PreserveSig]
    int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated);

    [PreserveSig]
    int PreDeleteItem(uint dwFlags, IShellItem psiItem);

    [PreserveSig]
    int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated);

    [PreserveSig]
    int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);

    [PreserveSig]
    int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem);

    [PreserveSig]
    int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);

    [PreserveSig]
    int ResetTimer();

    [PreserveSig]
    int PauseTimer();

    [PreserveSig]
    int ResumeTimer();
}
