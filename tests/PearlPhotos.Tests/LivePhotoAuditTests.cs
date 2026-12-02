using PearlPhotos.Import;
using System.Security.Cryptography;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// The read-only Live Photo audit (--live-photo-audit) must not mix missing files, images named .MOV and regular
/// iPhone videos into "read errors" and "orphan Live Photo motion", as it did on the user's library.
/// </summary>
public sealed class LivePhotoAuditTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task Audit_separates_missing_files_images_named_mov_and_regular_iphone_videos()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            // A photo with an Apple identifier whose .MOV is a byte copy of the photo, not a movie.
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_0927.JPG"), LivePhotoFixtures.NewIdentifier());
            File.Copy(Path.Combine(root, "IMG_0927.JPG"), Path.Combine(root, "IMG_0927.MOV"));
            // A photo with an Apple identifier and no movie at all.
            LivePhotoFixtures.CreateStill(Path.Combine(root, "IMG_1032.JPG"), LivePhotoFixtures.NewIdentifier());
            // A regular iPhone video: live-photo-info key, no still-image-time marker, no identifier.
            LivePhotoFixtures.CreateRegularIPhoneVideo(Path.Combine(root, "IMG_1133.MOV"));
            // A photo that disappears from disk after indexing.
            LivePhotoFixtures.CreateStill(Path.Combine(root, "Gone.JPG"), null);
        });
        // T106: the folder walk pairs a photo and a .MOV of the same name at once; the Live Photo pass (which runs after
        // the details) confirms or splits that, as in a library in use.
        await new LivePhotoLinker().LinkAsync(fixture.Paths);
        File.Delete(Path.Combine(fixture.SourceRoot, "Gone.JPG"));
        var report = Path.Combine(fixture.Paths.Root, "audit.md");
        var databaseBefore = Hash(fixture.Paths.DatabaseFile);
        var assetsBefore = await new AssetRepository(fixture.Paths).CountAsync();

        var exitCode = await PearlPhotos.App.Program.Main(["--live-photo-audit", fixture.Paths.Root, "--report", report]);

        Assert.Equal(0, exitCode);
        var text = await File.ReadAllTextAsync(report);
        Assert.Contains("| - orphan Live Photo motion (still-image-time or content identifier, no still in the catalog) | 0 |", text);
        Assert.Contains("| - regular video (no Live Photo markers) | 1 |", text);
        Assert.Contains("| - not a movie: an image file named .MOV | 1 |", text);
        Assert.Contains("- read errors of files on disk: not a movie (a JPEG image) 1", text);
        Assert.Contains("- not on disk (not a read error): 1 (synthetic test rows 0, library folder unavailable 0, other missing files 1)", text);
        Assert.Contains("| No .MOV with the photo's name in its folder (the movie was not kept with the photo) | 1 |", text);
        Assert.Contains("| The .MOV with the photo's name is an image, not a movie | 1 |", text);
        Assert.Contains("| **Movies hidden as a Live Photo movie although they carry no Live Photo markers** | **0** (must be 0) |", text);
        Assert.Contains("| **Orphan Live Photo stills (identifier, no movie) shown with a LIVE badge** | **0** (must be 0) |", text);

        // Read-only: the catalog is untouched.
        Assert.Equal(databaseBefore, Hash(fixture.Paths.DatabaseFile));
        Assert.Equal(assetsBefore, await new AssetRepository(fixture.Paths).CountAsync());
    }

    private static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
