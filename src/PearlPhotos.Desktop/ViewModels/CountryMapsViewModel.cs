using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop.Places.CountryMaps;

namespace PearlPhotos.Desktop;

/// <summary>One country in the "Detailed maps" window.</summary>
public sealed class CountryMapRowViewModel : ObservableObject
{
    private string detail = "";
    private string problem = "";
    private double fraction;
    private CountryMapStatus status;

    internal CountryMapRowViewModel(CountryMapEntry entry, CountryMapStatus status)
    {
        Entry = entry;
        this.status = status;
        Update(status);
    }

    internal CountryMapEntry Entry { get; }

    public string Id => Entry.Id;

    public string Name => Entry.Name(PearlLanguage.IsRussian);

    public string SizeText => DesktopMetadataFormatter.FormatFileSize(Entry.Size);

    public CountryMapState State => status.State;

    /// <summary>"1,2 ГБ · скачана 3 июня 2026"; "2,0 из 5,3 ГБ · около 9 мин"; "на паузе".</summary>
    public string Detail
    {
        get => detail;
        private set => SetProperty(ref detail, value);
    }

    /// <summary>What went wrong, in words (empty when nothing did).</summary>
    public string Problem
    {
        get => problem;
        private set => SetProperty(ref problem, value);
    }

    public bool HasProblem => Problem.Length > 0;

    /// <summary>0..1 of the download.</summary>
    public double Fraction
    {
        get => fraction;
        private set => SetProperty(ref fraction, value);
    }

    public bool CanPause => State is CountryMapState.Queued or CountryMapState.Downloading;

    public bool CanContinue => State == CountryMapState.Paused;

    /// <summary>"Continue now" (no internet, a dropped connection) and "Try again" (damaged, no space): from where it is.</summary>
    public bool CanContinueNow => State is CountryMapState.Interrupted or CountryMapState.Failed;

    public bool CanCancel => State is not (CountryMapState.Installed or CountryMapState.NotDownloaded);

    public bool IsVerifying => State == CountryMapState.Verifying;

    internal void Update(CountryMapStatus now)
    {
        status = now;
        var received = DesktopMetadataFormatter.FormatFileSize(now.Received);
        var total = DesktopMetadataFormatter.FormatFileSize(Entry.Size);
        Fraction = Entry.Size > 0 ? Math.Clamp(now.Received / (double)Entry.Size, 0, 1) : 0;
        Detail = now.State switch
        {
            CountryMapState.Installed => PearlText.Format(Strings.CountryMaps_InstalledDetails, total,
                (now.InstalledAt ?? DateTimeOffset.Now).ToLocalTime().ToString("d MMMM yyyy", PearlLanguage.DateCulture)),
            CountryMapState.Downloading when now.Remaining is { } left && left != TimeSpan.MaxValue
                => PearlText.Format(Strings.CountryMaps_ProgressTime, received, total, ImportRemaining.DescribeTime(left)),
            CountryMapState.Downloading or CountryMapState.Interrupted or CountryMapState.Failed => PearlText.Format(Strings.CountryMaps_Progress, received, total),
            CountryMapState.Queued => PearlText.Format(Strings.CountryMaps_Queued, received, total),
            CountryMapState.Paused => PearlText.Format(Strings.CountryMaps_Paused, received, total),
            CountryMapState.Verifying => Strings.CountryMaps_Verifying,
            _ => SizeText
        };
        Problem = now.Problem switch
        {
            CountryMapProblem.NoInternet or CountryMapProblem.ConnectionLost when now.State == CountryMapState.Interrupted
                => PearlText.Format(Strings.CountryMaps_ConnectionLost, Name, received, total),
            CountryMapProblem.Server when now.State == CountryMapState.Interrupted => PearlText.Format(Strings.CountryMaps_ServerProblem, Name, now.Detail ?? ""),
            CountryMapProblem.Damaged when now.State == CountryMapState.Failed => PearlText.Format(Strings.CountryMaps_Damaged, Name),
            CountryMapProblem.NotEnoughSpace when now.State == CountryMapState.Failed => PearlText.Format(Strings.CountryMaps_NotEnoughSpace, Name, total),
            CountryMapProblem.Disk when now.State == CountryMapState.Failed => PearlText.Format(Strings.CountryMaps_DiskProblem, Name, now.Detail ?? ""),
            _ => ""
        };
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanContinue));
        OnPropertyChanged(nameof(CanContinueNow));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(IsVerifying));
    }
}

/// <summary>
/// T203 (D56, the T193 mock, sections 4 and 5): the "Detailed maps" window. Find a country; "Downloaded" (each with
/// Delete), "Downloading" (Pause / Continue, how far and how long, an honest line when the connection dropped or there is
/// no internet, Continue now / Cancel), "All countries" with their sizes and Download. Where the maps are, how much they
/// take and how much is free. Nothing is downloaded without the person's "Download".
/// </summary>
public sealed class CountryMapsViewModel : ObservableObject, IDisposable
{
    private readonly CountryMapDownloads maps;
    private readonly Action<Action> post;
    private readonly Dictionary<string, CountryMapRowViewModel> rows = new(StringComparer.OrdinalIgnoreCase);
    private string search = "";
    private string footer = "";
    private bool isOffline;
    private int refreshQueued;

