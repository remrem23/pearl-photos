using System.Collections.ObjectModel;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed class LibraryTimelineGroupViewModel : ObservableObject
{
    private readonly int groupYear;

    public LibraryTimelineGroupViewModel(LibraryTimelineGroup group, LibraryPaths paths)
        : this(group, group.Items.Select(asset => new LibraryAssetTileViewModel(asset, paths)))
    {
    }

    /// <summary>The day's group made of tiles that already exist (the grid merging its window in place, T95).</summary>
    public LibraryTimelineGroupViewModel(LibraryTimelineGroup group, IEnumerable<LibraryAssetTileViewModel> tiles)
    {
        groupYear = group.Year;
        DateKey = group.DateKey;
        IsHeaderless = group.IsHeaderless;
        DisplayLabel = FormatDisplayLabel(group);
        Items = new ObservableCollection<LibraryAssetTileViewModel>(tiles);
    }

    public string DateKey { get; }

    /// <summary>T190: Favorites and an open album: the photos in one grid, no header row above them.</summary>
    public bool IsHeaderless { get; }

    public int Year => groupYear;

    public string DisplayLabel { get; }

    public ObservableCollection<LibraryAssetTileViewModel> Items { get; }

    public int Count => Items.Count;

    public void AddItem(LibraryAssetTileViewModel item)
    {
        Items.Add(item);
        OnPropertyChanged(nameof(Count));
    }

    public void InsertItem(int index, LibraryAssetTileViewModel item)
    {
        Items.Insert(index, item);
        OnPropertyChanged(nameof(Count));
    }

    public void RemoveRange(int index, int count)
    {
        for (var removed = 0; removed < count && index < Items.Count; removed++)
        {
            Items.RemoveAt(index);
        }

        OnPropertyChanged(nameof(Count));
    }

    public void RemoveItem(LibraryAssetTileViewModel item)
    {
        if (Items.Remove(item))
        {
            OnPropertyChanged(nameof(Count));
        }
    }

    public void ReplaceItem(LibraryAssetTileViewModel oldItem, LibraryAssetTileViewModel newItem)
    {
        var index = Items.IndexOf(oldItem);
        if (index >= 0)
        {
            Items[index] = newItem;
        }
    }

    private static string FormatDisplayLabel(LibraryTimelineGroup group)
    {
        try
        {
            if (group.IsHeaderless)
            {
                return "";
            }

            // D20: "Today", "Yesterday", "24 October 2026" ("24 октября 2026" in Russian).
            var date = new DateTime(group.Year, group.Month, group.Day);
            var today = DateTime.Today;
            return date == today ? Strings.Gallery_Today
                : date == today.AddDays(-1) ? Strings.Gallery_Yesterday
                : PearlText.Date(date, "d MMMM yyyy");
        }
        catch (ArgumentOutOfRangeException)
        {
            return group.DisplayLabel;
        }
    }
}
