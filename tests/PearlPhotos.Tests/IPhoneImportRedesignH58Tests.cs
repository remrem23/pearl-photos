using System.Xml.Linq;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class IPhoneImportRedesignH58Tests
{
    [Fact]
    public void IPhone_import_page_uses_the_import_template_without_the_old_form_promises_or_source_delete()
    {
        var root = FindRepositoryRoot();
        var mainWindow = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        var viewPath = Path.Combine(root, "src", "PearlPhotos.Desktop", "Views", "IPhoneImportView.xaml");
        var viewText = SourceText.Read(viewPath);
        var document = XDocument.Parse(viewText);
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace desktop = "clr-namespace:PearlPhotos.Desktop";
        string? Name(XElement element) => (string?)element.Attribute(x + "Name");

        Assert.Equal(1, CountOccurrences(mainWindow, "<views:IPhoneImportView"));
        Assert.DoesNotContain("iPhone Scan Preview", mainWindow, StringComparison.Ordinal);
        Assert.DoesNotContain("Refresh iPhone Devices", mainWindow, StringComparison.Ordinal);

        // The template of Folder Import (T32a, T32b): one card, the bar, no right panel.
        var layout = Assert.Single(document.Descendants(desktop + "ImportPageLayout"));
        Assert.Equal("Import from iPhone", (string?)layout.Attribute("Title"));
        Assert.Equal("Copy photos and videos from your iPhone over USB.", (string?)layout.Attribute("Subtitle"));

        // The showcase until there is a scan (T32b rework): the phone picture (a theme style, from the former DeviceHero),
        // the name with its status chip, and the safety line said once. With a scan to choose from (T68) it is one line:
        // the iPhone, its status, when it was scanned, the numbers in one phrase, the read-only promise, Scan again and
        // Import history; the large number tiles are gone, so the grid has the page's height.
        var showcase = Assert.Single(document.Descendants(desktop + "ImportPageLayout.Showcase"));
        var large = showcase.Descendants().Single(element => Name(element) == "IPhoneShowcase");
        Assert.Contains(large.Descendants(presentation + "ContentControl"), element =>
            (string?)element.Attribute("Style") == "{StaticResource PearlPhoneIllustrationStyle}");
        Assert.Contains(large.Descendants(), element => Name(element) == "IPhoneStatusChip");
        foreach (var promise in new[] { "Your iPhone is only read", "Every copy is checked", "Stays on this PC" })
        {
            Assert.Single(large.Descendants().Where(element => (string?)element.Attribute("Text") == promise));
        }

        var line = showcase.Descendants().Single(element => Name(element) == "IPhoneDeviceLine");
        Assert.Equal("{Binding IsIPhoneGridVisible, Converter={StaticResource BoolToVisibility}}", (string?)line.Attribute("Visibility"));
        Assert.Equal("{Binding IsIPhonePageHeaderVisible, Converter={StaticResource BoolToVisibility}}", (string?)large.Attribute("Visibility"));
        Assert.Equal("{Binding IsIPhonePageHeaderVisible}", (string?)layout.Attribute("IsHeaderVisible"));
        foreach (var text in new[] { "{Binding IPhoneShowcaseName}", "{Binding IPhoneShowcaseStatusText}", "{Binding IPhoneScanStatusLine}", "{Binding IPhoneCountsLine}", "Your iPhone is only read", "Import history" })
        {
            Assert.Contains(line.Descendants(), element => (string?)element.Attribute("Text") == text);
        }

        Assert.Contains(line.Descendants(presentation + "Button"), button => (string?)button.Attribute("Content") == "Scan again");
        Assert.DoesNotContain(document.Descendants(), element => Name(element) is "IPhoneStats" or "IPhoneStatSelected");

        // The filters are over the grid, each with its count, then the kinds (T68).
        var bar = document.Descendants().Single(element => Name(element) == "IPhonePickerBar");
        Assert.Equal(
            ["{Binding IsIPhoneShowAll, Mode=OneWay}", "{Binding IsIPhoneShowNew, Mode=OneWay}", "{Binding IsIPhoneShowInLibrary, Mode=OneWay}", "{Binding IsIPhoneShowCantCopy, Mode=OneWay}"],
            bar.Descendants(presentation + "RadioButton").Where(radio => (string?)radio.Attribute("GroupName") == "IPhoneShow").Select(radio => (string?)radio.Attribute("IsChecked")));
        Assert.Equal(
            ["Photos and videos", "Photos", "Videos"],
            bar.Descendants(presentation + "RadioButton").Where(radio => (string?)radio.Attribute("GroupName") == "IPhoneKind").Select(radio => (string?)radio.Attribute("Content")));
        Assert.Contains(bar.Descendants(presentation + "Slider"), slider => (string?)slider.Attribute("Value") == "{Binding IPhoneTileSize}");
        foreach (var item in new[] { "Select all — don't copy duplicates", "Select all — copy duplicates too", "Clear selection" })
        {
            Assert.Contains(bar.Descendants(), element => (string?)element.Attribute("Text") == item);
        }
        Assert.Equal(3, document.Descendants().Count(element => (string?)element.Attribute("Style") == "{StaticResource IPhoneStepCardStyle}"));
        foreach (var gone in new[]
                 {
                     "DeviceHero", "SourceStatusCard", "ImportOptionsCard", "FoundItemsPreview", "SummaryPanel", "BottomActionBar",
                     "PearlSidePanelWidth", "1. Source Status", "2. Import Options", "Import Summary", "Preserve Live Photos",
                     "Originals preserved", "Privacy first", "Local-first import", "Selected items only", "Media found", "Likely existing",
                     "Delete after import", "iPhone 15", "256 GB", "<Expander"
                 })
        {
            Assert.DoesNotContain(gone, viewText, StringComparison.Ordinal);
        }

        // No pretend settings: no checkbox or toggle that can't be changed or isn't bound to a setting.
        foreach (var option in document.Descendants().Where(element => element.Name == presentation + "CheckBox" || element.Name == presentation + "ToggleButton"))
        {
            Assert.Null(option.Attribute("IsHitTestVisible"));
            Assert.Null(option.Attribute("IsEnabled") is { } enabled && enabled.Value == "False" ? enabled : null);
            Assert.StartsWith("{Binding ", (string?)option.Attribute("IsChecked") ?? "", StringComparison.Ordinal);
        }

        // No ✓/× status marks; colours are theme resources only.
        Assert.DoesNotContain("Kind=\"Close\"", viewText, StringComparison.Ordinal);
        Assert.DoesNotMatch("#[0-9A-Fa-f]{6,8}", viewText);

        // One primary button a state: the start's (not connected, not ready, ready, scan failed), Import in the bar
        // (reviewed), Show imported photos (done). They show in states that never meet. The card before a new iPhone's
        // first scan (T142) has its own, "Done — scan the iPhone"; the start's button hides while the card is there.
        var primaries = document.Descendants(presentation + "Button")
            .Where(button => ((string?)button.Attribute("Style"))?.Contains("PearlAccentButtonStyle", StringComparison.Ordinal) == true
                             || ((string?)button.Attribute("Style"))?.Contains("PearlBarPrimaryButtonStyle", StringComparison.Ordinal) == true)
            .Select(Name)
            .ToArray();
        Assert.Equal(["IPhoneFirstTipsDoneButton", "IPhoneImportButton", "IPhoneStartButton", "IPhoneShowPhotosButton"], primaries);
        Assert.Contains("Visibility=\"{Binding IsIPhoneReviewed, Converter={StaticResource BoolToVisibility}}\" />", viewText, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"IPhoneStart\"", viewText, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding IsIPhoneStartVisible, Converter={StaticResource BoolToVisibility}}\"", viewText, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding IsIPhoneDone, Converter={StaticResource BoolToVisibility}}\"", viewText, StringComparison.Ordinal);

        // The grid virtualizes; diagnostics stay behind "Having trouble?".
        Assert.Contains("VirtualizingPanel.IsVirtualizing=\"True\"", viewText, StringComparison.Ordinal);
        Assert.Contains("ItemsSource=\"{Binding IPhonePickerRows}\"", viewText, StringComparison.Ordinal);
        Assert.Contains("VirtualizingPanel.VirtualizationMode=\"Recycling\"", viewText, StringComparison.Ordinal);
        var diagnosticsButton = document.Descendants(presentation + "Button")
            .Single(element => (string?)element.Attribute("Content") == "Check the connection");
        Assert.Contains(diagnosticsButton.Ancestors(), element => Name(element) == "IPhoneTroubleshooting");
        Assert.Contains("Text=\"Having trouble?\"", viewText, StringComparison.Ordinal);

        // What used to be computed and never shown is on the page now.
        foreach (var shown in new[] { "IPhoneImportWarningBanner", "IPhoneImportRecoveryActions", "IPhoneImportItemResults", "IPhoneScanStatusToolTip", "IPhonePartialText" })
        {
            Assert.Contains($"{{Binding {shown}}}", viewText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Fresh_scan_starts_empty_and_selection_presets_batch_persist_only_eligible_items()
    {
        var setup = await CreateScanSetupAsync(IPhoneMediaScanStatuses.Completed, IPhoneScanTerminationReasons.Exhausted);
        try
        {
            var viewModel = new LibraryShellViewModel(coordinator: setup.Coordinator);
            await viewModel.OpenLibraryAsync(setup.Paths.Root);
            await viewModel.RefreshIPhoneDevicesAsync();
            await viewModel.ScanIPhoneAsync();

            Assert.Equal(4, viewModel.IPhoneScanTotalFound);
            Assert.Equal(0, viewModel.IPhoneSelectedCount);
            Assert.Equal(IPhoneSelectionPresets.Manual, viewModel.IPhoneSelectionPreset);
            Assert.Equal("Select items to import", viewModel.IPhoneImportBlockReason);
            Assert.False(viewModel.CanImportIPhone);

            // New counts what isn't known to be in the library (T68): an item the scan couldn't place is new too (an
            // exact copy of a library photo is still skipped by its SHA-256 when duplicates are not copied).
            Assert.Equal(IPhoneCandidateCategory.Unsure, viewModel.IPhoneMediaCandidates.Single(row => row.CandidateId == "unknown-photo").Category);
            Assert.Equal(3, viewModel.IPhoneNewCount);
            Assert.Equal(1, viewModel.IPhoneInLibraryCount);
            await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
            Assert.Equal(3, viewModel.IPhoneSelectedCount);
            Assert.True(viewModel.SkipExactDuplicatesForImport);
            Assert.Equal(["new-photo", "new-video", "unknown-photo"], await SelectedIdsAsync(setup.Paths, setup.SessionId));

            // Select all, duplicates copied too: the one already in the library as well, and the rule says so.
            await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.AllEligible);
            Assert.Equal(4, viewModel.IPhoneSelectedCount);
            Assert.False(viewModel.SkipExactDuplicatesForImport);
            Assert.Equal("Duplicates: copied again", viewModel.IPhoneDuplicatesText);
            Assert.Equal(
                ["existing-photo", "new-photo", "new-video", "unknown-photo"],
                await SelectedIdsAsync(setup.Paths, setup.SessionId));

            // Back to "not copied": what is already in the library is cleared, in the scan session too.
            viewModel.ToggleIPhoneDuplicatesCommand.Execute(null);
            await viewModel.FlushIPhoneSelectionAsync();
            Assert.Equal(3, viewModel.IPhoneSelectedCount);
            Assert.Equal(["new-photo", "new-video", "unknown-photo"], await SelectedIdsAsync(setup.Paths, setup.SessionId));

            Assert.Equal("Choose where to save", viewModel.IPhoneImportBlockReason);
            var destination = TestLibraryFactory.CreateIPhoneDestination(setup.Paths, "ChosenDestination");
            Directory.CreateDirectory(destination);
            viewModel.IPhoneDestinationFolderPath = destination;
            Assert.True(viewModel.CanImportIPhone);
            Assert.Null(viewModel.IPhoneImportBlockReason);
            Assert.Equal("Import 3 items", viewModel.IPhoneImportButtonText);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(setup.Paths.Root);
        }
    }

    [Fact]
    public async Task Partial_scan_keeps_the_summary_truthful_and_import_blocked_until_acknowledged()
    {
        var setup = await CreateScanSetupAsync(IPhoneMediaScanStatuses.Partial, IPhoneScanTerminationReasons.DepthLimit);
        try
        {
            var viewModel = new LibraryShellViewModel(coordinator: setup.Coordinator);
            await viewModel.OpenLibraryAsync(setup.Paths.Root);
            await viewModel.RefreshIPhoneDevicesAsync();
            await viewModel.ScanIPhoneAsync();
            await viewModel.ApplyIPhoneSelectionPresetAsync(IPhoneSelectionPresets.NewItems);
            var destination = TestLibraryFactory.CreateIPhoneDestination(setup.Paths, "ChosenDestination");
            Directory.CreateDirectory(destination);
            viewModel.IPhoneDestinationFolderPath = destination;

            Assert.True(viewModel.IsIPhoneScanPartial);
            Assert.Equal(IPhoneScanTerminationReasons.DepthLimit, viewModel.IPhoneScanTerminationReason);
            Assert.False(viewModel.IPhonePartialImportAcknowledged);
            Assert.False(viewModel.CanImportIPhone);
            Assert.Equal("Confirm the incomplete scan", viewModel.IPhoneImportBlockReason);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(setup.Paths.Root);
        }
    }

    private static async Task<ScanSetup> CreateScanSetupAsync(string scanStatus, string terminationReason)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var device = new IPhoneDeviceView(
            DeviceId: "privacy-safe-fake-device",
            DisplayName: "Test iPhone",
            BackendKind: DeviceImportBackendKind.Wpd,
            AccessStatus: IPhoneDeviceAccessStatus.Accessible,
            IsAccessible: true,
            LastSeenAtUtc: DateTimeOffset.UtcNow,
            UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.Accessible),
            RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.Accessible),
            StableDeviceHash: "privacy-safe-hash");
        var candidates = new[]
        {
            Candidate("new-photo", "IMG_1001.JPG", MediaType.Photo, IPhoneMediaPlanningStatus.New, 1_200_000),
            Candidate("new-video", "IMG_1002.MOV", MediaType.Video, IPhoneMediaPlanningStatus.New, 3_500_000),
            Candidate("unknown-photo", "IMG_1003.HEIC", MediaType.Photo, IPhoneMediaPlanningStatus.Unknown, 1_800_000),
            Candidate("existing-photo", "IMG_1004.JPG", MediaType.Photo, IPhoneMediaPlanningStatus.LikelyExisting, 900_000)
        };
        var sessionId = AssetId.New().Value;
        await new ImportSessionRepository(paths).AddAsync(new ImportSession(
            Id: sessionId,
            SourceType: ImportSourceType.IPhone.ToString(),
            Status: ImportSessionStatus.Pending,
            StartedAtUtc: DateTimeOffset.UtcNow,
            SourceName: "Test iPhone",
            SourcePath: "redacted-fake-device",
            TotalFound: candidates.Length,
            ScanStatus: scanStatus,
            ScanTerminationReason: terminationReason,
            ScanBackend: "FakeWPD",
            IsActionable: true));
        var itemRepository = new ImportSessionItemRepository(paths);
        foreach (var candidate in candidates)
        {
            await itemRepository.AddAsync(new ImportSessionItem(
                Id: candidate.CandidateId,
                SessionId: sessionId,
                SourceName: candidate.OriginalFilename,
                Status: ImportItemStatus.Pending,
                SourcePath: candidate.SourcePath,
                IsSelected: false,
                PlanningStatus: candidate.PlanningStatus.ToString(),
                MediaType: candidate.MediaTypeGuess.ToString(),
                FileSize: candidate.FileSize,
                ModifiedAtUtc: candidate.ModifiedAtUtc,
                AccessStatus: candidate.AccessStatus.ToString()));
        }

        var scanResult = new IPhoneMediaScanResult(
            ScanId: AssetId.New().Value,
            Device: device,
            StartedAtUtc: DateTimeOffset.UtcNow,
            FinishedAtUtc: DateTimeOffset.UtcNow,
            Candidates: candidates,
            Warnings: [],
            UserMessage: scanStatus == IPhoneMediaScanStatuses.Partial
                ? "Read-only scan stopped at a configured depth boundary."
                : "Read-only scan completed.",
            ImportSessionId: sessionId,
            BackendName: "FakeWPD",
            ScanStatus: scanStatus,
            IsFreshScan: true,
            ObjectsVisited: 8,
            FoldersVisited: 3,
            TerminationReason: terminationReason,
            DepthLimitReached: terminationReason == IPhoneScanTerminationReasons.DepthLimit);
        var coordinator = new DesktopLibraryCoordinator(
            iphoneDeviceDetector: new FakeDeviceDetector(new IPhoneDetectionResult(DateTimeOffset.UtcNow, [device], [])),
            iphoneMediaScanner: new FakeMediaScanner(scanResult));
        return new ScanSetup(paths, sessionId, coordinator);
    }

    private static IPhoneMediaCandidate Candidate(
        string id,
        string filename,
        MediaType mediaType,
        IPhoneMediaPlanningStatus status,
        long size)
        => new(
            CandidateId: id,
            DeviceId: "privacy-safe-fake-device",
            DeviceDisplayName: "Test iPhone",
            OriginalFilename: filename,
            Extension: Path.GetExtension(filename).TrimStart('.'),
            MediaTypeGuess: mediaType,
            FastFingerprint: $"fingerprint-{id}",
            PlanningStatus: status,
            AccessStatus: IPhoneMediaAccessStatus.Readable,
            SourcePath: $"device://{id}",
            FileSize: size,
            ModifiedAtUtc: DateTimeOffset.UtcNow.AddDays(-1));

    private static async Task<string[]> SelectedIdsAsync(LibraryPaths paths, string sessionId)
        => (await new ImportSessionItemRepository(paths).ListSelectedEligibleBySessionIdAsync(sessionId))
            .Select(item => item.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "PearlPhotos.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Could not locate PearlPhotos.sln.");
    }

    private sealed record ScanSetup(LibraryPaths Paths, string SessionId, DesktopLibraryCoordinator Coordinator);

    private sealed class FakeDeviceDetector : IIPhoneDeviceDetector
    {
        private readonly IPhoneDetectionResult result;

        public FakeDeviceDetector(IPhoneDetectionResult result)
        {
            this.result = result;
        }

        public Task<IPhoneDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    private sealed class FakeMediaScanner : IIPhoneMediaScanner
    {
        private readonly IPhoneMediaScanResult result;

        public FakeMediaScanner(IPhoneMediaScanResult result)
        {
            this.result = result;
        }

        public Task<IPhoneMediaScanResult> ScanAsync(
            LibraryPaths libraryPaths,
            IPhoneDeviceView device,
            CancellationToken cancellationToken = default)
            => Task.FromResult(result);

        public Task<IPhoneMediaScanResult> ScanFirstAvailableAsync(
            LibraryPaths libraryPaths,
            CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }
}
