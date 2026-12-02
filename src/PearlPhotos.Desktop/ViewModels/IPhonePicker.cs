using System.Globalization;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>The picker's "Show" filter (T68): every item, the new ones, those already in the library, those it can't copy.</summary>
public enum IPhonePickerFilter
{
    All,
    New,
    InLibrary,
    CantCopy
}

/// <summary>The picker's kind filter: photos and videos, photos only (a Live Photo is a photo), videos only.</summary>
public enum IPhonePickerKind
{
    PhotosAndVideos,
    Photos,
    Videos
}

/// <summary>The box by a day or a month: nothing of it ticked, part of it ("−"), all of it (a check mark).</summary>
public enum IPhonePickerCheck
{
    None,
    Some,
    All
}

/// <summary>
/// A month or a day of the picker as it is shown (its filters applied): the items in it, and its counts, kept as items
/// are ticked (never counted again from all the items). Month and day rows of the grid are these groups.
/// </summary>
public sealed class IPhonePickerGroup : ObservableObject
{
    private readonly IPhonePickerModel model;
    private readonly IPhonePickerGroup? month;
    private bool isAtTop;

    internal IPhonePickerGroup(IPhonePickerModel model, string key, string label, IPhonePickerGroup? month, int year = 0, int monthNumber = 0)
    {
        this.model = model;
        this.month = month;
        Key = key;
        Label = label;
        Year = year;
        MonthNumber = monthNumber;
    }

    public string Key { get; }

    /// <summary>"October 2026", "No date"; a day: "Today", "Yesterday", "Sunday, 26 October".</summary>
    public string Label { get; }

    public bool IsMonth => month is null;

    /// <summary>The month the group is in (a month: itself); the sticky header shows it.</summary>
    public IPhonePickerGroup Month => month ?? this;

    public int Year { get; }

    /// <summary>1–12; 0 for "No date".</summary>
    public int MonthNumber { get; }

    /// <summary>The month is at the top of the grid (pinned there): the month list on the right lights it.</summary>
    public bool IsAtTop
    {
        get => isAtTop;
        set => SetProperty(ref isAtTop, value);
    }

    /// <summary>"Oct" in the month list on the right.</summary>
    public string ShortLabel => MonthNumber == 0 ? Label : PearlText.Date(new DateTime(Year, MonthNumber, 1), "MMM");

    internal List<IPhoneMediaCandidateRowViewModel> Items { get; } = [];

    // Items that can be ticked: new ones (and those Pearl couldn't place), and those already in the library; how many
    // of each are ticked; everything ticked in the group; how many are in the library.
    internal int NewTickable { get; set; }

    internal int LibraryTickable { get; set; }

    internal int NewSelected { get; set; }

    internal int LibrarySelected { get; set; }

    internal int Selected { get; set; }

    internal int InLibrary { get; set; }

    public int Count => Items.Count;

    public int SelectedCount => Selected;

    private int Tickable => NewTickable + (model.CopyDuplicates ? LibraryTickable : 0);

    private int TickedOfTickable => NewSelected + (model.CopyDuplicates ? LibrarySelected : 0);

    /// <summary>What the box shows: what the box would tick, ticked none, some or all.</summary>
    public IPhonePickerCheck Check
    {
        get
        {
            var tickable = Tickable;
            var ticked = TickedOfTickable;
            return tickable == 0 || ticked == 0 ? IPhonePickerCheck.None : ticked >= tickable ? IPhonePickerCheck.All : IPhonePickerCheck.Some;
        }
    }

    /// <summary>A day of items that can't be copied (or, duplicates not copied, only already imported ones) has no box to tick.</summary>
    public bool CanCheck => Tickable > 0;

    /// <summary>"84 items · 12 selected"; a day also says how many are in the library: "12 items · 3 in library".</summary>
    public string Summary
    {
        get
        {
            var text = PhotoGridDateRow.FormatCount(Count);
            if (!IsMonth && InLibrary > 0)
            {
                text += " · " + PearlText.Format(Strings.IPhone_GroupInLibrary, InLibrary);
            }

            return Selected > 0 ? $"{text} · {PearlText.Format(Strings.IPhone_GroupSelected, Selected)}" : text;
        }
    }

