using System.Text.RegularExpressions;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Folder Import (T32a): the page's states (Empty → Scanning → Ready → Add or Copy → Working → Done, or Error), the one
/// primary button and its label in each state, the copy confirmation, Stop between files (what is copied stays, the
/// source folder is untouched), throttled progress, and the old page's fake options gone.
/// </summary>
[Trait("Category", "Slow")]
public sealed class FolderImportPageTests
{
    [Fact]
    public void Progress_is_applied_at_most_once_per_interval_and_the_last_value_is_kept()
    {
        var now = TimeSpan.Zero;
        var scheduled = new List<(TimeSpan Delay, Action Run)>();
        var applied = new List<int>();
        var progress = new ThrottledProgress<int>(
            applied.Add,
            TimeSpan.FromMilliseconds(250),
            clock: () => now,
            schedule: (delay, run) => scheduled.Add((delay, run)));

        // A burst of 500 reports (an import after every file) is one flush, applied right away with the latest value.
        for (var value = 1; value <= 500; value++)
        {
            progress.Report(value);
        }

        Assert.Single(scheduled);
        Assert.Equal(TimeSpan.Zero, scheduled[0].Delay);
        scheduled[0].Run();
        Assert.Equal([500], applied);

        // The next burst waits for the rest of the interval.
        now = TimeSpan.FromMilliseconds(100);
        for (var value = 501; value <= 900; value++)
        {
            progress.Report(value);
        }

        Assert.Equal(2, scheduled.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(150), scheduled[1].Delay);
        now = TimeSpan.FromMilliseconds(250);
        scheduled[1].Run();
        Assert.Equal([500, 900], applied);

        // When the work ends the value still waiting is applied, and later reports are ignored.
        progress.Report(901);
        progress.Complete();
        Assert.Equal([500, 900, 901], applied);
        progress.Report(902);
        foreach (var (_, run) in scheduled.Skip(2))
        {
            run();
        }

        Assert.Equal([500, 900, 901], applied);
        Assert.Equal(3, progress.AppliedCount);
        Assert.Equal(TimeSpan.FromMilliseconds(250), LibraryShellViewModel.FolderImportProgressInterval);
    }