    public CountryMapsViewModel(CountryMapDownloads maps, Action<Action> post)
    {
        this.maps = maps;
        this.post = post;
        foreach (var entry in maps.Catalog.Countries)
        {
            rows[entry.Id] = new CountryMapRowViewModel(entry, maps.Status(entry.Id));
        }

        DownloadCommand = new RelayCommand(row => Act(row, r => maps.Start(r.Id)));
        PauseCommand = new RelayCommand(row => Act(row, r => maps.Pause(r.Id)));
        ContinueCommand = new RelayCommand(row => Act(row, r => maps.Continue(r.Id)));
        CancelCommand = new RelayCommand(row => _ = ActAsync(row, r => maps.CancelAsync(r.Id)));
        DeleteCommand = new RelayCommand(row => _ = ActAsync(row, r => maps.DeleteAsync(r.Id)));
        maps.Changed += OnChanged;
        Rebuild();
    }

    public ObservableCollection<CountryMapRowViewModel> Installed { get; } = [];

    public ObservableCollection<CountryMapRowViewModel> Downloading { get; } = [];

    public ObservableCollection<CountryMapRowViewModel> Available { get; } = [];

    public ICommand DownloadCommand { get; }

    public ICommand PauseCommand { get; }

    public ICommand ContinueCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand DeleteCommand { get; }

    public string SearchText
    {
        get => search;
        set
        {
            if (SetProperty(ref search, value ?? ""))
            {
                OnPropertyChanged(nameof(IsSearchEmpty));
                Rebuild();
            }
        }
    }

    public bool IsSearchEmpty => search.Length == 0;

    public bool HasInstalled => Installed.Count > 0;

    public bool HasDownloading => Downloading.Count > 0;

    /// <summary>The list Pearl ships has no country (or none matches the search).</summary>
    public string EmptyText => rows.Count == 0 ? Strings.CountryMaps_Empty
        : Installed.Count + Downloading.Count + Available.Count == 0 ? PearlText.Format(Strings.CountryMaps_NoMatch, search.Trim()) : "";

    public bool HasEmptyText => EmptyText.Length > 0;

    /// <summary>"No internet. The world map and the countries already downloaded work as usual…" (only in this window).</summary>
    public bool IsOffline
    {
        get => isOffline;
        private set => SetProperty(ref isOffline, value);
    }

    /// <summary>"The maps are beside the library on drive G: · 1,2 ГБ used · 352 ГБ free".</summary>
    public string Footer
    {
        get => footer;
        private set => SetProperty(ref footer, value);
    }

    public void Dispose() => maps.Changed -= OnChanged;

    private void Act(object? parameter, Action<CountryMapRowViewModel> action)
    {
        if (parameter is CountryMapRowViewModel row)
        {
            action(row);
            Refresh();
        }
    }

    private async Task ActAsync(object? parameter, Func<CountryMapRowViewModel, Task> action)
    {
        if (parameter is CountryMapRowViewModel row)
        {
            await action(row).ConfigureAwait(true);
            Refresh();
        }
    }

    private void OnChanged(object? sender, string id)
    {
        // Many changes a second while downloading: one refresh on the UI thread at a time.
        if (Interlocked.Exchange(ref refreshQueued, 1) == 0)
        {
            post(() =>
            {
                Interlocked.Exchange(ref refreshQueued, 0);
                Refresh();
            });
        }
    }

    /// <summary>The rows say what the downloads say now; a row that changed section moves.</summary>
    internal void Refresh()
    {
        var moved = false;
        foreach (var row in rows.Values)
        {
            var before = Section(row.State);
            row.Update(maps.Status(row.Id));
            moved |= before != Section(row.State);
        }

        if (moved)
        {
            Rebuild();
        }
        else
        {
            UpdateSummary();
        }
    }

    private void Rebuild()
    {
        var words = search.Trim();
        bool Matches(CountryMapRowViewModel row) => words.Length == 0
            || row.Entry.NameEn.Contains(words, StringComparison.CurrentCultureIgnoreCase)
            || row.Entry.NameRu.Contains(words, StringComparison.CurrentCultureIgnoreCase)
            || row.Id.Equals(words, StringComparison.OrdinalIgnoreCase);
        var comparer = StringComparer.Create(PearlLanguage.Current, ignoreCase: true);
        var ordered = rows.Values.Where(Matches).OrderBy(row => row.Name, comparer).ToList();
        Fill(Installed, ordered.Where(row => Section(row.State) == 0));
        Fill(Downloading, ordered.Where(row => Section(row.State) == 1));
        Fill(Available, ordered.Where(row => Section(row.State) == 2));
        OnPropertyChanged(nameof(HasInstalled));
        OnPropertyChanged(nameof(HasDownloading));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(HasEmptyText));
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        IsOffline = rows.Values.Any(row => maps.Status(row.Id) is { State: CountryMapState.Interrupted, Problem: CountryMapProblem.NoInternet });
        var drive = Path.GetPathRoot(Path.GetFullPath(maps.Folder))?.TrimEnd('\\', '/') ?? "";
        Footer = PearlText.Format(Strings.CountryMaps_Footer, drive,
            DesktopMetadataFormatter.FormatFileSize(maps.UsedBytes()), DesktopMetadataFormatter.FormatFileSize(maps.FreeBytes()));
    }

    /// <summary>0: downloaded; 1: downloading (or waiting, paused, stopped); 2: not on this computer.</summary>
    private static int Section(CountryMapState state) => state switch
    {
        CountryMapState.Installed => 0,
        CountryMapState.NotDownloaded => 2,
        _ => 1
    };

    private static void Fill(ObservableCollection<CountryMapRowViewModel> target, IEnumerable<CountryMapRowViewModel> items)
    {
        var list = items.ToList();
        if (target.SequenceEqual(list))
        {
            return;
        }

        target.Clear();
        foreach (var item in list)
        {
            target.Add(item);
        }
    }
}