    /// <summary>The box's name for a screen reader: "Select all of October 2026".</summary>
    public string CheckName => PearlText.Format(Check == IPhonePickerCheck.All ? Strings.IPhone_GroupClear : Strings.IPhone_GroupSelectAll, Label);

    internal void Raise()
    {
        OnPropertyChanged(nameof(Check));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(CheckName));
    }
}

/// <summary>A row of tiles in a day (as many as fit the grid's width), all of one size.</summary>
public sealed class IPhonePickerTileRow(IReadOnlyList<IPhoneMediaCandidateRowViewModel> tiles, IPhonePickerGroup day, double tileSize, double gap)
{
    public IReadOnlyList<IPhoneMediaCandidateRowViewModel> Tiles { get; } = tiles;

    public IPhonePickerGroup Day { get; } = day;

    public IPhonePickerGroup Month => Day.Month;

    public double TileSize { get; } = tileSize;

    /// <summary>The room under the row, and between its tiles.</summary>
    public double Gap { get; } = gap;

    public double Height => TileSize + Gap;
}

/// <summary>A year in the month list on the right, with its months (newest first).</summary>
public sealed record IPhonePickerYear(int Year, IReadOnlyList<IPhonePickerGroup> Months)
{
    public string Label => Year.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The iPhone picker (T68): the scan's items by month and day, newest first, the ones without a date last ("No date");
/// the filters; what is ticked, and the boxes of days and months. A tick changes only the counts of its own day and
/// month and the totals, so a month of thousands is ticked without counting the other items again. Nothing is ticked
/// after a scan: the person chooses. A Live Photo is one tile; its photo and motion are ticked together.
/// <para>The grid is a flat list of rows (month, day, rows of tiles) that the view virtualizes, like the library's grid.</para>
/// </summary>
public sealed class IPhonePickerModel
{
    private readonly Dictionary<DateOnly, int> selectedByDay = [];
    private List<IPhoneMediaCandidateRowViewModel> all = [];
    private List<IPhoneMediaCandidateRowViewModel> shown = [];
    private List<IPhonePickerGroup> months = [];
    private List<object> rows = [];
    private DateTime today = DateTime.Today;
    private int columns = 6;
    private double tileSize = 132;
    private double gap = 6;

    public IPhonePickerFilter Filter { get; private set; } = IPhonePickerFilter.All;

    public IPhonePickerKind Kind { get; private set; } = IPhonePickerKind.PhotosAndVideos;

    /// <summary>T167: only these items are shown (the Live Photo videos without their photo); null: the filters decide.</summary>
    public IReadOnlySet<string>? OnlyCandidates { get; private set; }

    /// <summary>Duplicates are copied again: the boxes of days and months tick items already in the library too.</summary>
    public bool CopyDuplicates { get; private set; }

    /// <summary>All the items, in the picker's order.</summary>
    public IReadOnlyList<IPhoneMediaCandidateRowViewModel> Items => all;

    /// <summary>The items the filters show, in order (Shift ranges and the keyboard go through these).</summary>
    public IReadOnlyList<IPhoneMediaCandidateRowViewModel> Shown => shown;

    /// <summary>The months shown, newest first ("No date" last).</summary>
    public IReadOnlyList<IPhonePickerGroup> Months => months;

    /// <summary>The month list on the right: the years and their months (without "No date").</summary>
    public IReadOnlyList<IPhonePickerYear> Years { get; private set; } = [];

    /// <summary>The grid: month, day and tile rows.</summary>
    public IReadOnlyList<object> Rows => rows;

    public int Columns => columns;

    public double TileSize => tileSize;

    public int FoundCount { get; private set; }

    public int NewCount { get; private set; }

    public int InLibraryCount { get; private set; }

    public int CantCopyCount { get; private set; }

    /// <summary>True when every item that can't be copied is only in iCloud: the filter says "Only in iCloud".</summary>
    public bool CantCopyIsICloud { get; private set; } = true;

    public int SelectedCount { get; private set; }

    /// <summary>The bytes of what is ticked (a Live Photo's photo and motion).</summary>
    public long SelectedBytes { get; private set; }

    /// <summary>Ticked items already in the library (copied again when duplicates are copied).</summary>
    public int SelectedInLibrary { get; private set; }

    /// <summary>The days the ticked items are from (items without a date are not from a day).</summary>
    public int SelectedDays => selectedByDay.Count;

