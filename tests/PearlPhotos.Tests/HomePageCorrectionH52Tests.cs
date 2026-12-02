using System.Diagnostics;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class HomePageCorrectionH52Tests
{
    [Fact]
    public async Task Library_display_modes_change_grid_geometry_and_list_state()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var viewModel = new LibraryShellViewModel();
            await viewModel.OpenLibraryAsync(root);

            Assert.True(viewModel.IsLargeGridDisplayMode);
            var largeWidth = viewModel.PhotoGridMinItemWidth;

            viewModel.SetLibraryDisplayModeCommand.Execute(LibraryDisplayModes.CompactGrid);
            Assert.True(viewModel.IsCompactGridDisplayMode);
            Assert.True(viewModel.PhotoGridMinItemWidth < largeWidth);

            viewModel.SetLibraryDisplayModeCommand.Execute(LibraryDisplayModes.List);
            Assert.True(viewModel.IsListDisplayMode);
            Assert.False(viewModel.IsGridDisplayMode);
            Assert.True(viewModel.PhotoGridAspectRatio < 0.2);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void Explorer_action_targets_the_selected_file_without_mutating_it()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "photo.jpg");
        File.WriteAllText(source, "local original");
        ProcessStartInfo? started = null;
        try
        {
            var service = new WindowsAssetFileActionService(info => started = info);

            service.RevealInExplorer(source);

            Assert.NotNull(started);
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), started!.FileName);
            Assert.Contains("/select", started.Arguments, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(Path.GetFullPath(source), started.Arguments, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("local original", SourceText.Read(source));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void Export_action_copies_and_uses_a_unique_destination_name()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var export = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(export);
        var source = Path.Combine(root, "photo.jpg");
        File.WriteAllText(source, "export bytes");
        try
        {
            var service = new WindowsAssetFileActionService(_ => { });

            var first = service.ExportCopy(source, export, "photo.jpg");
            var second = service.ExportCopy(source, export, "photo.jpg");

            Assert.Equal("export bytes", SourceText.Read(first));
            Assert.EndsWith("photo (2).jpg", second, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("export bytes", SourceText.Read(source));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
            TestLibraryFactory.DeleteTempLibrary(export);
        }
    }

    [Fact]
    public async Task Album_repository_creates_album_and_adds_asset_end_to_end()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var asset = new Asset(
                Id: "asset-h52",
                MediaType: MediaType.Photo,
                LibraryPath: "Originals/2026/06/photo.jpg",
                OriginalFilename: "photo.jpg",
                LibraryFilename: "photo.jpg",
                Extension: ".jpg",
                FileSize: 12,
                ImportedAtUtc: DateTimeOffset.UtcNow);
            await new AssetRepository(paths).AddAsync(asset);
            var repository = new AlbumRepository(paths);

            var album = await repository.CreateAsync("Summer");
            await repository.AddAssetAsync(album.AlbumId, asset.Id);
            await repository.AddAssetAsync(album.AlbumId, asset.Id);

            var stored = Assert.Single(await repository.ListAsync());
            Assert.Equal("Summer", stored.Name);
            Assert.Equal(1, stored.AssetCount);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public void Home_xaml_exposes_reference_toolbar_metadata_rows_and_live_actions()
    {
        var root = FindRepositoryRoot();
        var xaml = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));

        Assert.Contains("LibraryDisplayModes.LargeGrid", xaml);
        Assert.Contains("LibraryDisplayModes.CompactGrid", xaml);
        Assert.Contains("LibraryDisplayModes.List", xaml);
        Assert.Contains("ItemsSource=\"{Binding AssetDetails.PrimaryMetadataRows}\"", xaml);
        Assert.Contains("Command=\"{Binding OpenSelectedInExplorerCommand}\"", xaml);
        Assert.Contains("Command=\"{Binding ExportSelectedAssetCommand}\"", xaml);
        Assert.Contains("Command=\"{Binding AddSelectedToAlbumCommand}\"", xaml);
        // T150: as Pearl's language writes it ("1 500" in Russian).
        Assert.Contains("Text=\"{Binding AssetCount, Converter={StaticResource PearlNumber}}\"", xaml);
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
}
