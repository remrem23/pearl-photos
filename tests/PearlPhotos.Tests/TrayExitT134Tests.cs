using System.Windows;
using PearlPhotos.Desktop;
using PearlPhotos.Desktop.QuickView;

namespace PearlPhotos.Tests;

/// <summary>
/// T134 (a tester's crash): "Exit" from the tray, and a second later a second start (or a click on the icon) asked the
/// closing Pearl to show its window: Window.Show on a closed window. While Pearl closes it takes no hand-over and touches
/// no closed window; the second start waits for it to end and then opens as usual.
/// </summary>
[Collection("WPF design captures")]
public sealed class TrayExitT134Tests
{
    [Fact]
    public void A_closed_window_asked_to_come_forward_is_left_alone()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Window { Width = 200, Height = 100, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false };
                window.Show();
                Assert.True(WindowActivation.BringToFront(window));
                window.Close();
                Assert.False(WindowActivation.BringToFront(window));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(failure);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void A_closing_Pearl_takes_no_hand_over_and_the_second_start_opens_after_it()
    {
        var name = $"PearlPhotos.Tests.T134.{Guid.NewGuid():N}";
        using var ownerReady = new ManualResetEventSlim();
        using var stopServing = new ManualResetEventSlim();
        using var servingStopped = new ManualResetEventSlim();
        using var end = new ManualResetEventSlim();
        var received = 0;
        // The running Pearl, on a thread of its own (the channel's mutex belongs to the thread that took it).
        var owner = new Thread(() =>
        {
            using var channel = PathChannel.Acquire(name);
            Assert.True(channel.IsOwner);
            channel.Serve(_ => Interlocked.Increment(ref received));
            ownerReady.Set();
            stopServing.Wait();
            channel.StopServing();
            servingStopped.Set();
            end.Wait();
        });
        owner.Start();
        Assert.True(ownerReady.Wait(TimeSpan.FromSeconds(10)));
        var path = Path.Combine(Path.GetTempPath(), "photo.jpg");
        Assert.True(PathChannel.TrySend(name, path, TimeSpan.FromSeconds(5)));

        // Closing: no more hand-overs, and a second start cannot take the channel while it runs.
        stopServing.Set();
        Assert.True(servingStopped.Wait(TimeSpan.FromSeconds(10)));
        Thread.Sleep(300);
        Assert.False(PathChannel.TrySend(name, path, TimeSpan.FromMilliseconds(500)));
        var second = new Thread(() =>
        {
            using var channel = PathChannel.Acquire(name);
            Assert.False(channel.IsOwner);
            Assert.False(channel.TryTakeOwnership(TimeSpan.FromMilliseconds(300)), "still running");
            end.Set();
            Assert.True(channel.TryTakeOwnership(TimeSpan.FromSeconds(10)), "the closing Pearl ended: this start opens");
        });
        second.Start();
        Assert.True(second.Join(TimeSpan.FromSeconds(30)));
        Assert.True(owner.Join(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, received);
    }

    [Fact]
    public void A_sender_already_connected_when_Pearl_starts_closing_still_hands_its_path_over()
    {
        // The sender counts its path as delivered once the bytes are in the pipe and starts no Pearl of its own: a path
        // still being read when Pearl starts closing has to arrive (it used to be cut off with the channel's listening).
        var name = $"PearlPhotos.Tests.T134.{Guid.NewGuid():N}";
        using var ownerReady = new ManualResetEventSlim();
        using var delivered = new ManualResetEventSlim();
        using var end = new ManualResetEventSlim();
        PathChannel? served = null;
        string? receivedPath = null;
        var owner = new Thread(() =>
        {
            using var channel = PathChannel.Acquire(name);
            Assert.True(channel.IsOwner);
            channel.Serve(path =>
            {
                receivedPath = path;
                delivered.Set();
            });
            served = channel;
            ownerReady.Set();
            end.Wait();
        });
        owner.Start();
        try
        {
            Assert.True(ownerReady.Wait(TimeSpan.FromSeconds(10)));
            var sent = Path.Combine(Path.GetTempPath(), "photo.jpg");
            var bytes = System.Text.Encoding.UTF8.GetBytes(sent);
            var length = BitConverter.GetBytes(bytes.Length);
            using (var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.Out, System.IO.Pipes.PipeOptions.CurrentUserOnly))
            {
                client.Connect(5000);
                client.Write(length);
                client.Flush();
                // The owner has read the length: it is reading this message now.
                client.WaitForPipeDrain();
                served!.StopServing();
                client.Write(bytes);
                client.Flush();
                client.WaitForPipeDrain();
            }

            Assert.True(delivered.Wait(TimeSpan.FromSeconds(10)), "the path being read when Pearl started closing arrived");
            Assert.Equal(sent, receivedPath);
            // And no new hand-over is taken after that.
            Assert.False(PathChannel.TrySend(name, sent, TimeSpan.FromMilliseconds(500)));
        }
        finally
        {
            end.Set();
            Assert.True(owner.Join(TimeSpan.FromSeconds(10)));
        }
    }

    [Fact]
    public void The_app_stops_taking_hand_overs_first_and_never_shows_a_closing_window()
    {
        var app = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "PearlPhotos.Desktop", "App.xaml.cs"));
        var closed = app[app.IndexOf("window.Closed += async", StringComparison.Ordinal)..];
        Assert.True(closed.IndexOf("StopTakingHandOvers();", StringComparison.Ordinal) < closed.IndexOf("tray?.Dispose();", StringComparison.Ordinal));
        var open = app[app.IndexOf("private void OpenMainWindow", StringComparison.Ordinal)..];
        Assert.True(open.IndexOf("if (mainWindowClosing || exitStarted)", StringComparison.Ordinal) < open.IndexOf("BringToFront", StringComparison.Ordinal));
        var sessionEnd = app[app.IndexOf("private void ExitForSessionEnd", StringComparison.Ordinal)..];
        Assert.True(sessionEnd.IndexOf("StopTakingHandOvers();", StringComparison.Ordinal) < sessionEnd.IndexOf("viewModel.ExitAsync", StringComparison.Ordinal));
        Assert.Contains("mainChannel.TryTakeOwnership(", app, StringComparison.Ordinal);
        // The signal is closed for good: a second start finds no one and waits instead of signalling a closing Pearl.
        var signalName = $@"Local\PearlPhotos.Tests.T134.Show.{Guid.NewGuid():N}";
        var signal = ShowWindowSignal.Listen(() => { }, signalName);
        Assert.True(ShowWindowSignal.TrySignal(signalName));
        signal.Dispose();
        Assert.False(ShowWindowSignal.TrySignal(signalName));
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PearlPhotos.sln")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("PearlPhotos.sln");
    }
}
