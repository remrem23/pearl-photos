namespace PearlPhotos.Desktop;

/// <summary>Which day header sticks to the top of the grid, and how far the next day's header pushes it up.</summary>
/// <param name="HeaderRow">Index of the date row of the day at the top of the view; -1: none (the page header is on screen, or the day's own header is still fully visible).</param>
/// <param name="Push">How far the sticky header is pushed up by the next day's header coming from below (0 or negative, px).</param>
public readonly record struct StickyHeaderState(int HeaderRow, double Push)
{
    public static StickyHeaderState None { get; } = new(-1, 0);

    public bool IsVisible => HeaderRow >= 0;
}

/// <summary>
/// The photo grid's rows as pixels (T37): where each row starts, and the mapping between a pixel offset and a catalog
/// position. Built once when the rows or their heights change (never per scroll tick); every query is a binary search.
/// <para>A catalog position is fractional: inside a row of tiles it runs linearly over the row's span (the row plus the
/// day header just above it, for the first row of a day), so every pixel of the grid has its own position and back —
/// the year scrubber can place the grid at any pixel, not only at row tops.</para>
/// </summary>
public sealed class PhotoGridGeometry
{
    private readonly double[] tops;
    private readonly int[] starts;
    private readonly int[] counts;
    private readonly bool[] isHeader;
    private readonly int[] headerRows;
    private readonly int[] tileRows;

    private PhotoGridGeometry(double[] tops, int[] starts, int[] counts, bool[] isHeader)
    {
        this.tops = tops;
        this.starts = starts;
        this.counts = counts;
        this.isHeader = isHeader;
        var headers = new List<int>();
        var tilesOnly = new List<int>();
        for (var row = 0; row < isHeader.Length; row++)
        {
            (isHeader[row] ? headers : tilesOnly).Add(row);
        }

        headerRows = [.. headers];
        tileRows = [.. tilesOnly];
    }

    public static PhotoGridGeometry Empty { get; } = new([0d], [], [], []);

    /// <summary>The grid's rows: date headers (no tiles) and rows of tiles (or list rows, one tile each).</summary>
    public static PhotoGridGeometry Build(IReadOnlyList<PhotoGridRow> rows, double rowHeight, double headerHeight)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var kinds = new bool[rows.Count];
        var starts = new int[rows.Count];
        var counts = new int[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            kinds[index] = rows[index] is PhotoGridDateRow;
            starts[index] = rows[index].StartIndex;
            counts[index] = rows[index] switch
            {
                PhotoGridTileRow tileRow => tileRow.Tiles.Count,
                PhotoGridListRow => 1,
                _ => 0
            };
        }

        return Build(kinds, starts, counts, rowHeight, headerHeight);
    }

    /// <summary>From plain arrays (tests): per row whether it is a date header, its first catalog index and tile count.</summary>
    public static PhotoGridGeometry Build(bool[] isHeader, int[] starts, int[] counts, double rowHeight, double headerHeight)
    {
        rowHeight = Math.Max(1, rowHeight);
        headerHeight = Math.Max(1, headerHeight);
        var tops = new double[isHeader.Length + 1];
        var y = 0d;
        for (var index = 0; index < isHeader.Length; index++)
        {
            tops[index] = y;
            y += isHeader[index] ? headerHeight : rowHeight;
        }

        tops[^1] = y;
        return new PhotoGridGeometry(tops, starts, counts, isHeader);
    }

    public int RowCount => isHeader.Length;

    public double Height => tops[^1];

    /// <summary>Top of each row and, last, the bottom of the grid (panel coordinates).</summary>
    public IReadOnlyList<double> Tops => tops;

    internal double[] TopsArray => tops;

    public double TopOf(int row) => tops[Math.Clamp(row, 0, tops.Length - 1)];

    public double HeightOf(int row) => row < 0 || row >= RowCount ? 0 : tops[row + 1] - tops[row];

    public bool IsHeader(int row) => row >= 0 && row < RowCount && isHeader[row];

    /// <summary>The row that contains <paramref name="y"/> (clamped to the first and last row).</summary>
    public int RowAt(double y)
    {
        int low = 0, high = RowCount - 1;
        if (high < 0)
        {
            return 0;
        }

        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (tops[middle] <= y)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    /// <summary>The catalog position (fractional) at pixel <paramref name="y"/> of the grid.</summary>
    public double PositionAt(double y)
    {
        if (tileRows.Length == 0)
        {
            return 0;
        }

        var row = RowAt(Math.Clamp(y, 0, Height));
        // A header belongs to the span of the day's first row of tiles, just below it.
        var tileRow = isHeader[row] ? NextTileRow(row) : row;
        if (tileRow < 0)
        {
            var last = tileRows[^1];
            return starts[last] + counts[last];
        }

        var (spanTop, spanBottom) = Span(tileRow);
        var fraction = spanBottom <= spanTop ? 0 : Math.Clamp((y - spanTop) / (spanBottom - spanTop), 0, 1);
        return starts[tileRow] + (fraction * counts[tileRow]);
    }

    /// <summary>The pixel of the grid where catalog position <paramref name="position"/> is (the inverse of <see cref="PositionAt"/>).</summary>
    public double OffsetOfPosition(double position)
    {
        if (tileRows.Length == 0)
        {
            return 0;
        }

        // The last row of tiles that starts at or before the position.
        int low = 0, high = tileRows.Length - 1;
        if (position < starts[tileRows[0]])
        {
            return Span(tileRows[0]).Top;
        }

        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (starts[tileRows[middle]] <= position)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        var row = tileRows[low];
        var (spanTop, spanBottom) = Span(row);
        var fraction = counts[row] <= 0 ? 0 : Math.Clamp((position - starts[row]) / counts[row], 0, 1);
        return spanTop + (fraction * (spanBottom - spanTop));
    }

    /// <summary>
    /// The day header to show at the top when the grid's pixel <paramref name="y"/> is at the top of the view: the day
    /// whose rows are there, once its own header has started to leave the top. The next day's header, coming within
    /// <paramref name="stickyHeight"/> of the top, pushes it up (<see cref="StickyHeaderState.Push"/>).
    /// </summary>
    public StickyHeaderState StickyAt(double y, double stickyHeight)
    {
        if (headerRows.Length == 0 || y <= tops[headerRows[0]])
        {
            return StickyHeaderState.None;
        }

        // The last header that starts above y.
        int low = 0, high = headerRows.Length - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (tops[headerRows[middle]] < y)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        var header = headerRows[low];
        var push = 0d;
        if (low + 1 < headerRows.Length)
        {
            var next = tops[headerRows[low + 1]] - y;
            if (next < stickyHeight)
            {
                push = next - stickyHeight;
            }
        }

        return new StickyHeaderState(header, push);
    }

    /// <summary>The span of a row of tiles: its day header (when it is the day's first row) and the row itself.</summary>
    private (double Top, double Bottom) Span(int tileRow)
    {
        var top = tops[tileRow];
        if (tileRow > 0 && isHeader[tileRow - 1] && starts[tileRow - 1] == starts[tileRow])
        {
            top = tops[tileRow - 1];
        }

        return (top, tops[tileRow + 1]);
    }

    private int NextTileRow(int row)
    {
        for (var next = row + 1; next < RowCount; next++)
        {
            if (!isHeader[next])
            {
                return next;
            }
        }

        return -1;
    }
}