    /// <summary>Where a Shift-click or Shift+arrow starts: the last item clicked or ticked with Space.</summary>
    public IPhoneMediaCandidateRowViewModel? Anchor { get; set; }

    /// <summary>The keyboard's item (its ring shows while the grid has the keyboard).</summary>
    public IPhoneMediaCandidateRowViewModel? Current { get; private set; }

    /// <summary>Totals or filters changed (the page's words and the boxes follow).</summary>
    public event Action? Changed;

    /// <summary>The rows were made again (another filter, width or tile size).</summary>
    public event Action? RowsChanged;

    internal static IPhonePickerFilter FilterOf(IPhoneMediaCandidateRowViewModel item) => item.Category switch
    {
        IPhoneCandidateCategory.InLibrary => IPhonePickerFilter.InLibrary,
        IPhoneCandidateCategory.CantImport => IPhonePickerFilter.CantCopy,
        _ => IPhonePickerFilter.New
    };

    /// <summary>The items (one tile each) after a scan or an import: grouped again; their ticks are what they are.</summary>
    public void Load(IEnumerable<IPhoneMediaCandidateRowViewModel> items, DateTime? todayDate = null)
    {
        today = (todayDate ?? DateTime.Today).Date;
        foreach (var previous in all)
        {
            previous.PickerDay = null;
            previous.ShownIndex = -1;
        }

        all = items
            .OrderBy(item => item.LocalTakenAt is null ? 1 : 0)
            .ThenByDescending(item => item.LocalTakenAt)
            .ThenBy(item => item.OriginalFilename, StringComparer.OrdinalIgnoreCase)
            .ToList();
        FoundCount = all.Count;
        NewCount = all.Count(item => FilterOf(item) == IPhonePickerFilter.New);
        InLibraryCount = all.Count(item => FilterOf(item) == IPhonePickerFilter.InLibrary);
        CantCopyCount = FoundCount - NewCount - InLibraryCount;
        CantCopyIsICloud = all.Where(item => FilterOf(item) == IPhonePickerFilter.CantCopy).All(item => item.IsICloudOnly);
        Recount();
        if (Current is not null && !all.Contains(Current))
        {
            SetCurrent(null);
        }

        Rebuild();
    }

    public void SetFilter(IPhonePickerFilter filter, IPhonePickerKind kind)
    {
        if (filter == Filter && kind == Kind && OnlyCandidates is null)
        {
            return;
        }

        OnlyCandidates = null;
        Filter = filter;
        Kind = kind;
        Rebuild();
    }

    /// <summary>The grid's width in tiles and the tiles' size: the rows are cut again (nothing is grouped again).</summary>
    public void SetLayout(int columnCount, double size, double tileGap)
    {
        columnCount = Math.Max(1, columnCount);
        if (columnCount == columns && Math.Abs(size - tileSize) < 0.01 && Math.Abs(tileGap - gap) < 0.01)
        {
            return;
        }

        columns = columnCount;
        tileSize = size;
        gap = tileGap;
        CutRows();
    }

    /// <summary>T167: shows only these items, all of them (the filters go back to all).</summary>
    public void ShowOnly(IReadOnlySet<string> candidateIds)
    {
        OnlyCandidates = candidateIds;
        Filter = IPhonePickerFilter.All;
        Kind = IPhonePickerKind.PhotosAndVideos;
        Rebuild();
    }

    public bool IsShown(IPhoneMediaCandidateRowViewModel item)
        => (OnlyCandidates is null || OnlyCandidates.Contains(item.CandidateId))
           && (Filter == IPhonePickerFilter.All || FilterOf(item) == Filter)
           && Kind switch
           {
               IPhonePickerKind.Photos => !item.ShowsVideoPlaceholder,
               IPhonePickerKind.Videos => item.ShowsVideoPlaceholder,
               _ => true
           };

    /// <summary>A day's or a month's box ticks this item (never one that can't be copied; one in the library only when duplicates are copied).</summary>
    public bool IsTickable(IPhoneMediaCandidateRowViewModel item)
        => item.IsSelectionEnabled && (CopyDuplicates || FilterOf(item) != IPhonePickerFilter.InLibrary);

