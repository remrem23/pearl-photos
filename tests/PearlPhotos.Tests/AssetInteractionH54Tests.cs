using ImageMagick;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

[Trait("Category", "Slow")]
public sealed class AssetInteractionH54Tests
{
    [Fact]
    public async Task Real_jpeg_exif_flows_from_file_through_job_database_catalog_and_panel()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = await CreateExifAssetAsync(paths, "real-exif");
            var job = new Job(
                "metadata-real-exif",
                JobTypes.ExtractMetadata,
                JobStatus.Pending,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                asset.Id);
            await new JobRepository(paths).AddAsync(job);

            var processed = await new JobRunner(paths, [new ExtractMetadataJobHandler(paths)]).RunPendingAsync();
            var details = await new LibraryCatalogService().GetAssetDetailsAsync(paths, asset.Id);
            var panel = AssetDetailsPanelViewModel.From(Assert.IsType<AssetDetailsView>(details), paths);

            Assert.Equal(1, processed);
            Assert.Equal("Pearl Camera Co", details!.CameraMake);
            Assert.Equal("Fixture One", details.CameraModel);
            Assert.Equal("Pearl 50mm", details.LensModel);
            Assert.Equal(640, details.Width);
            Assert.Equal(480, details.Height);
            Assert.Equal("125", details.Iso);
            Assert.Equal("1.8", details.Aperture);
            Assert.Equal("1/250 s", details.ShutterSpeed);
            Assert.Equal("50 mm", details.FocalLength);
            Assert.NotNull(details.TakenAtUtc);
            Assert.InRange(details.GpsLat ?? 0d, 51.049d, 51.051d);
            Assert.InRange(details.GpsLon ?? 0d, 13.739d, 13.741d);
            Assert.Contains(panel.PrimaryMetadataRows, row => row.Label == "Camera" && row.Value.Contains("Fixture One"));
            Assert.Contains(panel.PrimaryMetadataRows, row => row.Label == "Resolution" && row.Value == "640 × 480");
            Assert.DoesNotContain(panel.PrimaryMetadataRows, row => row.Value.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Metadata_refresh_requeues_real_extraction_and_updates_selected_panel()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = await CreateExifAssetAsync(paths, "refresh-exif");
            await new JobRepository(paths).AddAsync(new Job(
                "metadata-refresh-exif",
                JobTypes.ExtractMetadata,
                JobStatus.Failed,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                asset.Id,
                AttemptCount: 1,
                LastError: "ExifToolNotFound"));
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(paths.Root);
            await viewModel.SelectAssetAsync(Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items)));

            await viewModel.RefreshSelectedMetadataAsync();

            Assert.Contains(viewModel.AssetDetails.PrimaryMetadataRows, row => row.Label == "Camera");
            Assert.Contains("metadata refreshed", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(JobStatus.Completed, (await new JobRepository(paths).GetByIdAsync("metadata-refresh-exif"))!.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Built_in_reader_extracts_dimensions_without_embedded_camera_exif()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var relativePath = "Originals/2026/06/no-camera.png";
            var absolutePath = Path.Combine(paths.Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
            using (var image = new MagickImage(MagickColors.White, 321, 123))
            {
                image.Write(absolutePath, MagickFormat.Png);
            }

            var asset = new Asset(
                "no-camera-exif",
                MediaType.Photo,
                relativePath,
                "no-camera.png",
                "no-camera.png",
                ".png",
                new FileInfo(absolutePath).Length,
                DateTimeOffset.UtcNow);

            var result = await new MagickMetadataExtractor().ExtractAsync(paths, asset);

            Assert.True(result.Success);
            Assert.Equal(321, result.Metadata!.Width);
            Assert.Equal(123, result.Metadata.Height);
            Assert.Null(result.Metadata.CameraMake);
            Assert.Null(result.Metadata.CameraModel);
            Assert.Equal(MetadataSources.Magick, result.Metadata.MetadataSource);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Focus_is_separate_from_ctrl_shift_and_marquee_selection()
    {
        var paths = await CreateCatalogAsync(4);
        try
        {
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(paths.Root);
            var assets = viewModel.TimelineGroups.SelectMany(group => group.Items).ToArray();

            await viewModel.HandleAssetClickAsync(assets[0], controlPressed: false, shiftPressed: false);
            Assert.Same(assets[0], viewModel.SelectedAsset);
            Assert.True(assets[0].IsSelected);
            Assert.False(assets[0].IsMultiSelected);
            Assert.False(viewModel.IsAssetSelectionMode);

            await viewModel.HandleAssetClickAsync(assets[1], controlPressed: true, shiftPressed: false);
            Assert.True(assets[1].IsMultiSelected);
            Assert.Equal(1, viewModel.SelectedAssetCount);

            await viewModel.HandleAssetClickAsync(assets[3], controlPressed: false, shiftPressed: true);
            Assert.Equal(3, viewModel.SelectedAssetCount);
            Assert.All(assets.Skip(1), asset => Assert.True(asset.IsMultiSelected));

            viewModel.ApplyMarqueeSelection([assets[0], assets[2]], additive: false);
            Assert.Equal(2, viewModel.SelectedAssetCount);
            Assert.True(assets[0].IsMultiSelected);
            Assert.True(assets[2].IsMultiSelected);

            viewModel.ClearAssetSelection();
            Assert.False(viewModel.IsAssetSelectionMode);
            Assert.All(assets, asset => Assert.False(asset.IsMultiSelected));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Scroll_date_overlay_uses_visible_asset_dates_and_tolerates_edges()
    {
        var paths = await CreateCatalogAsync(3);
        try
        {
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(paths.Root);

            // The year scrubber's bubble (T25): the month of the first and the last item, from the catalog's date runs.
            var timeline = viewModel.PhotoYearTimeline;
            Assert.False(timeline.IsEmpty);
            Assert.NotEmpty(PhotoYearTimeline.FormatPeriod(timeline.PeriodAt(viewModel.GetCatalogIndexForPageScroll(0d))));
            Assert.NotEmpty(PhotoYearTimeline.FormatPeriod(timeline.PeriodAt(viewModel.GetCatalogIndexForPageScroll(1d))));
            Assert.Equal(3, timeline.TotalCount);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Context_commands_target_the_right_clicked_local_asset()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = await CreateExifAssetAsync(paths, "context-target");
            var actions = new RecordingAssetFileActionService();
            var viewModel = new LibraryShellViewModel(assetFileActionService: actions);
            await viewModel.OpenLibraryAsync(paths.Root);
            var tile = Assert.Single(viewModel.TimelineGroups.SelectMany(group => group.Items));

            viewModel.PrepareContextAsset(tile);
            viewModel.ShowContextAssetInFolderCommand.Execute(null);
            viewModel.CopyContextAssetPathCommand.Execute(null);
            viewModel.CopyContextAssetFileCommand.Execute(null);

            var expected = AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset);
            Assert.Equal(expected, actions.RevealedPath);
            Assert.Equal(expected, actions.CopiedPath);
            Assert.Equal(expected, actions.CopiedFile);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Folder_preview_shows_real_media_samples_and_cancel_prevents_import()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var source = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(source);
        await File.WriteAllBytesAsync(Path.Combine(source, "preview.jpg"), [1, 2, 3]);
        await File.WriteAllTextAsync(Path.Combine(source, "notes.txt"), "not media");
        try
        {
            var preview = await new FolderImportPreviewService().PreviewAsync(source);
            Assert.Equal(1, preview.ImportableCount);
            Assert.Equal(1, preview.UnsupportedCount);
            Assert.Equal("preview.jpg", Assert.Single(preview.SampleItems).Filename);

            var viewModel = new LibraryShellViewModel(
                confirmationService: new RejectingConfirmationService());
            await viewModel.OpenLibraryAsync(paths.Root);
            viewModel.ImportSourcePath = source;
            await viewModel.ScanImportFolderPreviewAsync();
            Assert.True(viewModel.CanImportFolder);
            Assert.Single(viewModel.FolderImportSamples);

            await viewModel.ImportFolderAsync();

            Assert.Empty(await new AssetRepository(paths).ListAsync());
            Assert.Contains("cancelled", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
            TestLibraryFactory.DeleteTempLibrary(source);
        }
    }

    [Fact]
    public void Xaml_exposes_context_menu_multiselect_date_overlay_and_preview()
    {
        var root = FindRepositoryRoot();
        var xaml = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));

        Assert.Contains("AssetContextMenu_Opened", xaml);
        Assert.Contains("Header=\"Show in Explorer\"", xaml);
        Assert.Contains("Header=\"Copy file\"", xaml);
        // Multi-selected tiles and rows show their mat, ring and filled check from a trigger (T31).
        Assert.Contains("<DataTrigger Binding=\"{Binding IsMultiSelected}\" Value=\"True\">", xaml);
        Assert.Contains("MarqueeSelectionBorder", xaml);
        Assert.Contains("<desktop:PearlYearScrubber x:Name=\"YearScrubber\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding FolderImportSamples}\"", xaml);
        // T32a: the two ways are choice cards; the bar's one primary button says what will happen ("Add 1 329 items").
        Assert.Contains("Text=\"Add to library\"", xaml);
        Assert.Contains("Text=\"Copy into Pearl library\"", xaml);
    }

    private static async Task<Asset> CreateExifAssetAsync(LibraryPaths paths, string id)
    {
        var relativePath = $"Originals/2026/06/{id}.jpg";
        var absolutePath = Path.Combine(paths.Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        using (var image = new MagickImage(MagickColors.LightBlue, 640, 480))
        {
            var profile = new ExifProfile();
            profile.SetValue(ExifTag.Make, "Pearl Camera Co");
            profile.SetValue(ExifTag.Model, "Fixture One");
            profile.SetValue(ExifTag.LensModel, "Pearl 50mm");
            profile.SetValue(ExifTag.DateTimeOriginal, "2026:04:12 09:30:15");
            profile.SetValue(ExifTag.OffsetTimeOriginal, "+02:00");
            profile.SetValue(ExifTag.ISOSpeedRatings, new ushort[] { 125 });
            profile.SetValue(ExifTag.FNumber, new Rational(18, 10));
            profile.SetValue(ExifTag.ExposureTime, new Rational(1, 250));
            profile.SetValue(ExifTag.FocalLength, new Rational(50, 1));
            profile.SetValue(ExifTag.GPSLatitudeRef, "N");
            profile.SetValue(ExifTag.GPSLatitude, new[] { new Rational(51, 1), new Rational(3, 1), new Rational(0, 1) });
            profile.SetValue(ExifTag.GPSLongitudeRef, "E");
            profile.SetValue(ExifTag.GPSLongitude, new[] { new Rational(13, 1), new Rational(44, 1), new Rational(24, 1) });
            image.SetProfile(profile);
            image.Write(absolutePath, MagickFormat.Jpeg);
        }

        var asset = new Asset(
            id,
            MediaType.Photo,
            relativePath,
            $"{id}.jpg",
            $"{id}.jpg",
            ".jpg",
            new FileInfo(absolutePath).Length,
            DateTimeOffset.UtcNow);
        await new AssetRepository(paths).AddAsync(asset);
        return asset;
    }

    private static async Task<LibraryPaths> CreateCatalogAsync(int count)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        var repository = new AssetRepository(paths);
        for (var index = 0; index < count; index++)
        {
            var date = DateTimeOffset.UtcNow.AddMonths(-index);
            await repository.AddAsync(new Asset(
                $"selection-{index}",
                MediaType.Photo,
                $"Originals/2026/06/selection-{index}.jpg",
                $"selection-{index}.jpg",
                $"selection-{index}.jpg",
                ".jpg",
                100 + index,
                date,
                TakenAtUtc: date));
        }

        return paths;
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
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

    private sealed class RejectingConfirmationService : IUserConfirmationService
    {
        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null) => false;
    }

    private sealed class RecordingAssetFileActionService : IAssetFileActionService
    {
        public string? RevealedPath { get; private set; }

        public string? CopiedPath { get; private set; }

        public string? CopiedFile { get; private set; }

        public void OpenFile(string absoluteFilePath)
        {
        }

        public void RevealInExplorer(string absoluteFilePath)
            => RevealedPath = absoluteFilePath;

        public void CopyFileToClipboard(string absoluteFilePath)
            => CopiedFile = absoluteFilePath;

        public void CopyPathToClipboard(string absoluteFilePath)
            => CopiedPath = absoluteFilePath;

        public string ExportCopy(string absoluteFilePath, string destinationFolder, string preferredFilename)
            => Path.Combine(destinationFolder, preferredFilename);
    }
}
