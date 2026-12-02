using System.Diagnostics;
using PearlPhotos.Core;

namespace PearlPhotos.Tests;

/// <summary>Background work steps aside while the user interacts, resumes when input is quiet, and never waits past its cap.</summary>
public sealed class InteractionGovernorTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task Background_work_waits_for_quiet_input_and_never_longer_than_its_cap()
    {
        // Idle: no wait at all.
        var idle = Stopwatch.StartNew();
        await Task.Delay(InteractionGovernor.QuietPeriod + TimeSpan.FromMilliseconds(50));
        idle.Restart();
        await InteractionGovernor.WaitForQuietAsync(CancellationToken.None);
        Assert.True(idle.ElapsedMilliseconds < 50, $"idle wait took {idle.ElapsedMilliseconds} ms");

        // Scrolling: waits until the input has been quiet for the quiet period.
        InteractionGovernor.NotifyInteraction();
        Assert.True(InteractionGovernor.IsInteracting);
        var deferralsBefore = InteractionGovernor.Deferrals;
        var busy = Stopwatch.StartNew();
        await InteractionGovernor.WaitForQuietAsync(CancellationToken.None);
        Assert.InRange(busy.ElapsedMilliseconds, 250, 2000);
        Assert.False(InteractionGovernor.IsInteracting);
        Assert.Equal(deferralsBefore + 1, InteractionGovernor.Deferrals);

        // Input that never stops: the cap wins, so required work is delayed but never starved.
        using var keepScrolling = new CancellationTokenSource();
        InteractionGovernor.NotifyInteraction();
        var scroller = Task.Run(async () =>
        {
            while (!keepScrolling.IsCancellationRequested)
            {
                InteractionGovernor.NotifyInteraction();
                await Task.Delay(20);
            }
        });
        var capped = Stopwatch.StartNew();
        await InteractionGovernor.WaitForQuietAsync(CancellationToken.None, TimeSpan.FromMilliseconds(300));
        keepScrolling.Cancel();
        await scroller;
        Assert.InRange(capped.ElapsedMilliseconds, 250, 1500);
    }
}