    /// <summary>A click on a tile: ticks it, or clears it; with Shift, everything shown between the anchor and it the same way.</summary>
    public IReadOnlyList<IPhoneMediaCandidateRowViewModel> Click(IPhoneMediaCandidateRowViewModel item, bool shift)
    {
        if (!item.IsSelectionEnabled)
        {
            return [];
        }

        var on = !item.IsSelected;
        var changed = new List<IPhoneMediaCandidateRowViewModel>();
        if (shift && Anchor is { } anchor && anchor.ShownIndex >= 0 && item.ShownIndex >= 0)
        {
            var (from, to) = anchor.ShownIndex <= item.ShownIndex ? (anchor.ShownIndex, item.ShownIndex) : (item.ShownIndex, anchor.ShownIndex);
            for (var index = from; index <= to; index++)
            {
                Set(shown[index], on, changed);
            }
        }
        else
        {
            Set(item, on, changed);
        }

        Anchor = item;
        SetCurrent(item);
        return Finish(changed);
    }

    /// <summary>Shift+arrow: everything shown from the anchor to the item is ticked.</summary>
    public IReadOnlyList<IPhoneMediaCandidateRowViewModel> ExtendTo(IPhoneMediaCandidateRowViewModel item)
    {
        var anchor = Anchor is { ShownIndex: >= 0 } known ? known : Current is { ShownIndex: >= 0 } current ? current : item;
        Anchor = anchor;
        var changed = new List<IPhoneMediaCandidateRowViewModel>();
        var (from, to) = anchor.ShownIndex <= item.ShownIndex ? (anchor.ShownIndex, item.ShownIndex) : (item.ShownIndex, anchor.ShownIndex);
        for (var index = Math.Max(0, from); index <= to && index < shown.Count; index++)
        {
            Set(shown[index], true, changed);
        }

        SetCurrent(item);
        return Finish(changed);
    }

    /// <summary>The box of a day or a month: all of what it ticks, or (all ticked already) none of it.</summary>
    public IReadOnlyList<IPhoneMediaCandidateRowViewModel> ToggleGroup(IPhonePickerGroup group)
    {
        var on = group.Check != IPhonePickerCheck.All;
        var changed = new List<IPhoneMediaCandidateRowViewModel>();
        foreach (var item in group.Items)
        {
            if (IsTickable(item))
            {
                Set(item, on, changed);
            }
        }

        return Finish(changed);
    }

    /// <summary>
    /// Select all: every new item (duplicates not copied), or every item that can be copied, those already in the library
    /// too (duplicates copied again). Whatever the filters show.
    /// </summary>
    public IReadOnlyList<IPhoneMediaCandidateRowViewModel> SelectAll(bool copyDuplicates)
    {
        CopyDuplicates = copyDuplicates;
        var changed = new List<IPhoneMediaCandidateRowViewModel>();
        foreach (var item in all)
        {
            Set(item, IsTickable(item), changed);
        }

        RaiseGroups();
        return Finish(changed);
    }

    public IReadOnlyList<IPhoneMediaCandidateRowViewModel> Clear()
    {
        var changed = new List<IPhoneMediaCandidateRowViewModel>();
        foreach (var item in all)
        {
            Set(item, false, changed);
        }

        return Finish(changed);
    }

    /// <summary>Duplicates copied again, or not: back to "not copied", what is already in the library is cleared.</summary>
    public IReadOnlyList<IPhoneMediaCandidateRowViewModel> SetCopyDuplicates(bool copy)
    {
        CopyDuplicates = copy;
        var changed = new List<IPhoneMediaCandidateRowViewModel>();
        if (!copy)
        {
            foreach (var item in all)
            {
                if (item.IsSelected && FilterOf(item) == IPhonePickerFilter.InLibrary)
                {
                    Set(item, false, changed);
                }
            }
        }

        RaiseGroups();
        return Finish(changed);
    }

    /// <summary>The keyboard's item: shown with a ring (and the one before loses it).</summary>
    public void SetCurrent(IPhoneMediaCandidateRowViewModel? item)
    {
        if (ReferenceEquals(Current, item))
        {
            return;
        }

        if (Current is { } previous)
        {
            previous.IsCurrent = false;
        }

        Current = item;
        if (item is not null)
        {
            item.IsCurrent = true;
        }
    }