    [Fact]
    public async Task The_page_goes_from_empty_to_ready_with_one_primary_button()
    {
        await using var fixture = await PageFixture.CreateAsync(photos: 3, otherFiles: 1);
        var viewModel = fixture.ViewModel;

        Assert.Equal(FolderImportState.Empty, viewModel.FolderImportState);
        Assert.False(viewModel.IsFolderImportBarVisible);
        Assert.False(viewModel.HasFolderImportPrimary);

        await viewModel.ChooseImportFolderAsync();

        Assert.Equal(FolderImportState.Ready, viewModel.FolderImportState);
        Assert.True(viewModel.IsFolderImportBarVisible);
        Assert.Equal("3 photos · 1 other file will be skipped", viewModel.FolderImportCountsText);
        Assert.Equal(3, viewModel.FolderImportSamples.Count);
        Assert.True(viewModel.IsAddInPlaceMethod);
        Assert.Equal("Includes subfolders.", viewModel.FolderImportBarText);
        Assert.Equal("Add 3 items", viewModel.FolderImportPrimaryText);
        Assert.True(viewModel.FolderImportPrimaryCommand.CanExecute(null));
        Assert.Equal("Choose another folder", viewModel.FolderImportSecondaryText);
        Assert.Contains("Later changes are not followed.", viewModel.FolderImportCopyCardText);

        viewModel.IsCopyMethod = true;
        Assert.Equal("Copy 3 items…", viewModel.FolderImportPrimaryText);
        Assert.False(viewModel.IsAddInPlaceMethod);
        Assert.StartsWith("Copies 3 items · needs ", viewModel.FolderImportMethodSummary, StringComparison.Ordinal);
        viewModel.IsAddInPlaceMethod = true;
        Assert.Equal("Adds 3 items · needs no extra space", viewModel.FolderImportMethodSummary);

        // The folder's name in large, its path in small (shortened in the middle when long).
        Assert.Equal("Source", viewModel.FolderImportSourceName);
        Assert.Equal(LibraryShellViewModel.ShortenPathMiddle(fixture.Source, 72), viewModel.FolderImportSourcePathShort);

        // A new path starts over.
        viewModel.ImportSourcePath = "";
        Assert.Equal(FolderImportState.Empty, viewModel.FolderImportState);
        Assert.False(viewModel.IsFolderImportBarVisible);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_used_says_why_in_plain_words()
    {
        await using var fixture = await PageFixture.CreateAsync(photos: 1);
        var viewModel = fixture.ViewModel;

        viewModel.ImportSourcePath = Path.Combine(fixture.LibraryRoot, "Originals");
        Directory.CreateDirectory(viewModel.ImportSourcePath);
        await viewModel.ScanImportFolderPreviewAsync();
        Assert.Equal(FolderImportState.Error, viewModel.FolderImportState);
        Assert.Equal("This folder is inside your Pearl library. Choose a different folder.", viewModel.FolderImportErrorText);
        Assert.False(viewModel.IsFolderImportBarVisible);

        viewModel.ImportSourcePath = Path.Combine(fixture.Root, "gone");
        await viewModel.ScanImportFolderPreviewAsync();
        Assert.Equal(FolderImportState.Error, viewModel.FolderImportState);
        Assert.Contains("can't be found", viewModel.FolderImportErrorText, StringComparison.Ordinal);

        var notes = Path.Combine(fixture.Root, "Notes");
        Directory.CreateDirectory(notes);
        File.WriteAllText(Path.Combine(notes, "readme.txt"), "not a photo");
        viewModel.ImportSourcePath = notes;
        await viewModel.ScanImportFolderPreviewAsync();
        Assert.Equal(FolderImportState.Error, viewModel.FolderImportState);
        Assert.Equal("There are no photos or videos in this folder. Choose a different folder.", viewModel.FolderImportErrorText);
    }

    [Fact]
    public async Task Add_indexes_in_place_and_ends_with_the_way_to_the_photos()
    {
        await using var fixture = await PageFixture.CreateAsync(photos: 3);
        var viewModel = fixture.ViewModel;
        var before = LibraryRootIndexingTests.SnapshotFiles(fixture.Source);
        await viewModel.ChooseImportFolderAsync();

        viewModel.FolderImportPrimaryCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.FolderImportState is FolderImportState.Done or FolderImportState.Error);

        Assert.Equal(FolderImportState.Done, viewModel.FolderImportState);
        Assert.Equal("3 items added from Source", viewModel.FolderImportResultText);
        Assert.False(viewModel.HasFolderImportFailures);
        Assert.Equal("Show these photos", viewModel.FolderImportPrimaryText);
        Assert.Equal("Add another folder", viewModel.FolderImportSecondaryText);

        // The result as a result: a title, where the photos went, the figures, the pictures; its buttons are in the
        // card (no bar).
        // T121: the main number is снимки (items), as in All photos; then of them photos and videos; then the files.
        Assert.Equal("3 items added", viewModel.FolderImportResultTitle);
        Assert.Equal("Added to your library from Source. Nothing was copied.", viewModel.FolderImportResultSubtitle);
        Assert.Equal("3 photos · 0 videos", viewModel.FolderImportKindsLine);
        Assert.Equal("3 files read", viewModel.FolderImportFilesLine);
        Assert.False(viewModel.HasFolderImportSkippedDetails);
        Assert.Empty(viewModel.FolderImportStats);
        Assert.Equal("Open All photos", viewModel.FolderImportShowPhotosText);
        Assert.Equal(3, viewModel.FolderImportResultSamples.OfType<ImportPreviewItem>().Count());
        Assert.Empty(viewModel.FolderImportResultSamples.OfType<ImportMoreTile>());
        Assert.False(viewModel.IsFolderImportBarVisible);

        // The result comes as soon as the folder is listed (T120); the folder list and the grid catch up just after.
        await WaitUntilAsync(() => !viewModel.IsLibraryIndexing);

        // The empty page lists the folder now, for context.
        var listed = Assert.Single(viewModel.ImportPageLibraryFolders);
        Assert.Equal("Source", listed.DisplayName);
        Assert.True(viewModel.HasImportPageLibraryFolders);
        Assert.Equal(3, viewModel.AssetCount);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(fixture.LibraryRoot, "Originals"), "*", SearchOption.AllDirectories));
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(fixture.Source));

        viewModel.FolderImportSecondaryCommand.Execute(null);
        Assert.Equal(FolderImportState.Empty, viewModel.FolderImportState);
        Assert.Empty(viewModel.ImportSourcePath);
    }

    [Fact]
    public async Task Copy_asks_first_then_shows_what_was_copied_and_skipped()
    {
        await using var fixture = await PageFixture.CreateAsync(photos: 2);
        var viewModel = fixture.ViewModel;
        await viewModel.ChooseImportFolderAsync();
        viewModel.IsCopyMethod = true;

        // Declined: nothing is copied and the page stays ready.
        fixture.Confirmations.Answer = false;
        await viewModel.ImportFolderAsync();
        Assert.Equal(FolderImportState.Ready, viewModel.FolderImportState);
        Assert.Equal(0, viewModel.AssetCount);

        fixture.Confirmations.Answer = true;
        await viewModel.ImportFolderAsync();
        var (title, message) = fixture.Confirmations.Asked[^1];
        // The Pearl dialog (T66): the question, its button copies by name, its lines say from where, what is skipped, the space.
        Assert.Equal("Copy 2 items into your Pearl library?", title);
        Assert.Equal(("Copy 2 items", ConfirmationKind.Normal), fixture.Confirmations.Verbs[^1]);
        Assert.StartsWith($"From {LibraryShellViewModel.ShortenPathMiddle(fixture.Source, 60)}", message, StringComparison.Ordinal);
        Assert.Contains("Already in your library — skipped", message, StringComparison.Ordinal);
        Assert.Contains("Needs about", message, StringComparison.Ordinal);
        Assert.Contains("The original folder is not changed", message, StringComparison.Ordinal);

        Assert.Equal(FolderImportState.Done, viewModel.FolderImportState);
        Assert.Equal("2 copied · 0 already in your library, skipped · 0 couldn't be copied", viewModel.FolderImportResultText);
        Assert.Equal("2 photos copied", viewModel.FolderImportResultTitle);
        Assert.Equal("Copied into your Pearl library from Source", viewModel.FolderImportResultSubtitle);
        Assert.Equal([new ImportResultStat("2", "Copied"), new ImportResultStat("0", "Already in library")], viewModel.FolderImportStats);
        Assert.Equal(2, viewModel.FolderImportResultSamples.Count);
        Assert.False(viewModel.IsFolderImportResultPartial);
        Assert.Equal(2, viewModel.AssetCount);

        // The same folder again: everything is already in the library.
        viewModel.ImportSourcePath = fixture.Source;
        await viewModel.ScanImportFolderPreviewAsync();
        viewModel.IsCopyMethod = true;
        await viewModel.ImportFolderAsync();
        Assert.Equal("0 copied · 2 already in your library, skipped · 0 couldn't be copied", viewModel.FolderImportResultText);
        Assert.Equal("Already in your library", viewModel.FolderImportResultTitle);
        Assert.Empty(viewModel.FolderImportResultSamples);

        // Show these photos: All Photos filtered to this copy.
        viewModel.FolderImportPrimaryCommand.Execute(null);
        Assert.Equal(LibraryShellViewModel.LibraryPage, viewModel.CurrentPage);
        Assert.NotNull(viewModel.SelectedImportSessionFilter.ImportSessionId);
    }

    [Fact]
    public async Task Stop_ends_the_copy_after_the_current_file_and_keeps_what_was_copied()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            for (var index = 0; index < 5; index++)
            {
                TestImageFactory.CreatePng(Path.Combine(source, $"stop-{index}.png"), 300 + index, 200);
            }

            var before = LibraryRootIndexingTests.SnapshotFiles(source);
            using var stop = new CancellationTokenSource();
            var reports = new List<FolderImportProgress>();
            var copying = 0;
            var executor = new FolderImportExecutor(copyFile: async (from, to, token) =>
            {
                copying++;
                if (copying == 2)
                {
                    // Stop is pressed while the second file is being copied: that file still finishes.
                    await stop.CancelAsync();
                }

                await using var input = File.OpenRead(from);
                await using var output = File.Create(to);
                await input.CopyToAsync(output, token);
            });
            var control = new FolderImportRunControl
            {
                Progress = new SynchronousProgress<FolderImportProgress>(reports.Add),
                StopToken = stop.Token
            };

            var result = await executor.PlanAndExecuteAsync(paths, source, ImportOptions.Default, control);

            Assert.True(result.Stopped);
            Assert.Equal(2, result.ImportedCount);
            Assert.Equal(3, result.NotStartedCount);
            Assert.Equal(2, copying);
            Assert.Equal(2, (await new AssetRepository(paths).ListAsync()).Count);
            var session = await new ImportSessionRepository(paths).GetByIdAsync(result.SessionId);
            Assert.Equal(ImportSessionStatus.Cancelled, session!.Status);
            Assert.Equal(2, session.ImportedCount);
            Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(source));

            // Progress: once before the first file, then after each file, with the file just processed.
            Assert.Equal([0, 1, 2], reports.Select(report => report.Processed));
            Assert.All(reports, report => Assert.Equal(5, report.Total));
            Assert.Null(reports[0].LastSourcePath);
            Assert.All(reports.Skip(1), report => Assert.StartsWith(source, report.LastSourcePath, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public async Task The_scan_counts_as_it_goes_and_knows_what_a_copy_needs()
    {
        var source = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(source);
            for (var index = 0; index < 150; index++)
            {
                File.WriteAllText(Path.Combine(source, $"note-{index}.txt"), "x");
            }

            TestImageFactory.CreatePng(Path.Combine(source, "one.png"), 320, 200);
            var counts = new List<int>();
            var preview = await new FolderImportPreviewService().PreviewAsync(source, new SynchronousProgress<int>(counts.Add));

            Assert.Equal(151, preview.TotalFiles);
            Assert.Equal([100, 151], counts);
            Assert.Equal(new FileInfo(Path.Combine(source, "one.png")).Length, preview.ImportableBytes);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public void The_progress_strip_adds_a_couple_of_new_pictures_at_a_time_in_order()
    {
        var ribbon = new ImportRibbon();
        string Clip(int index) => Path.Combine(Path.GetTempPath(), $"clip-{index:00}.mov");
        string[] Shown() => [.. ribbon.Items.Select(item => item.Name)];

        // Twenty files done between two updates: the two newest appear.
        for (var index = 1; index <= 20; index++)
        {
            ribbon.Remember(Clip(index));
        }

        ribbon.Apply();
        Assert.Equal(["clip-19.mov", "clip-20.mov"], Shown());
        Assert.All(ribbon.Items, item => Assert.True(item.IsVideo));

        // Then a file at a time: the strip grows in order up to eight, the oldest leaving.
        for (var index = 21; index <= 30; index++)
        {
            ribbon.Remember(Clip(index));
            ribbon.Apply();
        }

        Assert.Equal(ImportRibbon.Size, ribbon.Items.Count);
        Assert.Equal(Enumerable.Range(23, 8).Select(index => $"clip-{index:00}.mov"), Shown());
        ribbon.Apply();
        Assert.Equal(ImportRibbon.Size, ribbon.Items.Count);
    }

    [Theory]
    [InlineData(@"D:\Photos\Summer 2024", @"D:\Photos\Summer 2024")]
    [InlineData(@"C:\Users\remmi\AppData\Local\Temp\claude\K--AI-Codex-Pearl-Photos\4e620717-2f32\scratchpad\t32-manual\Camera Card",
        @"C:\Users\…\t32-manual\Camera Card")]
    [InlineData(@"E:\Archive\2019\Family\Holidays\A folder with a very long name indeed, the longest of them all, really",
        @"…them all, really")]
    public void Long_paths_are_shortened_in_the_middle(string path, string expected)
    {
        var shown = LibraryShellViewModel.ShortenPathMiddle(path, 48);
        if (expected.StartsWith('…'))
        {
            Assert.EndsWith(expected[1..], shown, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(expected, shown);
        }

        Assert.True(shown.Length <= 48, shown);
    }

    [Fact]
    public async Task Previews_of_photos_taken_sideways_are_upright()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            // Stored 64 x 32 (landscape) with EXIF orientation 6: shown turned a quarter, so upright it is portrait.
            var sideways = Path.Combine(folder, "sideways.jpg");
            OrientationTests.WriteMarkerJpeg(sideways, 6);
            var image = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(await ImportPreviewImages.LoadAsync(sideways));
            Assert.True(image.PixelHeight > image.PixelWidth, $"{image.PixelWidth} x {image.PixelHeight}");

            var upright = Path.Combine(folder, "upright.jpg");
            OrientationTests.WriteMarkerJpeg(upright, 1);
            var plain = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(await ImportPreviewImages.LoadAsync(upright));
            Assert.True(plain.PixelWidth > plain.PixelHeight, $"{plain.PixelWidth} x {plain.PixelHeight}");
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void Failures_are_explained_in_plain_words()
    {
        Assert.Equal("The file was moved or deleted before it could be copied.", LibraryShellViewModel.DescribeImportFailure("SOURCE_NOT_FOUND", null));
        Assert.Equal("There isn't enough free space on the library's drive.", LibraryShellViewModel.DescribeImportFailure("STAGING_COPY_FAILED", "There is not enough space on the disk."));
        Assert.Equal("The copy didn't match the original, so it wasn't added.", LibraryShellViewModel.DescribeImportFailure("STAGING_VERIFY_FAILED", "size mismatch"));
        Assert.Equal("Something went wrong with this file.", LibraryShellViewModel.DescribeImportFailure("SOMETHING_NEW", null));
    }

    [Fact]
    public void The_page_has_no_fake_options_and_no_wrong_destination()
    {
        var main = ReadDesktop("MainWindow.xaml");
        var start = main.IndexOf("<desktop:ImportPageLayout x:Name=\"FolderImportPage\"", StringComparison.Ordinal);
        var page = main[start..main.IndexOf("</desktop:ImportPageLayout>", start, StringComparison.Ordinal)];

        // Checkboxes that cannot be changed are promises dressed as settings: none, anywhere in the window.
        foreach (Match checkBox in Regex.Matches(main, @"<CheckBox\b[^>]*>"))
        {
            Assert.DoesNotContain("IsHitTestVisible=\"False\"", checkBox.Value, StringComparison.Ordinal);
        }

        // The only option is the real one, inside the Copy choice.
        Assert.Single(Regex.Matches(page, @"<CheckBox\b"));
        Assert.Contains("IsChecked=\"{Binding SkipExactDuplicatesForImport}\"", page, StringComparison.Ordinal);
        foreach (var gone in new[] { "Importing to", "How it works", "Copy Options", "Import Summary", "About this import",
                                     "Advanced path input", "Recent Imports", "DonutChart", "CurrentLibraryPath", "<Expander" })
        {
            Assert.DoesNotContain(gone, page, StringComparison.Ordinal);
        }

        // One primary button, in the action bar; the safety promise is said once (the subtitle).
        Assert.Single(Regex.Matches(page, @"Style=""\{StaticResource PearlBarPrimaryButtonStyle\}"" *\r?\n *Command=""\{Binding FolderImportPrimaryCommand\}"""));
        Assert.Contains("Subtitle=\"Bring a folder of photos and videos into Pearl. Your files are never changed.\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("originals are never changed", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch("#[0-9A-Fa-f]{6,8}", page);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }
    }

    private static string ReadDesktop(params string[] parts)
        => SourceText.Read(Path.Combine([FindRepositoryRoot(), "src", "PearlPhotos.Desktop", .. parts]));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }

    // T55 (P10) ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Adding_in_place_can_be_stopped_keeps_what_was_added_and_Continue_adds_the_rest()
    {
        await using var fixture = await PageFixture.CreateAsync(photos: 400);
        var viewModel = fixture.ViewModel;
        await viewModel.ChooseImportFolderAsync();
        Assert.True(viewModel.IsAddInPlaceMethod);

        // Stop as soon as it can be pressed (I8), as copying can be stopped (small files are added faster than the
        // progress is shown, so the test does not wait for it).
        var stopped = false;
        string? whileStopping = null;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (!stopped && e.PropertyName == nameof(LibraryShellViewModel.FolderImportSecondaryText)
                && viewModel.FolderImportState == FolderImportState.Working && viewModel.FolderImportSecondaryCommand.CanExecute(null))
            {
                stopped = true;
                Assert.Equal("Stop", viewModel.FolderImportSecondaryText);
                viewModel.FolderImportSecondaryCommand.Execute(null);
                whileStopping = viewModel.FolderImportSecondaryText;
            }
        };
        viewModel.FolderImportPrimaryCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.FolderImportState is FolderImportState.Done or FolderImportState.Error);

        Assert.True(stopped);
        Assert.Equal("Stopping…", whileStopping);
        Assert.Equal(FolderImportState.Done, viewModel.FolderImportState);
        Assert.Equal(ImportOutcome.Stopped, viewModel.FolderImportOutcome);
        Assert.True(viewModel.IsFolderImportResultStopped);
        Assert.False(viewModel.IsFolderImportResultSuccess);
        Assert.StartsWith("Adding stopped · ", viewModel.FolderImportResultTitle, StringComparison.Ordinal);
        Assert.Contains(viewModel.FolderImportResultSubtitle, new[] { "Source stays in your library with what was added. Nothing was copied.", "Nothing was copied or changed. Continue adds the folder." });
        Assert.StartsWith("Continue", viewModel.FolderImportDoneNextText, StringComparison.Ordinal);
        var paths = PearlPhotos.Core.LibraryPaths.FromRoot(fixture.LibraryRoot);
        var atStop = await new AssetRepository(paths).CountAsync();
        Assert.True(atStop < 400, $"{atStop} added before Stop");

        // Continue: the rest is added; nothing is copied and the folder is as it was.
        viewModel.FolderImportDoneNextCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.FolderImportState == FolderImportState.Done && viewModel.FolderImportOutcome != ImportOutcome.Stopped && !viewModel.IsLibraryIndexing);
        Assert.Equal(400, await new AssetRepository(paths).CountAsync());
        Assert.Equal(400, Directory.EnumerateFiles(fixture.Source).Count());
    }

    [Fact]
    public async Task Before_anything_is_added_the_folder_says_what_is_already_in_the_library()
    {
        await using var fixture = await PageFixture.CreateAsync(photos: 2);
        var viewModel = fixture.ViewModel;
        await viewModel.ChooseImportFolderAsync();
        Assert.Equal(0, viewModel.FolderImportAlreadyInLibraryCount);
        viewModel.IsCopyMethod = true;
        await viewModel.ImportFolderAsync();
        Assert.Equal(FolderImportState.Done, viewModel.FolderImportState);

        // Another folder with the same two photos and a new one (I16): said before the import, from the catalog.
        var again = Path.Combine(fixture.Root, "Again");
        Directory.CreateDirectory(again);
        foreach (var file in Directory.GetFiles(fixture.Source))
        {
            File.Copy(file, Path.Combine(again, Path.GetFileName(file)));
        }

        TestImageFactory.CreatePng(Path.Combine(again, "new.png"), 500, 300);
        viewModel.ImportSourcePath = again;
        await viewModel.ScanImportFolderPreviewAsync();
        await WaitUntilAsync(() => viewModel.FolderImportAlreadyInLibraryCount == 2);
        Assert.Equal(FolderImportState.Ready, viewModel.FolderImportState);
        Assert.Equal("3 photos · 2 already in your library", viewModel.FolderImportCountsText);
    }

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class RecordingConfirmations : IUserConfirmationService
    {
        public bool Answer { get; set; } = true;

        public List<(string Title, string Message)> Asked { get; } = [];

        public List<(string Text, ConfirmationKind Kind)> Verbs { get; } = [];

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
        {
            message = TestConfirmation.Text(message, lines);
            Verbs.Add((confirmText, kind));
            Asked.Add((title, message));
            return Answer;
        }
    }

    private sealed class FixedPicker(string path) : IFolderPickerService
    {
        public string? PickFolder(string? initialPath = null, string? title = null) => path;
    }

    /// <summary>A library and, next to it, a source folder of photos (each a different picture) plus other files.</summary>
    private sealed class PageFixture : IAsyncDisposable
    {
        private PageFixture(string root, LibraryShellViewModel viewModel, RecordingConfirmations confirmations)
        {
            Root = root;
            ViewModel = viewModel;
            Confirmations = confirmations;
        }

        public string Root { get; }

        public string LibraryRoot => Path.Combine(Root, "Library");

        public string Source => Path.Combine(Root, "Source");

        public LibraryShellViewModel ViewModel { get; }

        public RecordingConfirmations Confirmations { get; }

        public static async Task<PageFixture> CreateAsync(int photos, int otherFiles = 0)
        {
            var root = TestLibraryFactory.CreateTempLibraryPath();
            var source = Path.Combine(root, "Source");
            Directory.CreateDirectory(source);
            for (var index = 0; index < photos; index++)
            {
                TestImageFactory.CreatePng(Path.Combine(source, $"photo-{index}.png"), 320 + index, 200);
            }

            for (var index = 0; index < otherFiles; index++)
            {
                File.WriteAllText(Path.Combine(source, $"notes-{index}.txt"), "not a photo");
            }

            var confirmations = new RecordingConfirmations();
            var viewModel = new LibraryShellViewModel(confirmationService: confirmations, folderPickerService: new FixedPicker(source));
            await viewModel.OpenLibraryAsync(Path.Combine(root, "Library"));
            viewModel.NavigateToPage(LibraryShellViewModel.ImportFolderPage);
            return new PageFixture(root, viewModel, confirmations);
        }

        public async ValueTask DisposeAsync()
        {
            await ViewModel.ShutdownAsync();
            TestLibraryFactory.DeleteTempLibrary(Root);
        }
    }
}
