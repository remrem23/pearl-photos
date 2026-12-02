using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// Junctions, symbolic links and mount points in library folders are not followed, so a file is indexed once; files an
/// older build indexed through a link hand their favorites and albums to the same file under its real path.
/// </summary>
public sealed class LinkedFolderTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task Linked_folders_are_not_followed_so_files_are_indexed_once()
    {
        var outside = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            DuplicateTestFiles.Write(outside, "elsewhere.jpg", DuplicateTestFiles.Content(700, 9));
            await using var fixture = await IndexedRootFixture.CreateAsync(root =>
            {
                DuplicateTestFiles.Write(root, "Real/a.jpg", DuplicateTestFiles.Shared);
                TestLinks.Junction(Path.Combine(root, "Link to Real"), Path.Combine(root, "Real"));
                TestLinks.Junction(Path.Combine(root, "Link outside"), outside);
            });

            var catalog = await fixture.ListCatalogAsync();

            Assert.Equal(["Real/a.jpg"], catalog.Select(asset => asset.RelativePathWithinFolder).ToArray());
            Assert.Equal(1, fixture.LastResult.Added);
            Assert.True(File.Exists(Path.Combine(fixture.SourceRoot, "Link to Real", "a.jpg")));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(outside);
        }
    }

    [Trait("Category", "Slow")]
    [Fact]
    public async Task Files_indexed_earlier_through_a_link_hand_their_favorites_and_albums_to_the_real_file()
    {
        // As an older build left it: "Alias" was followed, so a.jpg is in the catalog twice (here: a second name for the
        // file, standing in for the folder that is now a junction).
        await using var fixture = await IndexedRootFixture.CreateAsync(root => DuplicateTestFiles.Write(root, "Real/a.jpg", DuplicateTestFiles.Shared));
        var aliasFolder = Path.Combine(fixture.SourceRoot, "Alias");
        Directory.CreateDirectory(aliasFolder);
        TestLinks.HardLink(Path.Combine(aliasFolder, "a.jpg"), Path.Combine(fixture.SourceRoot, "Real", "a.jpg"));
        await fixture.ReconcileAsync();
        var realId = (await fixture.ListCatalogAsync()).Single(asset => asset.RelativePathWithinFolder == "Real/a.jpg").AssetId;
        var aliasId = (await fixture.ListCatalogAsync()).Single(asset => asset.RelativePathWithinFolder == "Alias/a.jpg").AssetId;
        await new AssetRepository(fixture.Paths).SetFavoriteAsync(aliasId, isFavorite: true);
        var album = await new AlbumRepository(fixture.Paths).CreateAsync("Trip");
        await new AlbumRepository(fixture.Paths).AddAssetAsync(album.AlbumId, aliasId);

        // Now "Alias" is a junction to "Real" (the second name goes; the real file stays).
        File.Delete(Path.Combine(aliasFolder, "a.jpg"));
        Directory.Delete(aliasFolder);
        TestLinks.Junction(aliasFolder, Path.Combine(fixture.SourceRoot, "Real"));
        var before = LibraryRootIndexingTests.SnapshotFiles(Path.Combine(fixture.SourceRoot, "Real"));

        var result = await fixture.ReconcileAsync();

        Assert.Equal(0, result.Added);
        var real = (await new AssetRepository(fixture.Paths).GetByIdAsync(realId))!;
        Assert.True(real.IsFavorite);
        Assert.Equal(1, await ScalarAsync(fixture.Paths, $"SELECT COUNT(*) FROM album_assets WHERE album_id = '{album.AlbumId}' AND asset_id = '{realId}';"));
        Assert.Equal("Missing", await DuplicateActionTests.SourceStateAsync(fixture.Paths, aliasId));
        Assert.Equal(["Real/a.jpg"], (await fixture.ListCatalogAsync()).Select(asset => asset.RelativePathWithinFolder).ToArray());
        Assert.Equal(before, LibraryRootIndexingTests.SnapshotFiles(Path.Combine(fixture.SourceRoot, "Real")));
    }

    private static async Task<int> ScalarAsync(LibraryPaths paths, string sql)
    {
        await using var connection = new SqliteConnectionFactory().CreateConnection(paths);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }
}

/// <summary>Links in temporary test folders: hard links (a second name for one file) and junctions (a linked folder).</summary>
internal static class TestLinks
{
    public static void HardLink(string link, string existing)
    {
        if (!CreateHardLinkW(link, existing, IntPtr.Zero))
        {
            throw new IOException($"Could not create a hard link ({Marshal.GetLastWin32Error()}).");
        }
    }

    public static void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        process.WaitForExit();
        if (process.ExitCode != 0 || !Directory.Exists(link))
        {
            throw new IOException($"Could not create a junction: {process.StandardError.ReadToEnd()}");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}
