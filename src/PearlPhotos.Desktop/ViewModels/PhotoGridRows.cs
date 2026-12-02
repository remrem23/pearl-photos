using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace PearlPhotos.Desktop;

/// <summary>
/// One item of the virtualized photo grid. The grid is a flat list of rows (page header, date headers, rows of
/// tiles, footer) shown by a recycling VirtualizingStackPanel, so only the rows on screen exist as WPF elements no
/// matter how many photos are loaded.
/// </summary>
public abstract class PhotoGridRow
{
    /// <summary>
    /// Catalog position of the first tile of this row (or of the next tile, for header rows). Absolute, not relative to
    /// the loaded window: when pages far away are dropped, the remaining rows keep their numbers and are kept as they are.
    /// </summary>
    public int StartIndex { get; init; }
}

/// <summary>Title, filters, selection bar and empty state above the grid (scrolls with the photos).</summary>
public sealed class PhotoGridHeaderRow(object shell) : PhotoGridRow
{
    public object Shell { get; } = shell;
}

/// <summary>Paging status below the grid.</summary>
public sealed class PhotoGridFooterRow(object shell) : PhotoGridRow
{
    public object Shell { get; } = shell;
}

public sealed class PhotoGridDateRow : PhotoGridRow, System.ComponentModel.INotifyPropertyChanged
{
    private int count;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public required string DateKey { get; init; }

    public required string Label { get; init; }

    /// <summary>Photos of this day in the loaded window; updated in place when a page adds more (the row is kept).</summary>
    public int Count
    {
        get => count;
        set
        {
            if (count != value)
            {
                count = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CountText)));
            }
        }
    }

    /// <summary>"1 item", "24 items" (the day header's count).</summary>
    public string CountText => FormatCount(count);

    public static string FormatCount(int count)
        => PearlPhotos.Core.Localization.PearlText.Plural(PearlPhotos.Core.Localization.Strings.Count_Items, count);

    public bool IsFirst { get; init; }
}

public sealed class PhotoGridTileRow : PhotoGridRow
{
    public required IReadOnlyList<LibraryAssetTileViewModel> Tiles { get; init; }

    public required string DateKey { get; init; }
}

/// <summary>List display mode: one photo per row.</summary>
public sealed class PhotoGridListRow : PhotoGridRow
{
    public required LibraryAssetTileViewModel Tile { get; init; }

    public required string DateKey { get; init; }
}

/// <summary>Builds the rows for the loaded groups and applies them to the bound collection with minimal changes.</summary>
public static class PhotoGridRowBuilder
{
    public static List<PhotoGridRow> Build(
        IEnumerable<LibraryTimelineGroupViewModel> groups,
        int columns,
        bool listMode,
        PhotoGridHeaderRow? header,
        PhotoGridFooterRow? footer,
        IReadOnlyList<PhotoGridRow> previous,
        int firstIndex = 0)
    {
        columns = Math.Max(1, columns);
        var reusableTiles = new Dictionary<string, PhotoGridTileRow>(StringComparer.Ordinal);
        var reusableLists = new Dictionary<LibraryAssetTileViewModel, PhotoGridListRow>(ReferenceEqualityComparer.Instance);
        var reusableDates = new Dictionary<string, PhotoGridDateRow>(StringComparer.Ordinal);
        foreach (var row in previous)
        {
            switch (row)
            {
                case PhotoGridTileRow tileRow when tileRow.Tiles.Count > 0:
                    reusableTiles[tileRow.Tiles[0].AssetId] = tileRow;
                    break;
                case PhotoGridListRow listRow:
                    reusableLists[listRow.Tile] = listRow;
                    break;
                case PhotoGridDateRow dateRow:
                    reusableDates[dateRow.DateKey] = dateRow;
                    break;
            }
        }

        var rows = new List<PhotoGridRow>();
        if (header is not null)
        {
            rows.Add(header);
        }

        var index = firstIndex;
        var first = true;
        foreach (var group in groups)
        {
            var items = group.Items;
            if (items.Count == 0)
            {
                continue;
            }

            // T190: Favorites and an open album have no header rows (one grid, in the chosen order).
            if (!group.IsHeaderless)
            {
                if (reusableDates.TryGetValue(group.DateKey, out var dateRow) && dateRow.StartIndex == index && dateRow.IsFirst == first)
                {
                    // Same day at the same place: keep the row (and its element), only the count changes.
                    dateRow.Count = items.Count;
                }
                else
                {
                    dateRow = new PhotoGridDateRow { DateKey = group.DateKey, Label = group.DisplayLabel, Count = items.Count, StartIndex = index, IsFirst = first };
                }

                rows.Add(dateRow);
            }

            first = false;

            if (listMode)
            {
                foreach (var tile in items)
                {
                    rows.Add(reusableLists.TryGetValue(tile, out var listRow) && listRow.StartIndex == index
                        ? listRow
                        : new PhotoGridListRow { Tile = tile, DateKey = group.DateKey, StartIndex = index });
                    index++;
                }

                continue;
            }

            for (var offset = 0; offset < items.Count; offset += columns)
            {
                var count = Math.Min(columns, items.Count - offset);
                if (reusableTiles.TryGetValue(items[offset].AssetId, out var existing)
                    && existing.StartIndex == index
                    && existing.Tiles.Count == count
                    && SameTiles(existing.Tiles, items, offset))
                {
                    rows.Add(existing);
                }
                else
                {
                    var tiles = new LibraryAssetTileViewModel[count];
                    for (var slot = 0; slot < count; slot++)
                    {
                        tiles[slot] = items[offset + slot];
                    }

                    rows.Add(new PhotoGridTileRow { Tiles = tiles, DateKey = group.DateKey, StartIndex = index });
                }

                index += count;
            }
        }

        if (footer is not null)
        {
            rows.Add(footer);
        }

        return rows;
    }

