using System.Globalization;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// iPhone Import's picker (T68), the owner's mock: one line about the iPhone, then the scan's items by month and day,
/// newest first; filters, the tile size, Select all; a box by each day and month; at the bottom what is ticked, the
/// duplicate rule, where to save and Import. Nothing is ticked after a scan. The ticks are saved to the scan session
/// in batches, in order, and all of them are saved before the import reads them.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    public const double IPhoneTileSizeMin = 84;
    public const double IPhoneTileSizeMax = 220;
    public const double IPhoneTileGap = 6;
    public const string IPhoneTileSizeSetting = "IPhoneTileSize";

    private readonly Dictionary<string, bool> iphoneSelectionToSave = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim iphoneSelectionSaveGate = new(1, 1);
    private Task iphoneSelectionSave = Task.CompletedTask;
    private IPhonePickerModel? iphonePicker;
    private double iphoneTileSize = AppSettings.DefaultIPhoneTileSize;
    private double iphoneGridWidth;
    private RelayCommand? toggleIPhoneGroupCommand;
    private RelayCommand? selectAllIPhoneNewCommand;
    private RelayCommand? selectAllIPhoneWithDuplicatesCommand;
    private RelayCommand? toggleIPhoneDuplicatesCommand;
    private RelayCommand? setIPhoneFilterCommand;
    private RelayCommand? setIPhoneKindCommand;

    public IPhonePickerModel IPhonePicker
    {
        get
        {
            if (iphonePicker is null)
            {
                iphonePicker = new IPhonePickerModel();
                iphonePicker.Changed += RaiseIPhonePicker;
                iphonePicker.RowsChanged += () => OnPropertyChanged(nameof(IPhonePickerRows));
            }

            return iphonePicker;
        }
    }

    /// <summary>The grid: month, day and tile rows (the view virtualizes them).</summary>
    public IReadOnlyList<object> IPhonePickerRows => IPhonePicker.Rows;

    /// <summary>The month list on the right.</summary>
    public IReadOnlyList<IPhonePickerYear> IPhonePickerYears => IPhonePicker.Years;

    public bool HasNoIPhoneFilteredCandidates => IPhonePicker.Shown.Count == 0;

    /// <summary>The numbers, as the library counts items (T34): a Live Photo's photo and motion are one item.</summary>
    public int IPhoneFoundCount => IPhonePicker.FoundCount;

    public int IPhoneNewCount => IPhonePicker.NewCount;

    public int IPhoneInLibraryCount => IPhonePicker.InLibraryCount;

    public int IPhoneCantImportCount => IPhonePicker.CantCopyCount;

    // The filters' counts as Windows' regional settings write numbers (D20): "1 010".
    public string IPhoneFoundText => Number(IPhoneFoundCount);

    public string IPhoneNewText => Number(IPhoneNewCount);

    public string IPhoneInLibraryText => Number(IPhoneInLibraryCount);

    public string IPhoneCantCopyText => Number(IPhoneCantImportCount);

    /// <summary>"Only in iCloud" when that is why every item that can't be copied can't be; else "Can't copy".</summary>
    public string IPhoneCantCopyLabel => IPhonePicker.CantCopyIsICloud ? Strings.IPhone_OnlyInICloud_Label : Strings.IPhone_CantCopy;

    /// <summary>The device line's numbers in one phrase: "1 010 found · 842 new · 162 already in library · 6 only in iCloud".</summary>
    public string IPhoneCountsLine
    {
        get
        {
            var text = PearlText.Format(Strings.IPhone_CountsLine, Number(IPhoneFoundCount), Number(IPhoneNewCount), Number(IPhoneInLibraryCount));
            // "6 only in iCloud", "6 can't copy": the chip's words, in the sentence.
            var cantCopy = PearlText.Format(IPhonePicker.CantCopyIsICloud ? Strings.IPhone_CountsOnlyInICloud : Strings.IPhone_CountsCantCopy, Number(IPhoneCantImportCount));
            return IPhoneCantImportCount > 0 ? $"{text} · {cantCopy}" : text;
        }
    }

    public IPhonePickerFilter IPhoneFilter => IPhonePicker.Filter;

    public IPhonePickerKind IPhoneKind => IPhonePicker.Kind;

    public bool IsIPhoneShowAll => IPhoneFilter == IPhonePickerFilter.All;

    public bool IsIPhoneShowNew => IPhoneFilter == IPhonePickerFilter.New;

    public bool IsIPhoneShowInLibrary => IPhoneFilter == IPhonePickerFilter.InLibrary;

    public bool IsIPhoneShowCantCopy => IPhoneFilter == IPhonePickerFilter.CantCopy;

    public bool IsIPhoneKindAll => IPhoneKind == IPhonePickerKind.PhotosAndVideos;

    public bool IsIPhoneKindPhotos => IPhoneKind == IPhonePickerKind.Photos;

    public bool IsIPhoneKindVideos => IPhoneKind == IPhonePickerKind.Videos;

    /// <summary>The filter chips (All, New, Already in library, Only in iCloud): the parameter is an <see cref="IPhonePickerFilter"/>.</summary>
    public ICommand SetIPhoneFilterCommand
        => setIPhoneFilterCommand ??= new RelayCommand(parameter =>
        {
            if (Enum.TryParse<IPhonePickerFilter>(parameter?.ToString(), out var filter))
            {
                SetIPhoneFilter(filter, IPhoneKind);
            }
        });

    /// <summary>Photos and videos, Photos, Videos: the parameter is an <see cref="IPhonePickerKind"/>.</summary>
    public ICommand SetIPhoneKindCommand
        => setIPhoneKindCommand ??= new RelayCommand(parameter =>
        {
            if (Enum.TryParse<IPhonePickerKind>(parameter?.ToString(), out var kind))
            {
                SetIPhoneFilter(IPhoneFilter, kind);
            }
        });

    public void SetIPhoneFilter(IPhonePickerFilter filter, IPhonePickerKind kind) => IPhonePicker.SetFilter(filter, kind);

    /// <summary>The tiles' size (the slider; kept in the app's settings when the slider is let go).</summary>
    public double IPhoneTileSize
    {
        get => iphoneTileSize;
        set
        {
            if (SetProperty(ref iphoneTileSize, Math.Clamp(value, IPhoneTileSizeMin, IPhoneTileSizeMax)))
            {
                LayOutIPhoneGrid();
            }
        }
    }

    /// <summary>The view: the slider was let go; the size is kept for next time.</summary>
    public void SaveIPhoneTileSize()
    {
        var size = IPhoneTileSize;
        if (Math.Abs(size - appSettings.IPhoneTileSize) >= 0.5)
        {
            SaveUserSetting(IPhoneTileSizeSetting, settings => settings with { IPhoneTileSize = size });
        }
    }

    /// <summary>The view tells the grid's width; the rows hold as many tiles as fit, stretched to fill it.</summary>
    public void SetIPhoneGridWidth(double width)
    {
        iphoneGridWidth = width;
        LayOutIPhoneGrid();
    }

    private void LayOutIPhoneGrid()
    {
        if (iphoneGridWidth <= 0)
        {
            return;
        }

        // Each tile has the gap at its right (the view's tile margin): the row is columns × (size + gap) wide.
        var columns = Math.Max(2, (int)Math.Floor(iphoneGridWidth / (IPhoneTileSize + IPhoneTileGap)));
        var size = Math.Floor(iphoneGridWidth / columns - IPhoneTileGap);
        IPhonePicker.SetLayout(columns, size, IPhoneTileGap);
    }

    // The two ways of Select all, each with what it would tick.
    public string IPhoneSelectNewHint
        => PearlText.Plural(Strings.IPhone_SelectNewHint, IPhoneNewCount);

    public string IPhoneSelectAllHint
    {
        get
        {
            var count = IPhoneNewCount + IPhoneInLibraryCount;
            return IPhoneInLibraryCount > 0
                ? PearlText.Plural(Strings.IPhone_SelectAllHintWithLibrary, count, IPhoneInLibraryCount)
                : PearlText.Plural(Strings.IPhone_SelectAllHint, count);
        }
    }

    /// <summary>"Select all — don't copy duplicates": the new items; what is already in the library stays out.</summary>
    public ICommand SelectAllIPhoneNewCommand
        => selectAllIPhoneNewCommand ??= new RelayCommand(_ => SelectAllIPhone(copyDuplicates: false), () => CanPickIPhone);

    /// <summary>"Select all — copy duplicates too": everything that can be copied.</summary>
    public ICommand SelectAllIPhoneWithDuplicatesCommand
        => selectAllIPhoneWithDuplicatesCommand ??= new RelayCommand(_ => SelectAllIPhone(copyDuplicates: true), () => CanPickIPhone);

    /// <summary>The box by a day or a month (its parameter).</summary>
    public ICommand ToggleIPhoneGroupCommand
        => toggleIPhoneGroupCommand ??= new RelayCommand(parameter =>
        {
            if (parameter is IPhonePickerGroup group && CanPickIPhone)
            {
                SaveIPhoneTicks(IPhonePicker.ToggleGroup(group));
            }
        }, () => CanPickIPhone);

    /// <summary>"Duplicates: not copied" / "Duplicates: copied again".</summary>
    public ICommand ToggleIPhoneDuplicatesCommand
        => toggleIPhoneDuplicatesCommand ??= new RelayCommand(_ => SetIPhoneCopyDuplicates(!IsIPhoneCopyingDuplicates), () => CanPickIPhone);

    public bool IsIPhoneCopyingDuplicates => !SkipExactDuplicatesForImport;

    public string IPhoneDuplicatesText => IsIPhoneCopyingDuplicates ? Strings.IPhone_DuplicatesCopied : Strings.IPhone_DuplicatesNotCopied;

    public string IPhoneDuplicatesToolTip => IsIPhoneCopyingDuplicates
        ? Strings.IPhone_DuplicatesCopiedToolTip
        : Strings.IPhone_DuplicatesNotCopiedToolTip;

    /// <summary>The bottom's first line: "312 selected · 1,8 GB", or "Nothing selected".</summary>
    public string IPhonePickerTotalText
        => IsIPhoneCheckUnfinished
            ? IPhoneSelectedCount == 0
                ? IPhoneImportBlockReason ?? ""
                : PearlText.Format(Strings.IPhone_SelectedWithSize, IPhoneSelectedCount, IPhoneImportBlockReason)
            : IPhoneSelectedCount == 0
            ? Strings.IPhone_NothingSelected
            : IPhoneSelectedSizeDisplay.Length > 0
                ? PearlText.Format(Strings.IPhone_SelectedWithSize, IPhoneSelectedCount, IPhoneSelectedSizeDisplay)
                : PearlText.Format(Strings.IPhone_Selected, IPhoneSelectedCount);

    /// <summary>
    /// The bottom's second line: "From 9 days" (and the items in the library that are copied again), what still keeps
    /// Import from starting, or the hint when nothing is ticked.
    /// </summary>
    public string IPhonePickerDetailText
    {
        get
        {
            if (IsIPhoneCheckUnfinished)
            {
                return IPhoneSelectedCount == 0 ? Strings.IPhone_CanLookThrough : Strings.IPhone_TicksStay;
            }

            if (IPhoneSelectedCount == 0)
            {
                return Strings.IPhone_TickHint;
            }

            if (IPhoneImportBlockReason is { } reason)
            {
                return reason;
            }

            var days = IPhonePicker.SelectedDays;
            var text = days == 0 ? Strings.IPhone_WithoutDate : PearlText.Plural(Strings.IPhone_FromDays, days);
            var again = IPhonePicker.SelectedInLibrary;
            return IsIPhoneCopyingDuplicates && again > 0 ? $"{text} · {PearlText.Format(Strings.IPhone_CopiedAgainCount, again)}" : text;
        }
    }

    /// <summary>The grid's states (Reviewed, Importing) have no page title: the device line says what the page is (T68).</summary>
    public bool IsIPhonePageHeaderVisible => !IsIPhoneGridVisible;

    /// <summary>Something is ticked, but Import still waits (where to save, an incomplete scan): the second line says why.</summary>
    public bool IsIPhonePickerDetailWarning => IPhoneSelectedCount > 0 && IPhoneImportBlockReason is not null && !IsIPhoneCheckUnfinished;

    /// <summary>The check isn't finished (T73d): the tiles' circles are quiet and nothing can be ticked; looking, filters and the tiles' size work.</summary>
    public bool IsIPhonePickLocked => IsIPhoneCheckUnfinished;

    public bool IsIPhonePickOpen => !IsIPhoneCheckUnfinished;

    /// <summary>The ticks can be changed: a scan to choose from, not while copying.</summary>
    private bool CanPickIPhone => HasActionableIPhoneSession && !IsIPhoneImportInProgress && !IsIPhoneCheckUnfinished;

    /// <summary>A click on a tile (with Shift: the range from the last one clicked).</summary>
    public void ClickIPhoneTile(IPhoneMediaCandidateRowViewModel tile, bool shift)
    {
        if (CanPickIPhone)
        {
            SaveIPhoneTicks(IPhonePicker.Click(tile, shift));
        }
    }

    /// <summary>
    /// An arrow key: the keyboard's tile moves (with Shift, everything from where the range started to it is ticked).
    /// Returns the tile now current, for the view to bring into sight.
    /// </summary>
    public IPhoneMediaCandidateRowViewModel? MoveIPhoneCurrent(int dx, int dy, bool extend)
    {
        var next = IPhonePicker.Neighbour(IPhonePicker.Current, dx, dy);
        if (next is null)
        {
            return null;
        }

        if (extend && CanPickIPhone)
        {
            SaveIPhoneTicks(IPhonePicker.ExtendTo(next));
        }
        else
        {
            IPhonePicker.SetCurrent(next);
            IPhonePicker.Anchor = next;
        }

        return next;
    }

    /// <summary>Space: the keyboard's tile is ticked or cleared.</summary>
    public void ToggleIPhoneCurrent()
    {
        if (IPhonePicker.Current is { } current)
        {
            ClickIPhoneTile(current, shift: false);
        }
        else if (IPhonePicker.Neighbour(null, 0, 0) is { } first)
        {
            IPhonePicker.SetCurrent(first);
        }
    }

    private void SelectAllIPhone(bool copyDuplicates)
    {
        if (!CanPickIPhone)
        {
            return;
        }

        SkipExactDuplicatesForImport = !copyDuplicates;
        IPhoneSelectionPreset = copyDuplicates ? IPhoneSelectionPresets.AllEligible : IPhoneSelectionPresets.NewItems;
        SaveIPhoneTicks(IPhonePicker.SelectAll(copyDuplicates), preset: true);
        OnPropertyChanged(nameof(IsIPhoneCopyingDuplicates));
    }

    private void SetIPhoneCopyDuplicates(bool copy)
    {
        SkipExactDuplicatesForImport = !copy;
        SaveIPhoneTicks(IPhonePicker.SetCopyDuplicates(copy));
    }

    /// <summary>Select all, the two ways (the presets of earlier pages: NewItems, AllEligible), or Manual. Waits for the ticks to be saved.</summary>
    public async Task ApplyIPhoneSelectionPresetAsync(string preset)
    {
        switch (preset)
        {
            case IPhoneSelectionPresets.NewItems:
                SelectAllIPhone(copyDuplicates: false);
                break;
            case IPhoneSelectionPresets.AllEligible:
                SelectAllIPhone(copyDuplicates: true);
                break;
            case IPhoneSelectionPresets.Manual:
                IPhoneSelectionPreset = preset;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unknown iPhone selection preset.");
        }

        await FlushIPhoneSelectionAsync().ConfigureAwait(true);
    }

    private Task ClearIPhoneSelectionAsync()
    {
        if (CanPickIPhone)
        {
            SaveIPhoneTicks(IPhonePicker.Clear());
        }

        iphoneTicksKept = NoIPhoneKeys;
        return FlushIPhoneSelectionAsync();
    }

    /// <summary>
    /// Ticks changed: the page follows at once; the scan session is told in the background, in order (a Live Photo's
    /// photo and motion together).
    /// </summary>
    private void SaveIPhoneTicks(IReadOnlyList<IPhoneMediaCandidateRowViewModel> changed, bool preset = false)
    {
        if (!preset)
        {
            IPhoneSelectionPreset = IPhoneSelectionPresets.Manual;
        }

        if (changed.Count == 0)
        {
            return;
        }

        HasIPhoneImportCompleted = false;
        foreach (var tile in changed)
        {
            iphoneSelectionToSave[tile.CandidateId] = tile.IsSelected;
            if (tile.LivePartner is { IsSelectionEnabled: true } partner)
            {
                iphoneSelectionToSave[partner.CandidateId] = tile.IsSelected;
            }
        }

        iphoneSelectionSave = SaveIPhoneSelectionAsync();
    }

    /// <summary>Waits until every tick so far is saved (the import reads them from the scan session).</summary>
    internal async Task FlushIPhoneSelectionAsync()
    {
        await iphoneSelectionSave.ConfigureAwait(true);
        if (iphoneSelectionToSave.Count > 0)
        {
            await SaveIPhoneSelectionAsync().ConfigureAwait(true);
        }
    }

    private async Task SaveIPhoneSelectionAsync()
    {
        await iphoneSelectionSaveGate.WaitAsync().ConfigureAwait(true);
        try
        {
            while (iphoneSelectionToSave.Count > 0 && HasActionableIPhoneSession)
            {
                var batch = iphoneSelectionToSave.ToArray();
                iphoneSelectionToSave.Clear();
                var paths = RequirePaths();
                foreach (var selected in new[] { true, false })
                {
                    var ids = batch.Where(pair => pair.Value == selected).Select(pair => pair.Key).ToArray();
                    if (ids.Length > 0)
                    {
                        await coordinator.SetIPhoneItemsSelectionAsync(paths, IPhoneScanImportSessionId, ids, selected).ConfigureAwait(true);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The scan session couldn't be told: the page goes back to what it holds, so nothing is imported that isn't shown.
            iphoneSelectionToSave.Clear();
            ShowError(DescribeFailure(Strings.IPhone_KeepTicksFailed, ex), ex);
            await ReloadIPhoneSelectionAsync().ConfigureAwait(true);
        }
        finally
        {
            iphoneSelectionSaveGate.Release();
        }
    }

    /// <summary>The ticks as the scan session holds them.</summary>
    private async Task ReloadIPhoneSelectionAsync()
    {
        if (!HasActionableIPhoneSession)
        {
            return;
        }

        try
        {
            var items = (await coordinator.GetIPhoneScanItemsAsync(RequirePaths(), IPhoneScanImportSessionId).ConfigureAwait(true))
                .ToDictionary(item => item.Id, StringComparer.Ordinal);
            foreach (var row in IPhoneMediaCandidates)
            {
                row.IsSelected = items.TryGetValue(row.CandidateId, out var item) && item.IsSelected;
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            foreach (var row in IPhoneMediaCandidates)
            {
                row.IsSelected = false;
            }
        }

        RefreshIPhoneCounts();
    }

    /// <summary>The picker after items changed (a scan, an import, Import more): grouped again from the tiles' ticks.</summary>
    private void RebuildIPhonePicker()
    {
        IPhonePicker.Load(IPhoneItems);
        UpdateIPhoneAboutCompare();
        if (IPhonePicker.CopyDuplicates != IsIPhoneCopyingDuplicates)
        {
            IPhonePicker.SetCopyDuplicates(IsIPhoneCopyingDuplicates);
        }

        LayOutIPhoneGrid();
        IPhoneSelectedCount = IPhonePicker.SelectedCount;
        RaiseIPhonePicker();
    }

    private void RaiseIPhonePicker()
    {
        IPhoneSelectedCount = IPhonePicker.SelectedCount;
        foreach (var name in new[]
                 {
                     nameof(IPhoneSelectedSizeDisplay), nameof(IPhonePickerTotalText), nameof(IPhonePickerDetailText),
                     nameof(IPhoneFoundCount), nameof(IPhoneNewCount), nameof(IPhoneInLibraryCount), nameof(IPhoneCantImportCount),
                     nameof(IPhoneFoundText), nameof(IPhoneNewText), nameof(IPhoneInLibraryText), nameof(IPhoneCantCopyText),
                     nameof(IPhoneCantCopyLabel), nameof(IPhoneCountsLine), nameof(IPhoneSelectNewHint), nameof(IPhoneSelectAllHint),
                     nameof(IPhoneFilter), nameof(IPhoneKind), nameof(IsIPhoneShowAll), nameof(IsIPhoneShowNew),
                     nameof(IsIPhoneShowInLibrary), nameof(IsIPhoneShowCantCopy), nameof(IsIPhoneKindAll), nameof(IsIPhoneKindPhotos),
                     nameof(IsIPhoneKindVideos), nameof(IPhonePickerYears), nameof(HasNoIPhoneFilteredCandidates),
                     nameof(IsIPhoneCopyingDuplicates), nameof(IPhoneDuplicatesText), nameof(IPhoneDuplicatesToolTip),
                     nameof(IPhoneImportButtonText), nameof(IPhoneBarText), nameof(IsIPhonePickerDetailWarning)
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private void RaiseIPhonePickerCommandState()
    {
        toggleIPhoneGroupCommand?.RaiseCanExecuteChanged();
        selectAllIPhoneNewCommand?.RaiseCanExecuteChanged();
        selectAllIPhoneWithDuplicatesCommand?.RaiseCanExecuteChanged();
        toggleIPhoneDuplicatesCommand?.RaiseCanExecuteChanged();
    }

    private static string Number(int value) => PearlFormat.Number(value);
}