    /// <summary>The item an arrow key goes to from the current one (left, right: the one before, after; up, down: the tile above, below).</summary>
    public IPhoneMediaCandidateRowViewModel? Neighbour(IPhoneMediaCandidateRowViewModel? from, int dx, int dy)
    {
        if (shown.Count == 0)
        {
            return null;
        }

        if (from is null || from.ShownIndex < 0)
        {
            return shown[0];
        }

        if (dx != 0)
        {
            return shown[Math.Clamp(from.ShownIndex + dx, 0, shown.Count - 1)];
        }

        var rowIndex = from.RowIndex;
        do
        {
            rowIndex += dy;
        }
        while (rowIndex >= 0 && rowIndex < rows.Count && rows[rowIndex] is not IPhonePickerTileRow);

        if (rowIndex < 0 || rowIndex >= rows.Count || rows[rowIndex] is not IPhonePickerTileRow row)
        {
            return from;
        }

        return row.Tiles[Math.Min(from.Column, row.Tiles.Count - 1)];
    }

    /// <summary>The row a month starts at (its header), or -1.</summary>
    public int RowOf(IPhonePickerGroup group) => rows.IndexOf(group);

    /// <summary>The row a tile is in, or -1 when the filters don't show it.</summary>
    public int RowIndexOf(IPhoneMediaCandidateRowViewModel tile)
        => tile.ShownIndex >= 0 && tile.ShownIndex < shown.Count && ReferenceEquals(shown[tile.ShownIndex], tile) ? tile.RowIndex : -1;

    private void Set(IPhoneMediaCandidateRowViewModel item, bool on, List<IPhoneMediaCandidateRowViewModel> changed)
    {
        if (item.IsSelected == on || (on && !item.IsSelectionEnabled))
        {
            return;
        }

        item.IsSelected = on;
        if (item.LivePartner is { IsSelectionEnabled: true } partner)
        {
            partner.IsSelected = on;
        }

        var sign = on ? 1 : -1;
        SelectedCount += sign;
        SelectedBytes += sign * BytesOf(item);
        var inLibrary = FilterOf(item) == IPhonePickerFilter.InLibrary;
        if (inLibrary)
        {
            SelectedInLibrary += sign;
        }

        if (item.LocalTakenAt is { } taken)
        {
            var day = DateOnly.FromDateTime(taken);
            var count = selectedByDay.GetValueOrDefault(day) + sign;
            if (count > 0)
            {
                selectedByDay[day] = count;
            }
            else
            {
                selectedByDay.Remove(day);
            }
        }

        foreach (var group in new[] { item.PickerDay, item.PickerDay?.Month })
        {
            if (group is null)
            {
                continue;
            }

            group.Selected += sign;
            if (inLibrary)
            {
                group.LibrarySelected += sign;
            }
            else
            {
                group.NewSelected += sign;
            }
        }

        changed.Add(item);
    }

    private IReadOnlyList<IPhoneMediaCandidateRowViewModel> Finish(List<IPhoneMediaCandidateRowViewModel> changed)
    {
        var raised = new HashSet<IPhonePickerGroup>(ReferenceEqualityComparer.Instance);
        foreach (var item in changed)
        {
            if (item.PickerDay is { } day)
            {
                if (raised.Add(day))
                {
                    day.Raise();
                }

                if (raised.Add(day.Month))
                {
                    day.Month.Raise();
                }
            }
        }

        Changed?.Invoke();
        return changed;
    }

    private void RaiseGroups()
    {
        foreach (var month in months)
        {
            month.Raise();
            foreach (var row in rows)
            {
                if (row is IPhonePickerGroup { IsMonth: false } day && ReferenceEquals(day.Month, month))
                {
                    day.Raise();
                }
            }
        }
    }

    private static long BytesOf(IPhoneMediaCandidateRowViewModel item)
        => (item.FileSizeBytes ?? 0) + (item.LivePartner is { IsSelectionEnabled: true } partner ? partner.FileSizeBytes ?? 0 : 0);

    /// <summary>The totals from the items' ticks (after a scan or an import, never on a tick).</summary>
    private void Recount()
    {
        selectedByDay.Clear();
        SelectedCount = 0;
        SelectedBytes = 0;
        SelectedInLibrary = 0;
        foreach (var item in all)
        {
            if (!item.IsSelected)
            {
                continue;
            }

            SelectedCount++;
            SelectedBytes += BytesOf(item);
            if (FilterOf(item) == IPhonePickerFilter.InLibrary)
            {
                SelectedInLibrary++;
            }

            if (item.LocalTakenAt is { } taken)
            {
                var day = DateOnly.FromDateTime(taken);
                selectedByDay[day] = selectedByDay.GetValueOrDefault(day) + 1;
            }
        }
    }

