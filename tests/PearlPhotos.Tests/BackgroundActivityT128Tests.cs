using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Workers;
using Kinds = PearlPhotos.Desktop.BackgroundActivityFeed.Kinds;

namespace PearlPhotos.Tests;

/// <summary>
/// T128 (the owner): the line at the bottom left had ended while Pearl kept working for minutes, unseen. Every piece of
/// background work is in one list with its "N of M", leaves it when done, says the time left from its pace and the file
/// in work when it takes long; Pause stops all of it; the line and the tray read the list.
/// </summary>
public sealed class BackgroundActivityT128Tests
{
    [Fact]
    public void The_list_says_each_piece_of_work_with_its_count_time_left_and_slow_file()
    {
        var now = new DateTimeOffset(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);
        var paused = false;
        var feed = new BackgroundActivityFeed(value => paused = value, () => paused, () => now);
        var changes = 0;
        feed.Changed += (_, _) => changes++;
        Assert.True(feed.IsEmpty);

        feed.Report(Kinds.Duplicates, 0, 5_000);
        feed.Report(Kinds.Previews, 100, 27_411);
        feed.Report(Kinds.Backups, 0, 0);
        // In the list's own order: previews before duplicates, backups last.
        Assert.Equal([Kinds.Previews, Kinds.Duplicates, Kinds.Backups], feed.Snapshot().Select(activity => activity.Kind));
        var duplicates = feed.Snapshot().Single(activity => activity.Kind == Kinds.Duplicates);
        Assert.Equal(("Looking for duplicates", 0L, 5_000L), (duplicates.Title, duplicates.Done, duplicates.Total));
        Assert.Null(duplicates.Remaining);
        Assert.Equal("Looking for duplicates: 0 of 5,000", BackgroundActivityFeed.Line(duplicates).Replace('\u00A0', ','));
        Assert.Equal("Backing up photos", BackgroundActivityFeed.Line(feed.Snapshot().Last()));

        // The pace: 1,000 in 10 s, 4,000 left → 40 s.
        now = now.AddSeconds(10);
        feed.Report(Kinds.Duplicates, 1_000, 5_000, @"E:\Photo\big.mov");
        Assert.Equal(TimeSpan.FromSeconds(40), feed.Snapshot().Single(activity => activity.Kind == Kinds.Duplicates).Remaining);
        // The file in work is named only after 30 s on it.
        Assert.Null(feed.Snapshot().Single(activity => activity.Kind == Kinds.Duplicates).CurrentItem);
        now = now.AddSeconds(31);
        feed.Report(Kinds.Duplicates, 1_000, 5_000, @"E:\Photo\big.mov");
        Assert.Equal(@"E:\Photo\big.mov", feed.Snapshot().Single(activity => activity.Kind == Kinds.Duplicates).CurrentItem);

        // Pause stops everything; the list says so.
        feed.PauseAll();
        Assert.True(paused);
        Assert.All(feed.Snapshot(), activity => Assert.True(activity.IsPaused));
        Assert.All(feed.Snapshot(), activity => Assert.Null(activity.Remaining));
        feed.ResumeAll();
        Assert.False(paused);

        // Done: it leaves; empty means nothing in the background.
        feed.Complete(Kinds.Duplicates);
        feed.Complete(Kinds.Previews);
        feed.Complete(Kinds.Backups);
        Assert.True(feed.IsEmpty);
        Assert.True(changes >= 7);
    }

    [Fact]
    public void The_view_models_work_reports_to_the_list_and_the_line_and_tray_read_it()
    {
        var viewModel = new LibraryShellViewModel();
        var feed = viewModel.BackgroundActivities;
        Assert.True(feed.IsEmpty);

        // Photo details: the line at the bottom left says them.
        viewModel.UpdatePhotoDetailsProgress(remaining: 900, read: 100);
        var details = Assert.Single(feed.Snapshot());
        Assert.Equal((Kinds.Details, 100L, 1_000L), (details.Kind, details.Done, details.Total));
        Assert.Equal("Pearl is finishing dates and previews:", viewModel.SidebarLibraryStatusLabel);

        // The details end, the duplicates go on: the line goes on with them (it used to end here).
        viewModel.UpdatePhotoDetailsProgress(remaining: 0);
        viewModel.ApplyDuplicateHashProgress(new HashBackfillProgress(1_200, 5_000));
        Assert.Equal(Kinds.Duplicates, Assert.Single(feed.Snapshot()).Kind);
        Assert.Equal("Looking for duplicates:", viewModel.SidebarLibraryStatusLabel);
        Assert.Equal("1,200 of 5,000", viewModel.SidebarLibraryStatusCount.Replace('\u00A0', ','));
        Assert.Equal(0.24, viewModel.SidebarLibraryFraction, 3);

        // Pause from the list: the view model's switch (the tray's) pauses all work.
        feed.PauseAll();
        Assert.True(viewModel.IsBackgroundWorkPaused);
        feed.ResumeAll();
        Assert.False(viewModel.IsBackgroundWorkPaused);

        viewModel.ApplyDuplicateHashProgress(new HashBackfillProgress(5_000, 5_000));
        Assert.True(feed.IsEmpty);
        Assert.Equal(viewModel.LibraryStorageUsageText, viewModel.SidebarLibraryStatusText);
    }

    [Fact]
    public void The_contract_is_as_agreed_with_Interface()
    {
        var root = RepositoryRoot();
        var contract = File.ReadAllText(Path.Combine(root, "src", "PearlPhotos.Core", "Diagnostics", "BackgroundActivity.cs"));
        Assert.Contains("public sealed record BackgroundActivity(string Kind, string Title, long Done, long Total, TimeSpan? Remaining, bool IsPaused, string? CurrentItem);", contract, StringComparison.Ordinal);
        Assert.Contains("IReadOnlyList<BackgroundActivity> Snapshot();", contract, StringComparison.Ordinal);
        Assert.Contains("event EventHandler? Changed;", contract, StringComparison.Ordinal);
        Assert.Contains("void PauseAll();", contract, StringComparison.Ordinal);
        Assert.Contains("void ResumeAll();", contract, StringComparison.Ordinal);
        Assert.IsAssignableFrom<IBackgroundActivityFeed>(new LibraryShellViewModel().BackgroundActivities);

        // Every kind has words in both languages.
        var ru = new System.Globalization.CultureInfo("ru-RU");
        foreach (var key in new[] { "Activity_Duplicates", "Activity_Details", "Activity_Previews", "Activity_PreviewsImprove", "Activity_LivePhotos", "Activity_Checks", "Activity_Health", "Activity_SearchIndex", "Activity_CatalogCopy", "Activity_FolderCleanup", "Activity_Backups", "Activity_FolderWalk" })
        {
            Assert.False(string.IsNullOrWhiteSpace(PearlPhotos.Core.Localization.Strings.ResourceManager.GetString(key, ru)), key);
        }

        Assert.Equal("Ищу дубликаты", PearlPhotos.Core.Localization.Strings.ResourceManager.GetString("Activity_Duplicates", ru));
        Assert.Equal("Улучшаю превью", PearlPhotos.Core.Localization.Strings.ResourceManager.GetString("Activity_PreviewsImprove", ru));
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
