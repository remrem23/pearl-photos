using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class LibraryFolderMonitorTests
{
    private static readonly LibraryFolderMonitorOptions FastOptions = new()
    {
        Debounce = TimeSpan.FromMilliseconds(300),
        MaxDelay = TimeSpan.FromSeconds(3),
        AvailabilityPoll = TimeSpan.FromMilliseconds(500),
        PeriodicReconcile = TimeSpan.FromHours(1)
    };

    [Fact]
    public async Task Files_added_in_explorer_appear_without_a_manual_rescan()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreateJpeg(Path.Combine(root, "existing.jpg")));
        var coordinator = new DesktopLibraryCoordinator();
        await using var monitor = new LibraryFolderMonitor(fixture.Paths, coordinator, FastOptions);
        var added = 0;
        monitor.Reconciled += (_, result) => Interlocked.Add(ref added, result.Added);
        await monitor.StartAsync();

        Directory.CreateDirectory(Path.Combine(fixture.SourceRoot, "From Explorer"));
        for (var index = 0; index < 5; index++)
        {
            TestImageFactory.CreatePng(Path.Combine(fixture.SourceRoot, "From Explorer", $"new-{index}.png"), 32, 24);
        }

        // Rows are visible batch by batch; Reconciled fires only after the pass has finished.
        await WaitUntilAsync(async () => (await fixture.ListCatalogAsync()).Count == 6 && Volatile.Read(ref added) == 5);
        Assert.Equal(5, Volatile.Read(ref added));
        Assert.Empty(Directory.EnumerateFiles(fixture.Paths.Originals, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Deleted_and_renamed_files_are_reconciled_from_watcher_events()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreatePng(Path.Combine(root, "a.png"), 40, 30);
            TestImageFactory.CreatePng(Path.Combine(root, "b.png"), 50, 30);
        });
        var renamedId = await fixture.AssetIdAsync("a.png");
        await using var monitor = new LibraryFolderMonitor(fixture.Paths, new DesktopLibraryCoordinator(), FastOptions);
        await monitor.StartAsync();

        File.Move(Path.Combine(fixture.SourceRoot, "a.png"), Path.Combine(fixture.SourceRoot, "renamed.png"));
        File.Delete(Path.Combine(fixture.SourceRoot, "b.png"));

        await WaitUntilAsync(async () =>
        {
            var catalog = await fixture.ListCatalogAsync();
            return catalog.Count == 1 && catalog[0].OriginalFilename == "renamed.png";
        });
        Assert.Equal(renamedId, Assert.Single(await fixture.ListCatalogAsync()).AssetId);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Unavailable_folder_is_polled_and_reconciled_when_it_returns()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root => TestImageFactory.CreateJpeg(Path.Combine(root, "kept.jpg")));
        var parked = fixture.SourceRoot + "-offline";
        var repository = new LibraryFolderRepository(fixture.Paths);
        await using var monitor = new LibraryFolderMonitor(fixture.Paths, new DesktopLibraryCoordinator(), FastOptions);
        await monitor.StartAsync();
        await WaitUntilAsync(async () => (await repository.GetByIdAsync(fixture.Folder.Id))!.Availability == LibraryFolderAvailability.Available);

        Directory.Move(fixture.SourceRoot, parked);
        monitor.RequestReconcile();
        await WaitUntilAsync(async () => (await repository.GetByIdAsync(fixture.Folder.Id))!.Availability == LibraryFolderAvailability.Unavailable);
        Assert.Single(await fixture.ListCatalogAsync());

        TestImageFactory.CreateJpeg(Path.Combine(parked, "added-while-offline.jpg"));
        Directory.Move(parked, fixture.SourceRoot);

        // Items are written batch by batch; the folder state is updated when the pass finishes.
        await WaitUntilAsync(async () => (await fixture.ListCatalogAsync()).Count == 2
            && (await repository.GetByIdAsync(fixture.Folder.Id))!.Availability == LibraryFolderAvailability.Available);
    }

    [Fact]
    public async Task Folder_page_adds_folder_in_place_without_copying_and_shows_previews()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            TestImageFactory.CreatePng(Path.Combine(source, "in-place-1.png"), 320, 200);
            TestImageFactory.CreatePng(Path.Combine(source, "Nested", "in-place-2.png"), 200, 320);
            var before = LibraryRootIndexingTests.SnapshotFiles(source);

            var viewModel = new LibraryShellViewModel(confirmationService: new FakeConfirmation());
            await viewModel.OpenLibraryAsync(root);
            viewModel.ImportSourcePath = source;
            await viewModel.AddFolderInPlaceAsync();

            Assert.Equal(2, viewModel.AssetCount);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(root, "Originals"), "*", SearchOption.AllDirectories));
            Assert.Contains("No files were copied", viewModel.ImportSummary);
            Assert.Contains("No files were copied", viewModel.LibraryIndexingStatus);
            var folder = Assert.Single(viewModel.LibraryFolders, row => row.RootPath == Path.GetFullPath(source));
            Assert.Equal("Indexed in place", folder.StatusLabel);
            Assert.All(
                viewModel.TimelineGroups.SelectMany(group => group.Items),
                item => Assert.Equal(Path.GetFullPath(source), Path.GetFullPath(item.AbsoluteLibraryPath!)[..Path.GetFullPath(source).Length]));
            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(source));
            await viewModel.ShutdownAsync();
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition was not met in time");
            await Task.Delay(100);
        }
    }

    private sealed class FakeConfirmation : IUserConfirmationService
    {
        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null) => true;
    }
}
