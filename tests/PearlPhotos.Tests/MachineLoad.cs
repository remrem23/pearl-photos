using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace PearlPhotos.Tests;

/// <summary>
/// T182: how busy the computer was while a timing test measured, for its failure message: a slow measure on a busy
/// computer ("other programs used 70% of the CPU") is told apart from a slow Pearl ("the computer was free"). Started
/// before the measure, described at the assertion. The limits of the tests are not touched by it.
/// </summary>
public sealed class MachineLoad
{
    /// <summary>Other programs above this share of the whole CPU: the computer is called busy.</summary>
    public const double BusyOthersPercent = 40;

    private readonly Stopwatch watch = Stopwatch.StartNew();
    private readonly CpuTimes? machineStart = CpuTimes.Read();
    private readonly TimeSpan processStart = Process.GetCurrentProcess().TotalProcessorTime;
    private readonly TimeSpan gcPauseStart = GC.GetTotalPauseDuration();
    private readonly int gen2Start = GC.CollectionCount(2);
    private readonly Dictionary<int, (string Name, TimeSpan Cpu)> othersStart = OtherProcesses();

    private MachineLoad()
    {
    }

    public static MachineLoad Start() => new();

    /// <summary>The computer's CPU in use (all cores, 0-100), this test process's part of it, and the rest.</summary>
    public (double Machine, double Process, double Others)? CpuPercent()
    {
        var elapsed = watch.Elapsed;
        if (machineStart is not { } start || CpuTimes.Read() is not { } now || elapsed <= TimeSpan.Zero)
        {
            return null;
        }

        var total = now.Total - start.Total;
        var machine = total <= 0 ? 0 : 100.0 * (total - (now.Idle - start.Idle)) / total;
        var process = 100.0 * (Process.GetCurrentProcess().TotalProcessorTime - processStart).TotalMilliseconds
                      / (elapsed.TotalMilliseconds * Environment.ProcessorCount);
        machine = Math.Clamp(machine, 0, 100);
        process = Math.Clamp(process, 0, machine);
        return (machine, process, machine - process);
    }

    /// <summary>The computer was busy with other programs while the test measured.</summary>
    public bool ComputerWasBusy => CpuPercent() is { } cpu && cpu.Others >= BusyOthersPercent;

    /// <summary>
    /// "Load while measuring (12.3 s): the computer's CPU 78% busy; this test process 9%, other programs 69% (busiest:
    /// MsMpEng 40%, dotnet 20%); garbage collection: 1 full, paused 35 ms. The computer was busy: a slow measure may not
    /// be Pearl's."
    /// </summary>
    public string Describe()
    {
        var elapsed = watch.Elapsed;
        var text = new System.Text.StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Load while measuring ({elapsed.TotalSeconds:0.0} s, {Environment.ProcessorCount} logical CPUs): ");
        var cpu = CpuPercent();
        if (cpu is { } percent)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"the computer's CPU {percent.Machine:0}% busy; this test process {percent.Process:0}%, other programs {percent.Others:0}%");
            var busiest = BusiestOthers(elapsed);
            if (busiest.Length > 0)
            {
                text.Append(" (busiest: ").Append(busiest).Append(')');
            }
        }
        else
        {
            text.Append("the computer's CPU could not be read");
        }

        text.Append(CultureInfo.InvariantCulture,
            $"; garbage collection: {GC.CollectionCount(2) - gen2Start} full, paused {(GC.GetTotalPauseDuration() - gcPauseStart).TotalMilliseconds:0} ms. ");
        text.Append(cpu is { } seen && seen.Others >= BusyOthersPercent
            ? string.Create(CultureInfo.InvariantCulture, $"The computer was busy with other programs ({BusyOthersPercent:0}% of the CPU or more): a slow measure may not be Pearl's.")
            : string.Create(CultureInfo.InvariantCulture, $"The computer was not busy with other programs (under {BusyOthersPercent:0}% of the CPU): a slow measure is most likely Pearl's own."));
        return text.ToString();
    }

    private string BusiestOthers(TimeSpan elapsed)
    {
        var now = OtherProcesses();
        var wall = elapsed.TotalMilliseconds * Environment.ProcessorCount;
        if (wall <= 0)
        {
            return "";
        }

        return string.Join(", ", now
            .Where(entry => othersStart.TryGetValue(entry.Key, out var before) && before.Name == entry.Value.Name)
            .Select(entry => (entry.Value.Name, Percent: 100.0 * (entry.Value.Cpu - othersStart[entry.Key].Cpu).TotalMilliseconds / wall))
            .Where(entry => entry.Percent >= 1)
            .OrderByDescending(entry => entry.Percent)
            .Take(3)
            .Select(entry => string.Create(CultureInfo.InvariantCulture, $"{entry.Name} {entry.Percent:0}%")));
    }

    /// <summary>Other processes' CPU time so far (those that can be read; the system's own are often closed).</summary>
    private static Dictionary<int, (string Name, TimeSpan Cpu)> OtherProcesses()
    {
        var self = Environment.ProcessId;
        var found = new Dictionary<int, (string, TimeSpan)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id == self || process.Id == 0)
                {
                    continue;
                }

                try
                {
                    found[process.Id] = (process.ProcessName, process.TotalProcessorTime);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Closed to this user, or ended meanwhile.
                }
            }
        }

        return found;
    }

    private readonly record struct CpuTimes(long Idle, long Total)
    {
        public static CpuTimes? Read()
            => GetSystemTimes(out var idle, out var kernel, out var user)
                ? new CpuTimes(idle, kernel + user) // The kernel time includes the idle time.
                : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);
}
