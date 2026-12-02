using System.Text.RegularExpressions;

namespace PearlPhotos.Tests;

/// <summary>T182: the load text the timing tests add to their failure messages.</summary>
public sealed class MachineLoadT182Tests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void The_load_text_says_the_cpu_its_parts_and_whether_the_computer_was_busy()
    {
        var load = MachineLoad.Start();
        var until = DateTime.UtcNow.AddMilliseconds(300);
        var spin = 0L;
        while (DateTime.UtcNow < until)
        {
            spin++;
        }

        var cpu = load.CpuPercent();
        Assert.NotNull(cpu);
        var (machine, process, others) = cpu.Value;
        Assert.InRange(machine, 0, 100);
        Assert.InRange(process, 0, machine);
        Assert.Equal(machine, process + others, 6);
        // One core spun the whole time: this process's part is seen (at least a little of one core of all of them).
        Assert.True(process > 0, $"process {process}, spun {spin}");

        var text = load.Describe();
        output.WriteLine(text);
        Assert.Matches(new Regex(@"^Load while measuring \(\d+\.\d s, \d+ logical CPUs\): the computer's CPU \d+% busy; this test process \d+%, other programs \d+%"), text);
        Assert.Contains("garbage collection: ", text, StringComparison.Ordinal);
        Assert.True(text.EndsWith("The computer was busy with other programs (40% of the CPU or more): a slow measure may not be Pearl's.", StringComparison.Ordinal)
                    || text.EndsWith("The computer was not busy with other programs (under 40% of the CPU): a slow measure is most likely Pearl's own.", StringComparison.Ordinal), text);
    }

    /// <summary>Every test marked Timing describes the load in its message (a guard for timing tests added later).</summary>
    [Fact]
    public void Every_timing_test_file_describes_the_load()
    {
        var folder = Path.Combine(WalkthroughUiTests.RepositoryRoot(), "tests", "PearlPhotos.Tests");
        var marked = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("[Trait(\"Category\", \"Timing\")]", StringComparison.Ordinal))
            .ToList();
        Assert.True(marked.Count >= 9, string.Join(", ", marked.Select(Path.GetFileName)));
        Assert.All(marked, file =>
        {
            var source = File.ReadAllText(file);
            Assert.True(source.Contains("MachineLoad.Start()", StringComparison.Ordinal) && source.Contains(".Describe()", StringComparison.Ordinal),
                $"{Path.GetFileName(file)} is marked Timing but does not describe the load in its failure message (MachineLoad, T182).");
        });
    }
}
