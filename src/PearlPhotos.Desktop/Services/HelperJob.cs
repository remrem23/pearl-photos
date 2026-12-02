using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PearlPhotos.Desktop;

/// <summary>
/// T92 (T85 review, 8): the iPhone helper processes belong to one Windows job object of Pearl's, set to end every process
/// in it when the job's last handle closes, which is when Pearl's process ends, however it ends. Before, a helper started
/// by an import or a scan read on without a window for up to 48 hours after Pearl was closed, holding the library's write
/// lock. Pearl also counts the helper runs, so closing can wait a moment for them to finish the item they are on.
/// </summary>
public static class HelperJob
{
    private static readonly Lazy<SafeFileHandle?> Job = new(CreateJob);
    private static int running;

    /// <summary>Puts the process in Pearl's job (nothing happens when the job could not be made).</summary>
    public static void Assign(Process process)
    {
        try
        {
            if (Job.Value is { IsInvalid: false } job)
            {
                AssignProcessToJobObject(job, process.Handle);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // The process may already have ended.
        }
    }

    /// <summary>Counts a helper run until the returned handle is disposed (when the run has ended).</summary>
    public static IDisposable Track()
    {
        Interlocked.Increment(ref running);
        return new RunHandle();
    }

    /// <summary>The helper runs not yet ended.</summary>
    public static int RunningCount => Volatile.Read(ref running);

    private sealed class RunHandle : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                Interlocked.Decrement(ref running);
            }
        }
    }

    /// <summary>Waits up to <paramref name="limit"/> for every helper to end (after they were asked to stop).</summary>
    public static async Task WaitForHelpersAsync(TimeSpan limit)
    {
        var deadline = DateTime.UtcNow + limit;
        while (RunningCount > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    /// <summary>True when the process is in Pearl's job, so it ends with Pearl (for tests).</summary>
    internal static bool Holds(Process process)
        => Job.Value is { IsInvalid: false } job && IsProcessInJob(process.Handle, job, out var inJob) && inJob;

    private static SafeFileHandle? CreateJob()
    {
        try
        {
            var job = CreateJobObjectW(IntPtr.Zero, null);
            if (job.IsInvalid)
            {
                return null;
            }

            var limits = new JobObjectExtendedLimitInformation { BasicLimitInformation = new JobObjectBasicLimitInformation { LimitFlags = KillOnJobClose } };
            var size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
            var pointer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(limits, pointer, false);
                if (!SetInformationJobObject(job, ExtendedLimitInformation, pointer, (uint)size))
                {
                    job.Dispose();
                    return null;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }

            // Kept open for the life of the process: Windows closes it, and ends the helpers, when Pearl ends.
            return job;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private const uint KillOnJobClose = 0x2000;
    private const int ExtendedLimitInformation = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr process, SafeFileHandle job, out bool result);
}
