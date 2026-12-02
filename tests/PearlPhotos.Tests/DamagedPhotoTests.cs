using System.Text.Json;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Media;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T130: a photo that is cut short or empty says so ("File is damaged (N KB)"), not a vague "preview failed"; and the
/// diagnostic report lists every file whose preview or details failed, by extension, size, first 16 bytes and reason.
/// </summary>
public sealed class DamagedPhotoTests
{
    [Fact]
    public void A_cut_short_or_empty_photo_is_damaged_and_a_whole_one_is_not()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(folder);
            var whole = Path.Combine(folder, "whole.jpg");
            TestImageFactory.CreateJpeg(whole);
            var jpeg = File.ReadAllBytes(whole);
            var heic = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Heic", "synthetic-irot-exif6.heic"));
            var cases = new (string Name, byte[] Bytes, bool Damaged)[]
            {
                ("whole.jpg", jpeg, false),
                ("cut.jpg", jpeg[..(jpeg.Length * 2 / 3)], true),
                ("whole.heic", heic, false),
                ("cut.heic", heic[..(heic.Length / 2)], true),
                ("empty.jpg", [], true),
            };

            var renderer = new ThumbnailRenderer();
            foreach (var (name, bytes, damaged) in cases)
            {
                var path = Path.Combine(folder, name);
                File.WriteAllBytes(path, bytes);
                Assert.Equal(damaged, FileIntegrity.LooksCutShort(path));
                Assert.Equal(damaged, FileIntegrity.LooksCutShort(bytes));
                if (!damaged)
                {
                    continue;
                }

                var result = renderer.Render(new ThumbnailRenderRequest(path, MediaType.Photo, Path.GetExtension(name), ThumbnailSize.Small, Path.Combine(folder, name + ".thumb.jpg")));
                Assert.Equal(ThumbnailRenderStatus.Failed, result.Status);
                Assert.Equal(ThumbnailErrorCategories.Damaged, result.ErrorCategory);
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void A_damaged_tile_names_the_file_size()
    {
        Assert.Contains("13", LibraryAssetTileViewModel.DamagedText(12_345), StringComparison.Ordinal);
        Assert.Contains("0", LibraryAssetTileViewModel.DamagedText(0), StringComparison.Ordinal);
        Assert.NotEqual(LibraryShellViewModel.PreviewFailureReason(ThumbnailErrorCategories.Damaged, 2048), LibraryShellViewModel.PreviewFailureReason(ThumbnailErrorCategories.DecodeFailed, 2048));
    }

    [Fact]
    public async Task The_diagnostic_report_lists_files_whose_preview_or_details_failed()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_0001.JPG"));
            TestImageFactory.CreateJpeg(Path.Combine(root, "IMG_0002.JPG"));
            LivePhotoFixtures.CreateMotion(Path.Combine(root, "IMG_0003_01.HEIC"), LivePhotoFixtures.NewIdentifier());
        });
        var failedId = await fixture.AssetIdAsync("IMG_0002.JPG");
        var movieId = await fixture.AssetIdAsync("IMG_0003_01.HEIC");
        await ExecuteAsync(fixture.Paths, "UPDATE thumbnail_status SET small_status = 'Failed', small_error = 'Damaged' WHERE asset_id = $id;", failedId);
        await ExecuteAsync(fixture.Paths, "UPDATE assets SET media_type = 'Photo' WHERE id = $id; UPDATE thumbnail_status SET small_status = 'Failed', small_error = 'DecodeFailed' WHERE asset_id = $id;", movieId);

        var report = await new DiagnosticService().ExportReportAsync(fixture.Paths, new DiagnosticExportOptions());

        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report));
        var files = json.RootElement.GetProperty("PreviewFailures").GetProperty("Files").EnumerateArray().ToDictionary(file => file.GetProperty("AssetId").GetString()!);
        Assert.Equal(2, files.Count);
        Assert.StartsWith("FFD8FF", files[failedId].GetProperty("FirstBytes").GetString(), StringComparison.Ordinal);
        Assert.Equal("Damaged", files[failedId].GetProperty("PreviewReason").GetString());
        Assert.Equal(".JPG", files[failedId].GetProperty("Extension").GetString(), ignoreCase: true);
        Assert.True(files[failedId].GetProperty("SizeBytes").GetInt64() > 0);
        // A movie under a photo name shows itself by its first bytes: "....ftypqt  ".
        Assert.Equal("66747970717420", files[movieId].GetProperty("FirstBytes").GetString()![8..22]);
        // No names or paths of the person's files.
        Assert.DoesNotContain("IMG_000", await File.ReadAllTextAsync(report), StringComparison.Ordinal);
    }

    private static async Task ExecuteAsync(LibraryPaths paths, string sql, string id)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync();
    }
}
