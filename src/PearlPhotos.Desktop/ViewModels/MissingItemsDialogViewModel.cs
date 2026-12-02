using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Storage;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>One record in "Missing items": the file that is gone, where it was, and whether it is chosen.</summary>
public sealed class MissingItemRowViewModel : ObservableObject
{
    /// <summary>The thumbnail is decoded at about this width (the line shows it at 40 px, twice for sharp screens).</summary>
    private const int ThumbnailDecodeWidth = 80;

    private readonly Action<MissingItemRowViewModel, bool> changed;
    private bool isSelected = true;
    private ImageSource? thumbnail;
    private bool thumbnailLoaded;

    public MissingItemRowViewModel(MissingItem item, Action<MissingItemRowViewModel, bool> changed)
    {
        Item = item;
        this.changed = changed;
    }

    public MissingItem Item { get; }

    public string FileName => Item.FileName;

    public string Path => Item.LastKnownPath;

    public string CompactPath => LibraryShellViewModel.ShortenPathMiddle(Item.LastKnownPath, 64);

    public string? ThumbnailPath => Item.ThumbnailPath;

    public bool HasThumbnail => Item.ThumbnailPath is not null;

    /// <summary>
    /// Pearl's cached thumbnail, decoded small, only when the line is shown (the list is virtualized, so a list of
    /// thousands decodes only the lines on screen).
    /// </summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (!thumbnailLoaded)
            {
                thumbnailLoaded = true;
                thumbnail = LoadThumbnail(Item.ThumbnailPath);
            }

            return thumbnail;
        }
    }

    public string PlaceName => Item.PlaceName;

    /// <summary>"Missing since 3 October 2026", or the same without a date when Pearl did not note one.</summary>
    public string MissingSince => Item.MissingSinceUtc is { } at
        ? PearlText.Format(Strings.Missing_Since, PearlText.Date(at.ToLocalTime(), "d MMMM yyyy"))
        : Strings.Missing_Label;

    /// <summary>What goes with the record: favorite, albums, photo details, Live Photo half, Trash.</summary>
    public string Notes
    {
        get
        {
            var parts = new List<string>();
            if (Item.IsFavorite)
            {
                parts.Add(Strings.Missing_NoteFavorite);
            }

            if (Item.Albums.Count > 0)
            {
                parts.Add(Item.Albums.Count == 1 ? PearlText.Format(Strings.Missing_NoteInAlbum, Item.Albums[0]) : PearlText.Plural(Strings.Missing_NoteInAlbums, Item.Albums.Count));
            }

            if (Item.HasDetails)
            {
                parts.Add(Strings.Missing_NoteDetails);
            }

            if (Item.LiveRole == MissingItemLiveRole.Photo)
            {
                parts.Add(Strings.Missing_NoteLivePhoto);
            }
            else if (Item.LiveRole == MissingItemLiveRole.Movie)
            {
                parts.Add(Strings.Missing_NoteLiveMovie);
            }

            if (Item.IsInTrash)
            {
                parts.Add(Strings.Missing_NoteInTrash);
            }

            return string.Join(" · ", parts);
        }
    }

    public bool HasNotes => Notes.Length > 0;

    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (SetProperty(ref isSelected, value))
            {
                changed(this, value);
            }
        }
    }

    /// <summary>Choose all / none: the dialog counts once afterwards, not once per line.</summary>
    internal void SetSelectedQuietly(bool value)
    {
        if (isSelected != value)
        {
            isSelected = value;
            OnPropertyChanged(nameof(IsSelected));
        }
    }

    private static ImageSource? LoadThumbnail(string? path)
    {
        if (path is null)
        {
            return null;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path);
            image.DecodePixelWidth = ThumbnailDecodeWidth;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or UriFormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// "Missing items" (T21, the same Pearl dialog as removing duplicates): records whose file is gone while its folder is
/// there. All are chosen at first; the person can choose some. Only Pearl's records go, after a catalog backup.
/// </summary>
public sealed class MissingItemsDialogViewModel : ObservableObject
{
    public static string NothingTouchedNote => Strings.Missing_NothingTouched;

    public static string BackupNote => Strings.Missing_BackupNote;

    private int selectedCount;

    public MissingItemsDialogViewModel(IReadOnlyList<MissingItem> items)
    {
        Rows = new ObservableCollection<MissingItemRowViewModel>(items.Select(item => new MissingItemRowViewModel(item, OnRowChanged)));
        selectedCount = Rows.Count;
        SelectAllCommand = new RelayCommand(_ => SetAll(true));
        SelectNoneCommand = new RelayCommand(_ => SetAll(false));
    }

    public string Title => Strings.Missing_Title;

    public ObservableCollection<MissingItemRowViewModel> Rows { get; }

    public ICommand SelectAllCommand { get; }

    public ICommand SelectNoneCommand { get; }

    public IReadOnlyList<string> SelectedAssetIds => Rows.Where(row => row.IsSelected).Select(row => row.Item.AssetId).ToList();

    /// <summary>Kept up to date as lines are chosen (never counted again line by line).</summary>
    public int SelectedCount => selectedCount;

    public bool CanRemove => SelectedCount > 0;

    public string Summary => PearlText.Plural(Strings.Missing_Summary, Rows.Count);

    public string ConfirmText => PearlText.Plural(Strings.Missing_Confirm, SelectedCount);

    public string SelectionText => PearlText.Format(Strings.Missing_Selection, SelectedCount, Rows.Count);

    /// <summary>What is lost with the chosen records (they cannot be shown again without their files anyway).</summary>
    public string LossText
    {
        get
        {
            var chosen = Rows.Where(row => row.IsSelected).Select(row => row.Item).ToList();
            var favorites = chosen.Count(item => item.IsFavorite);
            var albums = chosen.SelectMany(item => item.Albums).Distinct(StringComparer.CurrentCultureIgnoreCase).Count();
            var inAlbums = chosen.Count(item => item.Albums.Count > 0);
            var details = chosen.Count(item => item.HasDetails);
            var parts = new List<string>();
            if (favorites > 0)
            {
                parts.Add(PearlText.Plural(Strings.Missing_LossFavorites, favorites));
            }

            if (inAlbums > 0)
            {
                // {2} and {3} are the bare numbers, for a language whose words change after "in".
                parts.Add(PearlText.Format(Strings.Missing_LossInAlbums, PearlText.Plural(Strings.Count_Items, inAlbums), PearlText.Plural(Strings.Count_Albums, albums), inAlbums, albums));
            }

            if (details > 0)
            {
                parts.Add(PearlText.Plural(Strings.Missing_LossDetails, details));
            }

            return parts.Count == 0
                ? Strings.Missing_LossNothing
                : PearlText.Format(Strings.Missing_LossAlso, string.Join(", ", parts));
        }
    }

    public string NothingTouched => NothingTouchedNote;

    /// <summary>"Backups" beside the backup note: the dialog closes (nothing removed) and Settings → Backups opens.</summary>
    public bool OpenBackupsRequested { get; set; }

    public string Backup => BackupNote;

    private void SetAll(bool selected)
    {
        foreach (var row in Rows)
        {
            row.SetSelectedQuietly(selected);
        }

        selectedCount = selected ? Rows.Count : 0;
        Refresh();
    }

    private void OnRowChanged(MissingItemRowViewModel row, bool selected)
    {
        selectedCount += selected ? 1 : -1;
        Refresh();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(ConfirmText));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(LossText));
    }
}
