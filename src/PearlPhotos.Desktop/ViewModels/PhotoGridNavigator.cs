namespace PearlPhotos.Desktop;

public enum PhotoGridMove
{
    Left,
    Right,
    Up,
    Down,
    PageUp,
    PageDown
}

/// <summary>Where a keyboard move lands, and the column to aim for on the next vertical move.</summary>
/// <param name="Target">The photo to move to, or null when the move would leave the loaded rows.</param>
/// <param name="PreferredColumn">The column a vertical move keeps aiming for across shorter rows.</param>
/// <param name="ReachedEdge">The move stopped at the first or last loaded row (more rows may exist beyond the window).</param>
public readonly record struct PhotoGridMoveResult(LibraryAssetTileViewModel? Target, int PreferredColumn, bool ReachedEdge);

/// <summary>
/// Keyboard movement over the photo grid's rows as they are shown: rows of tiles (or list rows) separated by day headers,
/// with the last row of a day often shorter. Left/Right follow the photo order across rows and days; Up/Down move to the
/// row above or below, to the nearest photo horizontally, keeping the column the user started from across shorter rows
/// (as file explorers do). Works on the loaded rows only: no queries, nothing to rebuild.
/// </summary>
public static class PhotoGridNavigator
{
    public static PhotoGridMoveResult Move(
        IReadOnlyList<PhotoGridRow> rows,
        string currentAssetId,
        PhotoGridMove move,
        int? preferredColumn = null,
        int rowsPerPage = 1)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var tileRows = new List<IReadOnlyList<LibraryAssetTileViewModel>>();
        int currentRow = -1, currentColumn = -1;
        foreach (var row in rows)
        {
            IReadOnlyList<LibraryAssetTileViewModel>? tiles = row switch
            {
                PhotoGridTileRow tileRow when tileRow.Tiles.Count > 0 => tileRow.Tiles,
                PhotoGridListRow listRow => [listRow.Tile],
                _ => null
            };
            if (tiles is null)
            {
                continue;
            }

            if (currentRow < 0)
            {
                for (var column = 0; column < tiles.Count; column++)
                {
                    if (string.Equals(tiles[column].AssetId, currentAssetId, StringComparison.Ordinal))
                    {
                        currentRow = tileRows.Count;
                        currentColumn = column;
                        break;
                    }
                }
            }

            tileRows.Add(tiles);
        }

        if (currentRow < 0)
        {
            return new PhotoGridMoveResult(null, preferredColumn ?? 0, ReachedEdge: false);
        }

        switch (move)
        {
            case PhotoGridMove.Left:
                if (currentColumn > 0)
                {
                    return Horizontal(tileRows[currentRow], currentColumn - 1);
                }

                return currentRow > 0
                    ? Horizontal(tileRows[currentRow - 1], tileRows[currentRow - 1].Count - 1)
                    : new PhotoGridMoveResult(null, currentColumn, ReachedEdge: true);

            case PhotoGridMove.Right:
                if (currentColumn < tileRows[currentRow].Count - 1)
                {
                    return Horizontal(tileRows[currentRow], currentColumn + 1);
                }

                return currentRow < tileRows.Count - 1
                    ? Horizontal(tileRows[currentRow + 1], 0)
                    : new PhotoGridMoveResult(null, currentColumn, ReachedEdge: true);

            default:
                var down = move is PhotoGridMove.Down or PhotoGridMove.PageDown;
                var steps = move is PhotoGridMove.PageUp or PhotoGridMove.PageDown ? Math.Max(1, rowsPerPage) : 1;
                var wanted = currentRow + (down ? steps : -steps);
                var targetRow = Math.Clamp(wanted, 0, tileRows.Count - 1);
                var column = preferredColumn ?? currentColumn;
                if (targetRow == currentRow)
                {
                    return new PhotoGridMoveResult(null, column, ReachedEdge: true);
                }

                var row = tileRows[targetRow];
                return new PhotoGridMoveResult(row[Math.Min(column, row.Count - 1)], column, ReachedEdge: targetRow != wanted);
        }

        static PhotoGridMoveResult Horizontal(IReadOnlyList<LibraryAssetTileViewModel> row, int column)
            => new(row[column], column, ReachedEdge: false);
    }
}
