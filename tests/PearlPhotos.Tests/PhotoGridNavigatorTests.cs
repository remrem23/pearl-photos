using PearlPhotos.Core;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// Keyboard movement over the grid's rows: day headers in between, short last rows of a day, list mode, and the edges of
/// the loaded window.
/// </summary>
public sealed class PhotoGridNavigatorTests
{
    // Day 1: a..g in rows of 3 (a b c / d e f / g); day 2: h..k (h i j / k).
    private static readonly string[][] Days = [["a", "b", "c", "d", "e", "f", "g"], ["h", "i", "j", "k"]];

    [Theory]
    [InlineData("b", PhotoGridMove.Right, "c")]
    [InlineData("c", PhotoGridMove.Right, "d")]   // wraps to the next row
    [InlineData("g", PhotoGridMove.Right, "h")]   // across the day header
    [InlineData("h", PhotoGridMove.Left, "g")]
    [InlineData("d", PhotoGridMove.Left, "c")]
    [InlineData("b", PhotoGridMove.Down, "e")]
    [InlineData("e", PhotoGridMove.Down, "g")]    // shorter row: nearest photo
    [InlineData("g", PhotoGridMove.Down, "h")]    // across the day header
    [InlineData("h", PhotoGridMove.Up, "g")]
    [InlineData("i", PhotoGridMove.Up, "g")]      // the row above has one photo
    [InlineData("k", PhotoGridMove.Up, "h")]
    public void Arrows_follow_the_rows_as_shown(string from, PhotoGridMove move, string expected)
    {
        var rows = BuildRows(columns: 3);

        var result = PhotoGridNavigator.Move(rows, from, move);

        Assert.Equal(expected, result.Target?.AssetId);
        Assert.False(result.ReachedEdge);
    }

    [Fact]
    public void Up_and_down_keep_the_starting_column_across_short_rows()
    {
        var rows = BuildRows(columns: 3);

        var down = PhotoGridNavigator.Move(rows, "f", PhotoGridMove.Down);          // f (column 2) -> g (only photo)
        Assert.Equal("g", down.Target?.AssetId);
        Assert.Equal(2, down.PreferredColumn);
        var again = PhotoGridNavigator.Move(rows, "g", PhotoGridMove.Down, down.PreferredColumn);
        Assert.Equal("j", again.Target?.AssetId);                                     // back in column 2

        var sideways = PhotoGridNavigator.Move(rows, "j", PhotoGridMove.Left, again.PreferredColumn);
        Assert.Equal(1, sideways.PreferredColumn);                                    // a horizontal move resets it
    }

    [Fact]
    public void Edges_of_the_loaded_rows_are_reported_not_wrapped()
    {
        var rows = BuildRows(columns: 3);

        Assert.Null(PhotoGridNavigator.Move(rows, "a", PhotoGridMove.Left).Target);
        Assert.True(PhotoGridNavigator.Move(rows, "a", PhotoGridMove.Left).ReachedEdge);
        Assert.Null(PhotoGridNavigator.Move(rows, "k", PhotoGridMove.Right).Target);
        Assert.Null(PhotoGridNavigator.Move(rows, "b", PhotoGridMove.Up).Target);
        Assert.True(PhotoGridNavigator.Move(rows, "k", PhotoGridMove.Down).ReachedEdge);
        Assert.Equal("k", PhotoGridNavigator.Move(rows, "j", PhotoGridMove.Down).Target?.AssetId);
    }

    [Fact]
    public void Page_moves_jump_whole_rows_and_stop_at_the_last_loaded_row()
    {
        var rows = BuildRows(columns: 3);

        var pageDown = PhotoGridNavigator.Move(rows, "b", PhotoGridMove.PageDown, rowsPerPage: 2);
        Assert.Equal("g", pageDown.Target?.AssetId);                                   // two rows down: g's row
        Assert.False(pageDown.ReachedEdge);

        var clamped = PhotoGridNavigator.Move(rows, "b", PhotoGridMove.PageDown, rowsPerPage: 10);
        Assert.Equal("k", clamped.Target?.AssetId);                                    // last row, column 1 -> k
        Assert.True(clamped.ReachedEdge);

        Assert.Equal("a", PhotoGridNavigator.Move(rows, "k", PhotoGridMove.PageUp, rowsPerPage: 10).Target?.AssetId);
    }

    [Fact]
    public void List_mode_moves_one_photo_per_row()
    {
        var rows = BuildRows(columns: 3, listMode: true);

        Assert.Equal("c", PhotoGridNavigator.Move(rows, "b", PhotoGridMove.Down).Target?.AssetId);
        Assert.Equal("h", PhotoGridNavigator.Move(rows, "g", PhotoGridMove.Down).Target?.AssetId);
        Assert.Equal("a", PhotoGridNavigator.Move(rows, "b", PhotoGridMove.Left).Target?.AssetId);
    }

    [Fact]
    public void An_unknown_photo_moves_nowhere()
    {
        var result = PhotoGridNavigator.Move(BuildRows(columns: 3), "missing", PhotoGridMove.Right);

        Assert.Null(result.Target);
        Assert.False(result.ReachedEdge);
    }

    internal static List<PhotoGridRow> BuildRows(int columns, bool listMode = false)
    {
        var paths = LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "pearl-navigator-tests"));
        var groups = Days.Select((ids, day) => new LibraryTimelineGroupViewModel(
            new LibraryTimelineGroup($"2024-05-0{2 - day}", 2024, 5, 2 - day, $"2024-05-0{2 - day}", ids.Select(id => View(id, day)).ToList()),
            paths)).ToList();
        return PhotoGridRowBuilder.Build(groups, columns, listMode, header: null, footer: null, previous: []);
    }

    private static LibraryAssetView View(string id, int day)
    {
        var date = new DateTimeOffset(2024, 5, 2 - day, 12, 0, 0, TimeSpan.Zero);
        return new LibraryAssetView(
            id, MediaType.Photo, $"{id}.jpg", $"{id}.jpg", $"Originals/{id}.jpg", null, 1024, date, date, 100, 100, null,
            null, null, null, null, null, null, null, null, null, false, false, false, null,
            ThumbnailStatus.Pending, null, ThumbnailStatus.Pending, null, date);
    }
}
