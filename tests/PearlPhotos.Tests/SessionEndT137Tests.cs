using System.Windows;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T137 (a new tester, Windows 11 26200): two starts in a row said "previous session ended Abnormal" and the work log had
/// nothing else. The close is recorded as soon as the library's work has stopped (before the weekly catalog copy and
/// the helpers, up to two minutes in all, with no window and no tray icon); the start of the close is recorded with its
/// reason; the next start says how the previous session ended, its last line and what Windows recorded; a library
/// opened again in the same session is not reported as a new start; a marker held a moment by an antivirus is written
/// again instead of being lost.
/// </summary>
public sealed class SessionEndT137Tests
{
    [Fact]
    public async Task The_next_start_says_whether_the_previous_session_was_closing_and_why_or_still_running()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var service = new LibrarySessionService();

            // Ended while it was closing (Exit in the tray), before its close was recorded.
            using (var closing = service.Begin(paths))
            {
                closing.NoteClosing("Exit in the tray");
                closing.Abandon();
            }

            using (var next = service.Begin(paths))
            {
                Assert.Equal(PreviousShutdown.Abnormal, next.PreviousShutdown);
                var said = next.DescribePreviousShutdown();
                Assert.StartsWith("Abnormal: Pearl ", said, StringComparison.Ordinal);
                Assert.Contains("began to close at", said, StringComparison.Ordinal);
                Assert.Contains("(Exit in the tray)", said, StringComparison.Ordinal);
                Assert.Contains($"process {Environment.ProcessId}", said, StringComparison.Ordinal);
                next.Abandon();
            }

            // Ended while it ran, without beginning to close (Task Manager, a crash).
            using (var running = service.Begin(paths))
            {
                Assert.Contains("was running and no start of a close was recorded", running.DescribePreviousShutdown(), StringComparison.Ordinal);
                running.CloseCleanly();
            }

            // A clean close says only that.
            using var clean = service.Begin(paths);
            Assert.Equal("Clean", clean.DescribePreviousShutdown());
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Once_the_work_has_stopped_an_exit_cut_short_is_still_a_clean_close()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var service = new LibrarySessionService();
            using (var session = service.Begin(paths))
            {
                session.NoteClosing("the window was closed");
                // The work stopped; the weekly catalog copy was running when the process was ended.
                session.NoteWorkStopped();
                session.Abandon();
            }

            using var next = service.Begin(paths);
            Assert.Equal(PreviousShutdown.Clean, next.PreviousShutdown);
            Assert.Equal("the window was closed", next.PreviousMarker!.CloseReason);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task A_marker_held_a_moment_by_another_program_is_written_when_it_lets_go()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var service = new LibrarySessionService();
            var marker = Path.Combine(paths.Database, LibrarySessionService.MarkerFileName);
            using (var session = service.Begin(paths))
            {
                // An antivirus reads the marker: it cannot be replaced for 300 ms.
                var held = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
                var letGo = Task.Run(async () =>
                {
                    await Task.Delay(300);
                    held.Dispose();
                });
                session.CloseCleanly();
                await letGo;
            }

            using var next = service.Begin(paths);
            Assert.Equal(PreviousShutdown.Clean, next.PreviousShutdown);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task The_work_log_says_how_the_previous_session_ended_once_not_at_each_reopening()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            // A session of this library ended while it ran; its last line in the library's work log.
            using (var crashed = new LibrarySessionService().Begin(paths))
            {
                crashed.Abandon();
            }

            Directory.CreateDirectory(paths.Logs);
            await File.WriteAllTextAsync(
                Path.Combine(paths.Logs, $"pearl-{DateTime.Now:yyyy-MM-dd}.log"),
                "2026-11-06 09:56:41.120 +01:00 INFO  iphone: Looking for an iPhone.\r\n");

            var coordinator = new DesktopLibraryCoordinator();
            await coordinator.OpenOrCreateLibraryAsync(paths.Root);
            await coordinator.OpenOrCreateLibraryAsync(paths.Root);
            coordinator.NoteSessionClosing("Exit in the tray");
            coordinator.NoteSessionWorkStopped();
            coordinator.CloseLibrarySession();
            PearlLog.Flush();

            var log = Directory.GetFiles(paths.Logs, "pearl-*.log").SelectMany(File.ReadAllLines).ToList();
            var opened = Assert.Single(log, line => line.Contains("(previous session ended Abnormal: Pearl ", StringComparison.Ordinal));
            Assert.Contains("was running and no start of a close was recorded", opened, StringComparison.Ordinal);
            Assert.Contains(log, line => line.Contains("The previous session's last line in the work log: 2026-11-06 09:56:41.120 +01:00 INFO  iphone: Looking for an iPhone.", StringComparison.Ordinal));
            Assert.Contains(log, line => line.Contains($"Opened {paths.Root} again in this session.", StringComparison.Ordinal));
            Assert.Contains(log, line => line.Contains("Closing: Exit in the tray.", StringComparison.Ordinal));
            Assert.Contains(log, line => line.Contains($"process {Environment.ProcessId}", StringComparison.Ordinal) && line.Contains("start:", StringComparison.Ordinal));

            using var next = new LibrarySessionService().Begin(paths);
            Assert.Equal(PreviousShutdown.Clean, next.PreviousShutdown);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void A_Pearl_with_its_own_settings_file_never_reaches_the_persons_own_Pearl()
    {
        // The tests run with their own settings file (as every check does): their channels are not the person's.
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var persons = $"PearlPhotos.{PearlPhotos.Desktop.QuickView.PathChannel.MainWindowName}.{identity.User!.Value}";
        var name = PearlPhotos.Desktop.QuickView.PathChannel.NameFor(PearlPhotos.Desktop.QuickView.PathChannel.MainWindowName);
        Assert.StartsWith(persons + ".", name, StringComparison.Ordinal);
        Assert.Matches("^[0-9A-F]{16}$", name[(persons.Length + 1)..]);
        Assert.Equal(name, PearlPhotos.Desktop.QuickView.PathChannel.NameFor(PearlPhotos.Desktop.QuickView.PathChannel.MainWindowName));
        Assert.EndsWith(name[(persons.Length + 1)..], ShowWindowSignal.NameFor(), StringComparison.Ordinal);
    }

    [Fact]
    public void Windows_records_of_Pearl_are_read_and_an_installer_is_told_from_a_shutdown()
    {
        // The Application event log can be read by the person's own account; nothing of Pearl's tests is in it.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.NotNull(PreviousSessionClues.WindowsRecords(DateTimeOffset.UtcNow.AddDays(-1)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"read in {clock.Elapsed}");

        // Windows is not shutting down while the tests run: "shutdown" is then an installer (Restart Manager).
        Assert.Equal("the person signs out", PearlPhotos.Desktop.App.SessionEndReason(ReasonSessionEnding.Logoff));
        Assert.Equal("an installer or update asks Pearl to close (Restart Manager)", PearlPhotos.Desktop.App.SessionEndReason(ReasonSessionEnding.Shutdown));
    }
}
