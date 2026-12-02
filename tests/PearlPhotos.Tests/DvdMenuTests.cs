using PearlPhotos.Import;

namespace PearlPhotos.Tests;

/// <summary>T92: a DVD's menus stay out of the catalog until a DVD is shown as one video (T100); its other VOBs are videos.</summary>
public sealed class DvdMenuTests
{
    [Trait("Category", "Slow")]
    [Fact]
    public async Task Dvd_menus_beside_their_ifo_are_left_out_and_the_title_parts_are_videos()
    {
        await using var fixture = await IndexedRootFixture.CreateAsync(root =>
        {
            var disc = Directory.CreateDirectory(Path.Combine(root, "Tape 1", "VIDEO_TS")).FullName;
            foreach (var name in new[] { "VIDEO_TS.IFO", "VIDEO_TS.BUP", "VIDEO_TS.VOB", "VTS_01_0.IFO", "VTS_01_0.BUP", "VTS_01_0.VOB", "vts_02_0.ifo", "vts_02_0.vob", "VTS_01_1.VOB", "VTS_01_2.VOB" })
            {
                File.WriteAllBytes(Path.Combine(disc, name), [0, 0, 1, 0xBA, 1, 2, 3, 4]);
            }

            // Without the disc's IFO beside it a "menu" name is only a name: the file is kept, as any other VOB.
            var loose = Directory.CreateDirectory(Path.Combine(root, "Loose")).FullName;
            File.WriteAllBytes(Path.Combine(loose, "VTS_03_0.VOB"), [0, 0, 1, 0xBA, 5, 6, 7, 8]);
        });

        var names = (await fixture.ListCatalogAsync()).Select(asset => asset.OriginalFilename).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();

        Assert.Equal(["VTS_01_1.VOB", "VTS_01_2.VOB", "VTS_03_0.VOB"], names);
    }

    [Theory]
    [InlineData("VIDEO_TS.VOB", "VIDEO_TS.IFO", true)]
    [InlineData("VTS_07_0.VOB", "VTS_07_0.BUP", true)]
    [InlineData("VTS_07_1.VOB", "VTS_07_0.IFO", false)]
    [InlineData("VIDEO_TS.VOB", null, false)]
    [InlineData("holiday.vob", "holiday.ifo", false)]
    public void A_menu_is_known_by_its_name_and_its_ifo_beside_it(string file, string? sibling, bool menu)
    {
        var folder = Directory.CreateTempSubdirectory("pearl-dvd-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, file), [1]);
            if (sibling is not null)
            {
                File.WriteAllBytes(Path.Combine(folder, sibling), [1]);
            }

            Assert.Equal(menu, DvdMenuFiles.IsMenu(Path.Combine(folder, file)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