    /// <summary>The months and days of what the filters show, with their counts.</summary>
    private void Rebuild()
    {
        foreach (var item in all)
        {
            item.PickerDay = null;
            item.ShownIndex = -1;
        }

        shown = all.Where(IsShown).ToList();
        months = [];
        IPhonePickerGroup? month = null;
        IPhonePickerGroup? day = null;
        for (var index = 0; index < shown.Count; index++)
        {
            var item = shown[index];
            item.ShownIndex = index;
            var taken = item.LocalTakenAt;
            var monthKey = taken is { } m ? $"{m.Year:0000}-{m.Month:00}" : "none";
            if (month is null || month.Key != monthKey)
            {
                month = taken is { } first
                    ? new IPhonePickerGroup(this, monthKey, DesktopMetadataFormatter.FormatMonth(first.Year, first.Month), null, first.Year, first.Month)
                    : new IPhonePickerGroup(this, monthKey, Strings.IPhone_NoDate, null);
                months.Add(month);
                day = null;
            }

            var dayKey = taken is { } d ? $"{d:yyyy-MM-dd}" : "none";
            if (day is null || day.Key != dayKey)
            {
                day = new IPhonePickerGroup(this, dayKey, taken is { } date ? DayLabel(date.Date, today) : Strings.IPhone_NoDate, month);
            }

            AddTo(day, item);
            AddTo(month, item);
            item.PickerDay = day;
        }

        Years = months
            .Where(group => group.MonthNumber > 0)
            .GroupBy(group => group.Year)
            .Select(group => new IPhonePickerYear(group.Key, group.ToList()))
            .ToList();
        CutRows();
        Changed?.Invoke();

        static void AddTo(IPhonePickerGroup group, IPhoneMediaCandidateRowViewModel item)
        {
            group.Items.Add(item);
            var inLibrary = FilterOf(item) == IPhonePickerFilter.InLibrary;
            if (inLibrary)
            {
                group.InLibrary++;
            }

            if (item.IsSelectionEnabled)
            {
                if (inLibrary)
                {
                    group.LibraryTickable++;
                }
                else
                {
                    group.NewTickable++;
                }
            }

            if (item.IsSelected)
            {
                group.Selected++;
                if (inLibrary)
                {
                    group.LibrarySelected++;
                }
                else
                {
                    group.NewSelected++;
                }
            }
        }
    }

    /// <summary>The grid's rows: each month's header, then each of its days' header and rows of tiles.</summary>
    private void CutRows()
    {
        var list = new List<object>(shown.Count / Math.Max(1, columns) + months.Count * 4);
        IPhonePickerGroup? month = null;
        IPhonePickerGroup? day = null;
        var start = 0;
        for (var index = 0; index <= shown.Count; index++)
        {
            var item = index < shown.Count ? shown[index] : null;
            if (item is not null && ReferenceEquals(item.PickerDay, day))
            {
                continue;
            }

            if (day is not null)
            {
                for (var offset = start; offset < index; offset += columns)
                {
                    var count = Math.Min(columns, index - offset);
                    var tiles = shown.GetRange(offset, count);
                    for (var slot = 0; slot < count; slot++)
                    {
                        tiles[slot].RowIndex = list.Count;
                        tiles[slot].Column = slot;
                    }

                    list.Add(new IPhonePickerTileRow(tiles, day, tileSize, gap));
                }
            }

            if (item is null)
            {
                break;
            }

            day = item.PickerDay!;
            start = index;
            if (!ReferenceEquals(day.Month, month))
            {
                month = day.Month;
                list.Add(month);
            }

            list.Add(day);
        }

        rows = list;
        RowsChanged?.Invoke();
    }

    /// <summary>A day's header (D20): "Today", "Yesterday", "Sunday, 26 October", and the year when it isn't this year's.</summary>
    internal static string DayLabel(DateTime date, DateTime today)
    {
        if (date == today)
        {
            return Strings.IPhone_Today;
        }

        if (date == today.AddDays(-1))
        {
            return Strings.IPhone_Yesterday;
        }

        return PearlText.Date(date, date.Year == today.Year ? "dddd, d MMMM" : "dddd, d MMMM yyyy");
    }
}
