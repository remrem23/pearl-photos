using System.Text.RegularExpressions;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Import history (T33): cards by month, newest first; iPhone scans never imported left out; the status chip, the counts
/// line, the pictures with "+N", Details; Show photos opens the grid on that import, the grid's banner says so and Show
/// all photos ends it; and the page has no table.
/// </summary>
public sealed class ImportHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 15, 16, 0, 0, TimeSpan.Zero);

    private static RecentImportView Session(
        string id,
        DateTimeOffset started,
        ImportSessionStatus status = ImportSessionStatus.Completed,
        int imported = 10,
        int skipped = 0,
        int errors = 0,
        string type = "Folder",
        string? name = "Summer 2024",
        string? sourcePath = @"D:\Photos\Summer 2024",
        string? destination = null)
        => new(id, type, name, sourcePath, status, started, started.AddMinutes(3), imported + skipped + errors, imported, skipped, errors, destination);

    [Fact]
    public void Imports_are_grouped_by_month_newest_first()
    {
        var items = LibraryShellViewModel.BuildImportHistoryItems(
            [
                Session("a", new DateTimeOffset(2026, 9, 3, 10, 0, 0, TimeSpan.Zero)),
                Session("b", new DateTimeOffset(2026, 10, 14, 10, 0, 0, TimeSpan.Zero)),
                Session("c", new DateTimeOffset(2026, 10, 15, 9, 0, 0, TimeSpan.Zero)),
                Session("d", new DateTimeOffset(2025, 12, 31, 10, 0, 0, TimeSpan.Zero))
            ],
            Now);

        Assert.Equal(
            ["October 2026", "c", "b", "September 2026", "a", "December 2025", "d"],
            items.Select(item => item switch
            {
                ImportHistoryMonth month => month.Title,
                ImportHistoryCardViewModel card => card.SessionId,
                _ => "?"
            }));
    }

    [Theory]
    [InlineData(ImportSessionStatus.Completed, 10, 2, 0, "Completed", ImportHistoryTone.Good)]
    [InlineData(ImportSessionStatus.Completed, 10, 0, 3, "Partly done", ImportHistoryTone.Wait)]
    [InlineData(ImportSessionStatus.Completed, 0, 0, 3, "Failed", ImportHistoryTone.Bad)]
    [InlineData(ImportSessionStatus.Failed, 2, 0, 1, "Failed", ImportHistoryTone.Bad)]
    [InlineData(ImportSessionStatus.Cancelled, 8, 0, 0, "Stopped", ImportHistoryTone.Wait)]
    [InlineData(ImportSessionStatus.Cancelled, 0, 0, 0, "Cancelled", ImportHistoryTone.Off)]
    [InlineData(ImportSessionStatus.Interrupted, 4, 0, 0, "Interrupted", ImportHistoryTone.Wait)]
    [InlineData(ImportSessionStatus.Running, 4, 0, 0, "Importing", ImportHistoryTone.Wait)]
    public void The_status_chip_says_how_an_import_went(ImportSessionStatus status, int imported, int skipped, int errors, string text, ImportHistoryTone tone)
    {
        var card = new ImportHistoryCardViewModel(Session("s", Now, status, imported, skipped, errors), Now);
        Assert.Equal(text, card.StatusText);
        Assert.Equal(tone, card.StatusTone);
    }

    [Fact]
    public void A_card_says_where_from_or_to_the_counts_and_when()
    {
        var folder = new ImportHistoryCardViewModel(Session("f", Now.AddHours(-1), imported: 1200, skipped: 1), Now);
        Assert.False(folder.IsIPhone);
        Assert.Equal(PearlIconKind.Folder, folder.Icon);
        Assert.Equal("Summer 2024", folder.Name);
        Assert.Equal(@"from D:\Photos\Summer 2024", folder.PlaceText);
        Assert.Equal("1,200 added · 1 duplicate skipped".Replace(",", PearlPhotos.Core.Localization.PearlFormat.Culture.NumberFormat.NumberGroupSeparator), folder.CountsText);
        Assert.Null(folder.FailedText);
        Assert.False(folder.HasFailed);
        Assert.StartsWith("Today · ", folder.WhenText, StringComparison.Ordinal);

        var iphone = new ImportHistoryCardViewModel(
            Session("i", Now.AddDays(-1), imported: 840, skipped: 2, errors: 3, type: "IPhone", name: "iPhone 15 Pro", sourcePath: "device-key", destination: @"D:\Photos\iPhone"),
            Now);
        Assert.True(iphone.IsIPhone);
        Assert.Equal(PearlIconKind.Phone, iphone.Icon);
        Assert.Equal(@"to D:\Photos\iPhone", iphone.PlaceText);
        Assert.Equal("840 added · 2 duplicates skipped", iphone.CountsText);
        Assert.Equal("3 failed", iphone.FailedText);
        Assert.StartsWith("Yesterday · ", iphone.WhenText, StringComparison.Ordinal);

        var older = new ImportHistoryCardViewModel(Session("o", new DateTimeOffset(2025, 3, 2, 12, 0, 0, TimeSpan.Zero)), Now);
        // D20: the day in words and the time, the same as everywhere.
        Assert.StartsWith("2 March 2025 · ", older.WhenText, StringComparison.Ordinal);

        // No duplicate skipped: not said at all, like failures (T35).
        Assert.Equal("10 added", older.CountsText);
        Assert.DoesNotContain("skipped", older.CountsText, StringComparison.Ordinal);
    }

    [Fact]
    public void Pictures_show_up_to_eight_and_the_rest_as_plus_N()
    {
        var thumbnails = Enumerable.Range(0, 8).Select(index => new ImportHistoryThumbnail($"a{index}", $"IMG_{index}.JPG", false, null)).ToArray();
        var many = new ImportHistoryCardViewModel(Session("m", Now, imported: 840), Now);
        Assert.True(many.TryRequestPreviews());
        Assert.False(many.TryRequestPreviews());
        many.SetPreviews(thumbnails);
        Assert.Equal(8, many.Previews.Count);
        Assert.Equal(7, many.Previews.OfType<ImportHistoryThumbnail>().Count());
        Assert.Equal("+833", Assert.IsType<ImportMoreTile>(many.Previews[^1]).Text);

        var few = new ImportHistoryCardViewModel(Session("f", Now, imported: 3), Now);
        few.SetPreviews(thumbnails.Take(3).ToArray());
        Assert.Equal(3, few.Previews.Count);
        Assert.All(few.Previews, preview => Assert.IsType<ImportHistoryThumbnail>(preview));

        var none = new ImportHistoryCardViewModel(Session("n", Now, imported: 0, errors: 2), Now);
        Assert.False(none.CanShowPhotos);
        Assert.False(none.TryRequestPreviews());
    }

    [Fact]
    public void Details_list_each_failure_in_plain_words_and_what_to_do()
    {
        var iphone = new ImportHistoryCardViewModel(Session("i", Now, imported: 5, errors: 2, type: "IPhone", name: "iPhone 15 Pro"), Now);
        iphone.SetDetails(
            [
                new ImportFailureView("IMG_4109.JPG", "PossiblyInICloud", "The original is not on the iPhone."),
                new ImportFailureView("IMG_4126.JPG", "TransferFailed", "Interrupted.")
            ]);
        Assert.Equal("2 items couldn't be imported.", iphone.DetailsTitle);
        Assert.Equal(["IMG_4109.JPG: May be stored only in iCloud.", "IMG_4126.JPG: The copy from the iPhone didn't finish."], iphone.DetailLines);
        Assert.Contains("On the iPhone: Settings › Photos › Download and Keep Originals. Then scan again.", iphone.DetailSteps);

        var folder = new ImportHistoryCardViewModel(Session("f", Now, imported: 5, errors: 1), Now);
        folder.SetDetails([new ImportFailureView("Camera_Card_03.jpg", "STAGING_COPY_FAILED", "The process cannot access the file.")]);
        Assert.Equal("1 item couldn't be imported.", folder.DetailsTitle);
        Assert.Equal(["Camera_Card_03.jpg: Pearl couldn't read the file. It may be open in another app, or on a drive that was disconnected."], folder.DetailLines);
        Assert.False(folder.HasDetailSteps);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task The_history_shows_imports_hides_scans_and_opens_an_import_in_the_grid_with_a_banner()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        LibraryShellViewModel? opened = null;
        try
        {
            var first = Path.Combine(root, "Summer 2024");
            var second = Path.Combine(root, "Camera Card");
            Directory.CreateDirectory(first);
            Directory.CreateDirectory(second);
            for (var index = 0; index < 10; index++)
            {
                TestImageFactory.CreatePng(Path.Combine(first, $"summer-{index}.png"), 300 + index, 200);
            }

            for (var index = 0; index < 3; index++)
            {
                TestImageFactory.CreatePng(Path.Combine(second, $"card-{index}.png"), 200 + index, 150);
            }

            var copied = new List<string>();
            var viewModel = new LibraryShellViewModel(confirmationService: new AlwaysConfirm()) { CopyTextToClipboard = copied.Add };
            opened = viewModel;
            await viewModel.OpenLibraryAsync(Path.Combine(root, "Library"));
            var paths = LibraryPaths.FromRoot(Path.Combine(root, "Library"));

            async Task CopyAsync(string folder, string? held = null)
            {
                viewModel.ImportSourcePath = folder;
                await viewModel.ScanImportFolderPreviewAsync();
                viewModel.IsCopyMethod = true;
                using var locked = held is null ? null : new FileStream(Path.Combine(folder, held), FileMode.Open, FileAccess.Read, FileShare.None);
                await viewModel.ImportFolderAsync();
            }

            await CopyAsync(first);
            Assert.False(viewModel.IsFolderImportResultPartial);
            await CopyAsync(second, "card-1.png");
            // One file failed: Folder Import's result has the amber mark on its check, as iPhone Import's (T35).
            Assert.True(viewModel.IsFolderImportResultPartial);

            // An iPhone scan that was never imported: Pending, with the planner's likely duplicates as its counts.
            await new ImportSessionRepository(paths).AddAsync(new ImportSession(
                Id: "scan-only",
                SourceType: "IPhone",
                Status: ImportSessionStatus.Pending,
                StartedAtUtc: DateTimeOffset.UtcNow,
                SourceName: "Test iPhone",
                SourcePath: "device-key",
                TotalFound: 40,
                SkippedDuplicates: 4,
                ScanStatus: "Completed",
                IsActionable: true));

            viewModel.NavigateToPage(LibraryShellViewModel.RecentImportsPage);
            await WaitUntilAsync(() => viewModel.ImportHistoryItems.OfType<ImportHistoryCardViewModel>().Count() == 2);
            Assert.True(viewModel.HasImportHistory);
            Assert.IsType<ImportHistoryMonth>(viewModel.ImportHistoryItems[0]);
            var cards = viewModel.ImportHistoryItems.OfType<ImportHistoryCardViewModel>().ToArray();
            Assert.DoesNotContain(cards, card => card.SessionId == "scan-only");
            Assert.Equal(["Camera Card", "Summer 2024"], cards.Select(card => card.Name));
            Assert.Equal("10 added", cards[1].CountsText);
            Assert.Equal(12, viewModel.AssetCount);

            // The Filters panel's list writes null back while its items are replaced: that is All imports, and a refresh
            // (after an import, or a scan) goes on.
            viewModel.SelectedImportSessionFilter = null!;
            Assert.Same(ImportSessionFilterOption.All, viewModel.SelectedImportSessionFilter);
            viewModel.NavigateToPage(LibraryShellViewModel.RecentImportsPage);
            await WaitUntilAsync(() => !viewModel.IsBusy);
            Assert.Same(ImportSessionFilterOption.All, viewModel.SelectedImportSessionFilter);
            cards = viewModel.ImportHistoryItems.OfType<ImportHistoryCardViewModel>().ToArray();

            var card = cards[0];
            Assert.Equal("", cards[1].FailedSuffix);
            Assert.Equal(" · 1 failed", card.FailedSuffix);
            Assert.Equal("Partly done", card.StatusText);
            Assert.Equal("2 added", card.CountsText);
            Assert.Equal("1 failed", card.FailedText);
            Assert.Equal($"from {LibraryShellViewModel.ShortenPathMiddle(second, 56)}", card.PlaceText);

            // Pictures: one query for the card, once.
            await viewModel.LoadImportPreviewsAsync(card);
            Assert.Equal(2, card.Previews.Count);
            Assert.All(card.Previews.Cast<ImportHistoryThumbnail>(), thumbnail => Assert.True(thumbnail.HasImage));

            viewModel.ToggleImportDetailsCommand.Execute(card);
            await WaitUntilAsync(() => card.IsDetailsOpen);
            Assert.Equal("1 item couldn't be imported.", card.DetailsTitle);
            Assert.StartsWith("card-1.png: ", Assert.Single(card.DetailLines), StringComparison.Ordinal);

            viewModel.CopyImportSessionIdCommand.Execute(card);
            Assert.Equal([card.SessionId], copied);

            // Show photos: All Photos with this import only; the banner says which, and how many.
            viewModel.ShowImportSessionPhotosCommand.Execute(card);
            Assert.Equal(LibraryShellViewModel.LibraryPage, viewModel.CurrentPage);
            Assert.Equal(card.SessionId, viewModel.SelectedImportSessionFilter.ImportSessionId);
            await WaitUntilAsync(() => viewModel.PhotoTimelineTotalCount == 2);
            Assert.True(viewModel.IsCatalogFilterBannerVisible);
            Assert.Equal("Showing photos from the Camera Card import", viewModel.CatalogFilterBannerText);
            Assert.Equal("2 items", viewModel.CatalogFilterBannerCount);
            Assert.Equal("Photos and videos from the Camera Card import.", viewModel.LibraryGridSubtitle);

            // Show all photos: the filter goes, in one load.
            viewModel.ClearCatalogFilterBannerCommand.Execute(null);
            Assert.Null(viewModel.SelectedImportSessionFilter.ImportSessionId);
            Assert.False(viewModel.IsCatalogFilterBannerVisible);
            await WaitUntilAsync(() => viewModel.PhotoTimelineTotalCount != 2);
            Assert.Equal(12, viewModel.PhotoTimelineTotalCount);
            Assert.Equal("Every photo and video in your library.", viewModel.LibraryGridSubtitle);

            // The rule: choosing a library page shows that page whole; the import filter doesn't follow. Choosing All Photos
            // or Home while on them only scrolls to the anchor (T41: one page, two anchors), so the import stays there.
            viewModel.ShowImportSessionPhotosCommand.Execute(card);
            Assert.NotNull(viewModel.SelectedImportSessionFilter.ImportSessionId);
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            Assert.NotNull(viewModel.SelectedImportSessionFilter.ImportSessionId);
            viewModel.NavigateToPage(LibraryShellViewModel.FavoritesNavigation);
            Assert.Null(viewModel.SelectedImportSessionFilter.ImportSessionId);
            viewModel.ShowImportSessionPhotosCommand.Execute(card);
            viewModel.NavigateToPage(LibraryShellViewModel.RecentlyAddedNavigation);
            Assert.Null(viewModel.SelectedImportSessionFilter.ImportSessionId);
            viewModel.ShowImportSessionPhotosCommand.Execute(card);
            viewModel.NavigateToPage(LibraryShellViewModel.AlbumsNavigation);
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            Assert.Null(viewModel.SelectedImportSessionFilter.ImportSessionId);

            // Other filters the toolbar doesn't show get the banner too.
            viewModel.NavigateToPage(LibraryShellViewModel.AllPhotosNavigation);
            viewModel.SelectedMediaFilter = MediaFilterOption.Defaults.Single(option => option.Label == "Videos");
            viewModel.HasGpsOnly = true;
            Assert.True(viewModel.IsCatalogFilterBannerVisible);
            Assert.Equal("Showing: Videos · with location", viewModel.CatalogFilterBannerText);
            viewModel.ClearCatalogFilterBannerCommand.Execute(null);
            Assert.False(viewModel.IsCatalogFilterBannerVisible);
        }
        finally
        {
            if (opened is not null)
            {
                await opened.ShutdownAsync();
            }

            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Details_list_what_an_import_tried_and_the_history_skips_empty_sessions()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var sessions = new ImportSessionRepository(paths);
            await sessions.AddAsync(new ImportSession("imported", "IPhone", ImportSessionStatus.Completed, DateTimeOffset.UtcNow,
                SourceName: "iPhone 15 Pro", SourcePath: "device-key", ImportedCount: 0, ErrorCount: 1, ScanStatus: "Completed"));
            await sessions.AddAsync(new ImportSession("nothing", "Folder", ImportSessionStatus.Cancelled, DateTimeOffset.UtcNow.AddMinutes(-5),
                SourceName: "Empty", SourcePath: @"D:\Empty"));
            var items = new ImportSessionItemRepository(paths);
            await items.AddAsync(new ImportSessionItem("tried", "imported", "IMG_1.JPG", ImportItemStatus.Failed,
                ErrorCode: "PossiblyInICloud", PlanningStatus: "New", AccessStatus: "Readable"));
            await items.AddAsync(new ImportSessionItem("unreadable", "imported", "IMG_2.JPG", ImportItemStatus.Failed,
                ErrorCode: "Inaccessible", PlanningStatus: "Inaccessible", AccessStatus: "Inaccessible"));

            var catalog = new LibraryCatalogService();
            var history = await catalog.ListImportHistoryAsync(paths);
            Assert.Equal(["imported"], history.Select(session => session.SessionId));
            Assert.Null(history[0].DestinationPath);
            var failures = await catalog.ListImportFailuresAsync(paths, "imported");
            Assert.Equal(["IMG_1.JPG"], failures.Select(failure => failure.Filename));
            Assert.Empty(await catalog.ListImportPreviewsAsync(paths, "imported"));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void The_page_is_cards_not_a_table()
    {
        var main = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var start = main.IndexOf("<Grid x:Name=\"ImportHistoryPage\"", StringComparison.Ordinal);
        var end = main.IndexOf("<!-- Settings (T26)", start, StringComparison.Ordinal);
        var page = main[start..end];

        Assert.Contains("Title=\"Import history\"", page, StringComparison.Ordinal);
        Assert.Contains("Subtitle=\"Copies into this library from folders and iPhones.\"", page, StringComparison.Ordinal);
        foreach (var gone in new[] { "<DataGrid", "Load Session Assets", "Content=\"Refresh\"", "ShortSessionId", "SessionId}" })
        {
            Assert.DoesNotContain(gone, page, StringComparison.Ordinal);
        }

        Assert.Contains("VirtualizingPanel.IsVirtualizing=\"True\"", page, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding ImportHistoryItems}\"", page, StringComparison.Ordinal);
        Assert.Contains("Title=\"No imports yet\"", page, StringComparison.Ordinal);
        Assert.DoesNotMatch("#[0-9A-Fa-f]{6,8}", page);

        // The banner over the grid, with its one way out; the ⋯ menu's three actions.
        Assert.Contains("x:Name=\"CatalogFilterBanner\"", main, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding ClearCatalogFilterBannerCommand}\"", main, StringComparison.Ordinal);
        foreach (var action in new[] { "Show in Explorer", "Details", "Copy session ID" })
        {
            Assert.Matches($@"<MenuItem Header=""{Regex.Escape(action)}""", main);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class AlwaysConfirm : IUserConfirmationService
    {
        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null) => true;
    }
}
