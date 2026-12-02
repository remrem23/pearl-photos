using System.Diagnostics;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>T92 (T85 review, 8, 10, 11, 13j): the iPhone helper's process ends with Pearl and never holds Pearl up.</summary>
public sealed class IPhoneHelperLifetimeTests
{
    private static string Cmd => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public async Task A_run_cancelled_before_it_starts_starts_nothing()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        // Starting this path would fail with "file not found"; a cancelled run never gets that far.
        var missing = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "no-such-helper.exe");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new IPhoneWpdHelperProcessRunner().RunAsync(missing, [], TimeSpan.FromSeconds(30), cancelled.Token));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task A_helper_that_runs_too_long_is_ended_and_the_run_returns()
    {
        var clock = Stopwatch.StartNew();

        var result = await new IPhoneWpdHelperProcessRunner().RunAsync(
            Cmd, ["/c", "ping -n 30 127.0.0.1 >nul"], TimeSpan.FromMilliseconds(500));

        Assert.True(result.TimedOut);
        Assert.True(result.Killed);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), clock.Elapsed.ToString());
    }

    [Fact]
    public async Task A_cancelled_helper_is_ended_at_once()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var clock = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new IPhoneWpdHelperProcessRunner().RunAsync(Cmd, ["/c", "ping -n 30 127.0.0.1 >nul"], TimeSpan.FromMinutes(5), stop.Token));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), clock.Elapsed.ToString());
    }

    [Fact]
    public void A_helper_process_is_put_in_the_job_that_ends_with_Pearl()
    {
        using var child = Process.Start(new ProcessStartInfo(Cmd, "/c ping -n 30 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            HelperJob.Assign(child);

            Assert.True(HelperJob.Holds(child));
        }
        finally
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit(5000);
        }
    }

    [Fact]
    public async Task Closing_waits_for_running_helpers_only_up_to_its_limit()
    {
        using (HelperJob.Track())
        {
            var clock = Stopwatch.StartNew();
            await HelperJob.WaitForHelpersAsync(TimeSpan.FromMilliseconds(400));
            Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(300), clock.Elapsed.ToString());
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), clock.Elapsed.ToString());
        }
    }

    [Fact]
    public void A_helper_whose_build_cannot_be_checked_is_refused()
    {
        var missing = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", $"no-helper-{Guid.NewGuid():N}.exe");

        Assert.Contains("could not be checked", IPhoneWpdHelperProcessService.GetHelperIdentityError(missing));
    }
}