    /// <summary>
    /// Makes <paramref name="target"/> equal to <paramref name="rows"/> with the fewest changes: rows that are no longer
    /// shown are removed, new rows are inserted where they belong, and every kept row (the same object) stays, so its
    /// element stays too. Appending a page while dropping one at the far end touches only those rows. When almost
    /// nothing is kept (a new column count, another catalog), one Reset is cheaper than hundreds of single removals.
    /// </summary>
    public static void Apply(ObservableCollection<PhotoGridRow> target, IReadOnlyList<PhotoGridRow> rows)
    {
        var wanted = new HashSet<PhotoGridRow>(rows, ReferenceEqualityComparer.Instance);
        var kept = 0;
        foreach (var row in target)
        {
            if (wanted.Contains(row))
            {
                kept++;
            }
        }

        var removals = target.Count - kept;
        var insertions = rows.Count - kept;
        // Only mass removal justifies a Reset (a new column count replaces every row). Adding rows, even many,
        // is cheap: appending a page to a short list must not reset the grid.
        if (target is PhotoGridRowCollection bulk && removals > 128 && kept < removals)
        {
            bulk.ReplaceAll(rows);
            return;
        }

        for (var index = target.Count - 1; index >= 0; index--)
        {
            if (!wanted.Contains(target[index]))
            {
                target.RemoveAt(index);
            }
        }

        // What is left is in the new order (rows keep their order), so a single pass inserts the new rows.
        for (var index = 0; index < rows.Count; index++)
        {
            if (index >= target.Count)
            {
                target.Add(rows[index]);
            }
            else if (!ReferenceEquals(target[index], rows[index]))
            {
                target.Insert(index, rows[index]);
            }
        }

        if (target.Count != rows.Count && target is PhotoGridRowCollection fallback)
        {
            // Kept rows out of order (never expected): fall back to showing exactly the new rows.
            fallback.ReplaceAll(rows);
        }
    }

    /// <summary>Index of the row that shows the tile at <paramref name="tileIndex"/> (binary search on StartIndex).</summary>
    public static int FindRowForTile(IReadOnlyList<PhotoGridRow> rows, int tileIndex)
    {
        int low = 0, high = rows.Count - 1, found = 0;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (rows[middle].StartIndex <= tileIndex && rows[middle] is PhotoGridTileRow or PhotoGridListRow)
            {
                found = middle;
                low = middle + 1;
            }
            else if (rows[middle].StartIndex <= tileIndex)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        // Step back over header rows that share the start index so the date header stays visible above.
        while (found > 0 && rows[found - 1] is PhotoGridDateRow && rows[found - 1].StartIndex == rows[found].StartIndex)
        {
            found--;
        }

        return found;
    }

    private static bool SameTiles(IReadOnlyList<LibraryAssetTileViewModel> existing, IList<LibraryAssetTileViewModel> items, int offset)
    {
        for (var slot = 0; slot < existing.Count; slot++)
        {
            if (!ReferenceEquals(existing[slot], items[offset + slot]))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>An observable row list that can swap all rows with one Reset notification.</summary>
public sealed class PhotoGridRowCollection : ObservableCollection<PhotoGridRow>
{
    public void ReplaceAll(IReadOnlyList<PhotoGridRow> rows)
    {
        Items.Clear();
        foreach (var row in rows)
        {
            Items.Add(row);
        }

        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
