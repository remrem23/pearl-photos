using System.IO;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed class LibraryFolderRowViewModel : ObservableObject
{
    private bool isRemoving;
    private string removingText = "";
    private double removalFraction;
    private bool isRemovalCounted;

    /// <param name="items">T126: the folder's items (снимки) by the library's own count (LibraryCounts), when read.</param>
    public LibraryFolderRowViewModel(LibraryFolder folder, string? libraryRoot = null, int? items = null)
    {
        Folder = folder;
        Items = items;
        AbsoluteRootPath = Path.IsPathRooted(folder.RootPath) || string.IsNullOrWhiteSpace(libraryRoot)
            ? folder.RootPath
            : Path.GetFullPath(Path.Combine(libraryRoot, folder.RootPath));
    }

    /// <summary>The folder on disk (Pearl Originals is stored relative to the library).</summary>
    public string AbsoluteRootPath { get; }

    public bool IsPearlOriginals => Folder.Kind == LibraryFolderKind.InternalOriginals;

    /// <summary>Settings: the folder's name (Pearl Originals by its own name).</summary>
    public string SettingsName => IsPearlOriginals ? Strings.Settings_LocationOriginals : Folder.DisplayName;

    /// <summary>Settings: where the folder is, in words for Pearl Originals.</summary>
    public string LocationLabel => IsPearlOriginals
        ? Strings.Folders_OriginalsLocation
        : TextFit.ShortenPath(Folder.RootPath, 64);

    public LibraryFolder Folder { get; }

    public string Id => Folder.Id;

    public string DisplayName => Folder.DisplayName;

    public string RootPath => Folder.RootPath;

    public string Kind => Folder.Kind.ToString();

    public bool IsActive => Folder.IsActive;

    public bool IsDefaultImportDestination => Folder.IsDefaultImportDestination;

    public bool CanRemove => Folder.Kind != LibraryFolderKind.InternalOriginals && Folder.IsActive;

    public string StatusLabel => !Folder.IsActive
        ? Strings.Folders_StatusRemoved
        : IsUnavailable
            ? Strings.Folders_StatusUnavailable
            : Folder.Kind == LibraryFolderKind.InternalOriginals ? Strings.Folders_StatusActive : Strings.Folders_StatusInPlace;

    /// <summary>
    /// The folder can't be reached: the catalog says so (its last walk found it gone), or it is not there now (T185: a
    /// drive taken away since, before the folder's next walk). Either way the same words as Library health and Duplicates.
    /// </summary>
    public bool IsUnavailable => Folder.IsActive && (Folder.Availability == LibraryFolderAvailability.Unavailable || isMissingNow);

    private bool isMissingNow;

    /// <summary>T185: the folder was looked for just now and is not there (an answer that took too long is no answer).</summary>
    internal bool IsMissingNow
    {
        get => isMissingNow;
        set
        {
            if (SetProperty(ref isMissingNow, value))
            {
                OnPropertyChanged(nameof(IsUnavailable));
                OnPropertyChanged(nameof(StatusLabel));
            }
        }
    }

    /// <summary>"1 file", "1 204 files", "No files" (Windows' regional settings for the number, D20).</summary>
    /// <summary>The folder's items in All photos (a Live Photo with its movie is one); null until counted.</summary>
    public int? Items { get; }

    /// <summary>T126: "48,189 files → 31,920 items": the files found in the folder, then the items they make.</summary>
    public string FileCountLabel => Folder.Kind == LibraryFolderKind.InternalOriginals ? ""
        : Items is { } items && Folder.FileCount is > 0
            ? PearlText.Format(Strings.Folders_FilesToItems, PearlText.Plural(Strings.Count_Files, Folder.FileCount), PearlText.Plural(Strings.Count_Items, items))
        : Folder.FileCount switch
        {
            0 => Strings.Folders_NoFiles,
            var count => PearlText.Plural(Strings.Count_Files, count)
        };

    public string LastReconciledLabel => Folder.LastReconciledAtUtc is { } reconciled
        ? PearlText.Format(Strings.Folders_Checked, DesktopMetadataFormatter.FormatDate(reconciled))
        : "";

    public string DefaultLabel => Folder.IsDefaultImportDestination ? Strings.Folders_UsedForImports : "";

    /// <summary>Settings: "Use for imports" is offered on an active folder that is not the one already.</summary>
    public bool CanUseForImports => Folder.IsActive && !Folder.IsDefaultImportDestination;

    /// <summary>
    /// T172: "Remove" confirmed, the folder is leaving the library: the row says so with its photos and a bar, and its
    /// buttons rest (it cannot be pressed twice).
    /// </summary>
    public bool IsRemoving
    {
        get => isRemoving;
        private set
        {
            if (SetProperty(ref isRemoving, value))
            {
                OnPropertyChanged(nameof(IsIdle));
            }
        }
    }

    /// <summary>The row's buttons work (not while the folder is being removed).</summary>
    public bool IsIdle => !IsRemoving;

    /// <summary>"Removing from the library… 3,412 photos".</summary>
    public string RemovingText
    {
        get => removingText;
        private set => SetProperty(ref removingText, value);
    }

    /// <summary>How far the removal is, 0 to 1 (by its steps); the bar runs until the first step is told.</summary>
    public double RemovalFraction
    {
        get => removalFraction;
        private set => SetProperty(ref removalFraction, value);
    }

    public bool IsRemovalIndeterminate => !isRemovalCounted;

    internal void BeginRemoving(string text, double? fraction = null)
    {
        RemovingText = text;
        isRemovalCounted = fraction is not null;
        RemovalFraction = fraction ?? 0;
        OnPropertyChanged(nameof(IsRemovalIndeterminate));
        IsRemoving = true;
    }

    internal void ReportRemoval(double fraction)
    {
        if (!isRemovalCounted)
        {
            isRemovalCounted = true;
            OnPropertyChanged(nameof(IsRemovalIndeterminate));
        }

        RemovalFraction = Math.Clamp(fraction, 0, 1);
    }

    internal void EndRemoving()
    {
        IsRemoving = false;
        RemovingText = "";
    }
}
