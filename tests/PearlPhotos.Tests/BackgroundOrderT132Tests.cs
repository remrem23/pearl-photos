using PearlPhotos.Core;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// T132: while a folder is walked or an iPhone import runs, the rest of the background work waits (the owner's walk took
/// 866 s instead of 339 s with "database is locked" beside it; a tester's background writes met the iPhone helper's
/// lock). The computer's log follows PEARL_PHOTOS_SETTINGS_PATH (a test's lines reached the owner's report). Windows
/// ending the session closes the library's session in time (a tester's next start said "previous session ended
/// Abnormal").
/// </summary>
public sealed class BackgroundOrderT132Tests
{
    [Fact]
    public void A_folder_walk_holds_the_rest_of_the_background_work_until_it_ends_or_fails()
    {
        var viewModel = new LibraryShellViewModel();
        Assert.False(viewModel.IsBackgroundHeld);

        viewModel.NoteFolderWalk("photos", running: true);
        Assert.True(viewModel.IsBackgroundHeld);
        viewModel.NoteFolderWalk("iphone", running: true);
        viewModel.NoteFolderWalk("photos", running: false);
        Assert.True(viewModel.IsBackgroundHeld, "another walk still runs");
        viewModel.NoteFolderWalk("iphone", running: false);
        Assert.False(viewModel.IsBackgroundHeld);

        // A walk that failed holds nothing (no hold may outlive its walk).
        viewModel.NoteFolderWalk("photos", running: true);
        viewModel.ClearFolderWalks();
        Assert.False(viewModel.IsBackgroundHeld);

        // Pause holds it too, as before.
        viewModel.IsBackgroundWorkPaused = true;
        Assert.True(viewModel.IsBackgroundHeld);
        viewModel.IsBackgroundWorkPaused = false;
        Assert.False(viewModel.IsBackgroundHeld);
    }

    [Fact]
    public void Every_kind_of_background_work_waits_on_the_same_hold()
    {
        var root = RepositoryRoot();
        string Read(string file) => File.ReadAllText(Path.Combine(root, "src", "PearlPhotos.Desktop", "ViewModels", file));
        var services = Read("LibraryShellViewModel.LibraryServices.cs");
        Assert.Contains("while (IsBackgroundHeld)", services, StringComparison.Ordinal);
        Assert.Contains("service.IsBacklogPaused = IsBackgroundHeld;", services, StringComparison.Ordinal);
        Assert.Contains("isBackgroundWorkPaused || isIPhoneImportInProgress", services, StringComparison.Ordinal);
        Assert.Contains("while (IsBackgroundHeld)", Read("LibraryShellViewModel.Health.cs"), StringComparison.Ordinal);
        Assert.Contains("() => IsBackgroundHeld)", Read("LibraryShellViewModel.PhotoBackup.cs"), StringComparison.Ordinal);
        Assert.Contains("isBackgroundWorkPaused || isLibraryIndexing || isFolderWalkRunning || isIPhoneImportInProgress", Read("LibraryShellViewModel.BackgroundActivity.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_computers_log_goes_beside_a_temporary_settings_file()
    {
        var before = PearlLog.ComputerFolderOverride;
        try
        {
            PearlLog.ComputerFolderOverride = null;
            // The tests run with their own settings file (TestSettingsFile): the log goes beside it.
            var settings = Environment.GetEnvironmentVariable("PEARL_PHOTOS_SETTINGS_PATH")!;
            Assert.Equal(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings))!, "Logs"), PearlLog.ComputerFolder);
            Assert.DoesNotContain(Path.Combine("AppData", "Local", "PearlPhotos", "Logs"), PearlLog.ComputerFolder, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            PearlLog.ComputerFolderOverride = before;
        }
    }

    [Fact]
    public void Windows_ending_the_session_closes_the_librarys_session_before_the_process_may_be_ended()
    {
        var app = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "PearlPhotos.Desktop", "App.xaml.cs"));
        var sessionEnd = app[app.IndexOf("private void ExitForSessionEnd", StringComparison.Ordinal)..];
        sessionEnd = sessionEnd[..sessionEnd.IndexOf("private static void OpenWindowsSettingsPage", StringComparison.Ordinal)];
        Assert.Contains("viewModel.ExitAsync(sessionEnding: true)", sessionEnd, StringComparison.Ordinal);
        Assert.True(sessionEnd.IndexOf("PushFrame(frame)", StringComparison.Ordinal) < sessionEnd.IndexOf("LibrarySessionRegistry.CloseAll();", StringComparison.Ordinal));
        var exit = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "PearlPhotos.Desktop", "ViewModels", "LibraryShellViewModel.LibrarySwitch.cs"));
        Assert.Contains("sessionEnding ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(5)", exit, StringComparison.Ordinal);
        Assert.Contains("if (paths is not null && !sessionEnding)", exit, StringComparison.Ordinal);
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
