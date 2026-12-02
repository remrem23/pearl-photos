using System.IO;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>How a copy's place tag is coloured: Pearl Originals (accent), the person's folder (neutral), or a problem.</summary>
public enum DuplicatePlaceTone
{
    Neutral,
    Accent,
    Warning
}

/// <summary>
/// One copy of a duplicate group on the Duplicates screen: its picture, where it is, whether it can be the copy that stays
/// (and why not), and whether it can be removed. Only shows facts of <see cref="DuplicateCopyView"/>; every action goes
/// through the coordinator, which checks everything again.
/// </summary>
public sealed class DuplicateCopyViewModel : ObservableObject, IThumbnailImageConsumer
{
    private bool isKeeper;
    private bool isFocused;
    private string? thumbnailPath;

    public DuplicateCopyViewModel(DuplicateGroupViewModel group, DuplicateCopyView copy, LibraryPaths paths)
    {
        Group = group;
        Copy = copy;
        FullPath = ResolvePath(copy, paths);
        FileName = Path.GetFileName(FullPath);
        var directory = Path.GetDirectoryName(FullPath);
        PlaceName = copy.Location == DuplicateCopyLocation.PearlOriginals
            ? Strings.Duplicates_PearlOriginals
            : string.IsNullOrWhiteSpace(copy.FolderDisplayName) ? Path.GetFileName(directory) ?? Strings.Duplicates_YourFolder : copy.FolderDisplayName!;
        ShortPath = copy.Location == DuplicateCopyLocation.PearlOriginals
            ? copy.LibraryPath.Replace('/', '\\')
            : $"{PlaceName}\\{copy.RelativePath.Replace('/', '\\')}";
    }

    public DuplicateGroupViewModel Group { get; }

    public DuplicateCopyView Copy { get; }

    public string AssetId => Copy.AssetId;

    /// <summary>The file on disk (photo of a Live Photo); shown in the tooltip and the confirmation.</summary>
    public string FullPath { get; }

    public string FileName { get; }

    /// <summary>Bold name of the place: the library folder's name, or Pearl Originals.</summary>
    public string PlaceName { get; }

    /// <summary>The path inside the place, trimmed on the card (the full path is in the tooltip).</summary>
    public string ShortPath { get; }

    public bool IsInPearlOriginals => Copy.Location == DuplicateCopyLocation.PearlOriginals;

    public bool IsInLibraryFolder => Copy.Location == DuplicateCopyLocation.LibraryFolder;

    /// <summary>The tag next to the place: where it is, or what keeps it from being used.</summary>
    public string PlaceTag
        => !Copy.IsRootAvailable ? Strings.Duplicates_TagDriveOffline
            : Copy.IsCloudOnly == true ? Strings.Duplicates_TagCloudOnly
            : Copy.FileExists == false ? Strings.Duplicates_TagFileNotFound
            : Copy.IsBusy ? Strings.Duplicates_TagWindowsBusy
            : IsInPearlOriginals ? Strings.Duplicates_PearlOriginals : Strings.Duplicates_YourFolder;

    /// <summary>The tag says a problem (drive offline, only in the cloud, not found, Windows busy), not just the place.</summary>
    public bool HasPlaceProblem => PlaceTone == DuplicatePlaceTone.Warning;

    public DuplicatePlaceTone PlaceTone
        => !Copy.IsRootAvailable || Copy.IsCloudOnly == true || Copy.FileExists == false || Copy.IsBusy
            ? DuplicatePlaceTone.Warning
            : IsInPearlOriginals ? DuplicatePlaceTone.Accent : DuplicatePlaceTone.Neutral;

    public string DateText => DesktopMetadataFormatter.FormatDateOnly(Copy.DisplayDateUtc ?? Copy.ImportedAtUtc);

    /// <summary>The kind of place in a person's words (T129): main photo folder, Downloads, Desktop, temporary, Pearl Originals.</summary>
    public string PlaceKindText => Copy.PlaceKind switch
    {
        DuplicatePlaceKind.PearlOriginals => Strings.Duplicates_PearlOriginals,
        DuplicatePlaceKind.Downloads => Strings.Duplicates_PlaceDownloads,
        DuplicatePlaceKind.Desktop => Strings.Duplicates_PlaceDesktop,
        DuplicatePlaceKind.Temporary => Strings.Duplicates_PlaceTemporary,
        _ => Strings.Duplicates_PlaceMainFolder
    };

    /// <summary>A place that is usually not where photos are kept (said in the warning colour).</summary>
    public bool IsPassingPlace => Copy.PlaceKind is DuplicatePlaceKind.Downloads or DuplicatePlaceKind.Desktop or DuplicatePlaceKind.Temporary;

    /// <summary>The folder the file is in, shortened in the middle (whole in the tooltip).</summary>
    public string FolderText => TextFit.ShortenPath(Path.GetDirectoryName(FullPath) ?? FullPath, 52);

    /// <summary>"Created 12 March 2024 · modified 14 March 2024", from the file on disk (the catalog's date without it).</summary>
    public string FileDatesText
    {
        get
        {
            var modified = Copy.FileModifiedUtc ?? (Copy.SourceMtimeTicks is { } ticks && ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null);
            return (Copy.FileCreatedUtc, modified) switch
            {
                ({ } created, { } changed) when DesktopMetadataFormatter.FormatDateOnly(created) == DesktopMetadataFormatter.FormatDateOnly(changed)
                    => PearlText.Format(Strings.Duplicates_FileDateSame, DesktopMetadataFormatter.FormatDateOnly(changed)),
                ({ } created, { } changed) => PearlText.Format(Strings.Duplicates_FileDates, DesktopMetadataFormatter.FormatDateOnly(created), DesktopMetadataFormatter.FormatDateOnly(changed)),
                (null, { } changed) => PearlText.Format(Strings.Duplicates_FileModified, DesktopMetadataFormatter.FormatDateOnly(changed)),
                _ => DateText
            };
        }
    }

    /// <summary>"In the album “Sea” · in Favorites" (empty when neither).</summary>
    public string MembershipText
    {
        get
        {
            var parts = new List<string>();
            if (Copy.AlbumNames.Count == 1)
            {
                parts.Add(PearlText.Format(Strings.Duplicates_InAlbumNamed, Copy.AlbumNames[0]));
            }
            else if (Copy.AlbumNames.Count > 1)
            {
                parts.Add(PearlText.Format(Strings.Duplicates_InAlbumsNamed, QuoteNames(Copy.AlbumNames)));
            }
            else if (Copy.AlbumCount > 0)
            {
                parts.Add(PearlText.Plural(Strings.Duplicates_InAlbums, Copy.AlbumCount));
            }

            if (Copy.IsFavorite)
            {
                parts.Add(parts.Count == 0 ? Capitalize(Strings.Duplicates_InFavoritesShort) : Strings.Duplicates_InFavoritesShort);
            }

            return string.Join(" · ", parts);
        }
    }

    public bool HasMembership => MembershipText.Length > 0;

    /// <summary>The copy is in the folder imports copy into.</summary>
    public bool IsInImportFolder => Copy.IsInImportFolder;

    /// <summary>«Море», «Дача» (two names at most, then "…").</summary>
    internal static string QuoteNames(IReadOnlyList<string> names)
    {
        var quoted = names.Take(2).Select(name => PearlText.Format(Strings.Duplicates_Quoted, name));
        return string.Join(", ", quoted) + (names.Count > 2 ? "…" : "");
    }

    private static string Capitalize(string text)
        => text.Length == 0 ? text : char.ToUpper(text[0], System.Globalization.CultureInfo.CurrentUICulture) + text[1..];

    public bool IsFavorite => Copy.IsFavorite;

    public bool IsLive => Copy.IsLivePhoto;

    public bool HasAlbums => Copy.AlbumCount > 0;

    public string? AlbumsText => Copy.AlbumCount == 0 ? null : PearlText.Plural(Strings.Duplicates_InAlbums, Copy.AlbumCount);

    public bool CanBeKept => Copy.CanBeKept;

    /// <summary>Why this copy can't be the one that stays (the tooltip; the card shows a not-allowed cursor).</summary>
    public string? KeepBlockedReason
        => Copy.CanBeKept ? null
            : Copy.IsBusy ? Strings.Duplicates_CantKeepBusy
            : !Copy.IsRootAvailable ? Strings.Duplicates_CantKeepDriveOffline
            : Copy.IsCloudOnly == true ? Strings.Duplicates_CantKeepCloudOnly
            : Strings.Duplicates_CantKeepMissing;

    /// <summary>"Same file as …": this copy is another path to a copy in the group, not a duplicate.</summary>
    public string? SameFileText
        => Copy.SameFileAsAssetId is { } other && Group.Copies.FirstOrDefault(copy => copy.AssetId == other) is { } same
            ? PearlText.Format(Strings.Duplicates_SameFileAsCopyIn, same.PlaceName)
            : Copy.SameFileAsAssetId is null ? null : Strings.Duplicates_SameFileAsAnother;

    public bool IsSameFile => Copy.IsSameFileAsAnotherCopy;

    public bool IsBusy => Copy.IsBusy;

    /// <summary>"Remove this copy…" is possible: another copy can stay and this one can at least leave Pearl.</summary>
    public bool CanRemove => RemoveBlockedReason is null;

    public string? RemoveBlockedReason
        => IsSameFile ? Strings.Duplicates_CantRemoveSameFile
            : Copy.IsBusy ? Strings.Duplicates_WindowsStillMoving
            : !Copy.CanRemoveFromPearlOnly ? !Copy.IsRootAvailable ? Strings.Duplicates_CantRemoveDriveOffline : Strings.Duplicates_CantRemoveNotOnPc
            : Group.KeeperForRemoving(this) is not { } stays ? Strings.Duplicates_CantRemoveNoOtherCanStay
            : !SameMovie(Copy, stays.Copy) ? PearlText.Format(Strings.Duplicates_CantRemoveMovieDiffers, stays.PlaceName)
            : null;

    /// <summary>A copy without a movie can always go (the kept copy's movie stays); a copy with one only if the kept copy's
    /// movie is identical, as far as the catalog knows (the action checks the files again).</summary>
    private static bool SameMovie(DuplicateCopyView copy, DuplicateCopyView stays)
        => copy.MotionFileSize is null
           || (stays.MotionFileSize == copy.MotionFileSize
               && (copy.MotionSha256 is null || stays.MotionSha256 is null || string.Equals(copy.MotionSha256, stays.MotionSha256, StringComparison.Ordinal)));

    /// <summary>The copy that stays when the group is resolved (exactly one per group, chosen by the person).</summary>
    public bool IsKeeper
    {
        get => isKeeper;
        internal set => SetProperty(ref isKeeper, value);
    }

    /// <summary>The copy the arrow keys are on (←/→ inside the focused group).</summary>
    public bool IsFocused
    {
        get => isFocused;
        internal set => SetProperty(ref isFocused, value);
    }

    public bool IsSuggested => Group.View.SuggestedKeeperId == AssetId;

    public string ToolTip
    {
        get
        {
            var lines = new List<string> { FullPath };
            if (KeepBlockedReason is { } keep)
            {
                lines.Add(keep);
            }

            if (Copy.IsLivePhoto)
            {
                lines.Add(Copy.MotionStatus switch
                {
                    DuplicateMotionStatus.SameAsKeeper => Strings.Duplicates_LiveMovieIdentical,
                    DuplicateMotionStatus.Different => Strings.Duplicates_LiveMovieDifferent,
                    DuplicateMotionStatus.NotChecked => Strings.Duplicates_LiveMovieNotChecked,
                    _ => "Live Photo."
                });
            }

            return string.Join("\n", lines);
        }
    }

    /// <summary>The small thumbnail from the thumbnail cache (a placeholder until it is decoded, or without one).</summary>
    public ImageSource? Thumbnail => thumbnailPath is { } path ? ThumbnailImageCache.Shared.Get(path, this) : null;

    public bool HasThumbnail => thumbnailPath is not null;

    internal void SetThumbnailPath(string? path)
    {
        if (thumbnailPath != path)
        {
            thumbnailPath = path;
            OnPropertyChanged(nameof(HasThumbnail));
            OnPropertyChanged(nameof(Thumbnail));
        }
    }

    void IThumbnailImageConsumer.OnThumbnailImageReady() => OnPropertyChanged(nameof(Thumbnail));

    void IThumbnailImageConsumer.OnThumbnailImageFailed()
    {
    }

    internal void RaiseGroupDerived()
    {
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(RemoveBlockedReason));
        OnPropertyChanged(nameof(SameFileText));
    }

    private static string ResolvePath(DuplicateCopyView copy, LibraryPaths paths)
    {
        try
        {
            return copy.File.ResolveAbsolutePath(paths);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return copy.RelativePath;
        }
    }
}

/// <summary>
/// One duplicate group: its header (copies, size, Live Photo movies, what is extra), its copies, the copy the person keeps
/// (starting with Pearl's suggestion and why), and whether "Keep selected, remove N…" is possible.
/// </summary>
public sealed class DuplicateGroupViewModel : ObservableObject
{
    private DuplicateCopyViewModel? keeper;
    private bool isFocused;
    private bool isWorking;
    private bool isPicked;
    private bool isExpanded;
    private string? refusalText;

    public DuplicateGroupViewModel(DuplicateGroupView view, LibraryPaths paths)
    {
        View = view;
        Copies = view.Copies.Select(copy => new DuplicateCopyViewModel(this, copy, paths)).ToList();
        var suggested = Copies.FirstOrDefault(copy => copy.IsSuggested && copy.CanBeKept) ?? Copies.FirstOrDefault(copy => copy.CanBeKept);
        SetKeeper(suggested);
    }

    public DuplicateGroupView View { get; }

    public string Sha256 => View.Sha256;

    public IReadOnlyList<DuplicateCopyViewModel> Copies { get; }

    public DuplicateCopyViewModel? Keeper => keeper;

    public string CopiesTitle => PearlText.Plural(Strings.Duplicates_CopiesTitle, Copies.Count);

    public string SizeText => PearlText.Format(Strings.Duplicates_SizeEach, DesktopMetadataFormatter.FormatFileSize(View.FileSize));

    /// <summary>T129: said once over the group: the copies are exact, so the quality is the same.</summary>
    public string SameQualityText => Strings.Duplicates_SameToLastByte;

    /// <summary>Said once for the group (they are the same file): "4032 × 3024 · 3.2 MB · taken 14 September 2024 · iPhone 15 Pro".</summary>
    public string FactsText
    {
        get
        {
            var parts = new List<string>();
            if (View.Copies.FirstOrDefault(copy => copy.Width > 0 && copy.Height > 0) is { } sized)
            {
                parts.Add(DesktopMetadataFormatter.FormatDimensions(sized.Width, sized.Height));
            }

            parts.Add(DesktopMetadataFormatter.FormatFileSize(View.FileSize));
            if (View.Copies.Select(copy => copy.DisplayDateUtc).FirstOrDefault(date => date is not null) is { } taken)
            {
                parts.Add(PearlText.Format(Strings.Duplicates_TakenOn, DesktopMetadataFormatter.FormatDateOnly(taken)));
            }

            if (View.Copies.Select(copy => CameraName.Format(copy.CameraMake, copy.CameraModel)).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) is { } camera)
            {
                parts.Add(camera);
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>The group's one picture (the copy Pearl suggests, else the first that has one).</summary>
    public DuplicateCopyViewModel? PreviewCopy => Copies.FirstOrDefault(copy => copy.IsSuggested && copy.HasThumbnail) ?? Copies.FirstOrDefault(copy => copy.HasThumbnail) ?? Copies.FirstOrDefault();

    public string OnlyExactNote => Strings.Duplicates_OnlyExactNote;

    public bool IsLive => View.Motion != DuplicateGroupMotion.NoMotion;

    public bool IsMotionDifferent => View.Motion == DuplicateGroupMotion.Differs;

    public string? LiveText => View.Motion switch
    {
        DuplicateGroupMotion.AllSame => Strings.Duplicates_LiveMotionIdentical,
        DuplicateGroupMotion.Differs => Strings.Duplicates_LiveMotionDiffers,
        _ => null
    };

    /// <summary>The copies other than the one that stays.</summary>
    public IEnumerable<DuplicateCopyViewModel> Others => Copies.Where(copy => copy != keeper);

    public int ExtraCount => Copies.Count - 1;

    /// <summary>Bytes the extra copies take (photos with their Live Photo movies), with the chosen copy kept.</summary>
    public long ExtraBytes => keeper is null ? View.ReclaimableBytesInOriginals + View.ExtraBytesInLibraryFolders : Others.Sum(copy => copy.Copy.TotalBytes);

    public string ExtraText => PearlText.Plural(Strings.Duplicates_ExtraText, ExtraCount, DesktopMetadataFormatter.FormatFileSize(ExtraBytes));

    /// <summary>
    /// "Keep: it is in the main photo folder and in the album “Sea”": Pearl's suggestion with its reasons in words, from
    /// <c>DuplicateKeepRules</c> (T129); the copies are the same file, so the reasons are only about where and how it is kept.
    /// </summary>
    public string? SuggestionText
    {
        get
        {
            if (SuggestionReasons() is not { } reasons)
            {
                return null;
            }

            var said = reasons.Count == 1 ? reasons[0] : string.Join(", ", reasons.Take(reasons.Count - 1)) + Strings.Duplicates_And + reasons[^1];
            return PearlText.Format(Strings.Duplicates_KeepBecause, said);
        }
    }

    /// <summary>Why Pearl suggests its copy, in words (at most three, the strongest first); null without a suggestion.</summary>
    private List<string>? SuggestionReasons()
    {
        {
            if (Copies.FirstOrDefault(copy => copy.IsSuggested) is not { CanBeKept: true } suggested || Copies.Count < 2)
            {
                return null;
            }

            var reasons = new List<string>();
            foreach (var reason in View.SuggestionReasons)
            {
                switch (reason)
                {
                    case DuplicateKeepReason.OnlyOneCanBeKept:
                        reasons.Add(Strings.Duplicates_WhyOnlyOne);
                        break;
                    case DuplicateKeepReason.WithLiveMovie:
                        reasons.Add(Strings.Duplicates_WhyLiveMovie);
                        break;
                    case DuplicateKeepReason.InAlbumsOrFavorites:
                        if (suggested.Copy.AlbumNames.Count == 1)
                        {
                            reasons.Add(PearlText.Format(Strings.Duplicates_WhyInAlbum, suggested.Copy.AlbumNames[0]));
                        }
                        else if (suggested.Copy.AlbumNames.Count > 1)
                        {
                            reasons.Add(PearlText.Format(Strings.Duplicates_WhyInAlbums, DuplicateCopyViewModel.QuoteNames(suggested.Copy.AlbumNames)));
                        }
                        else if (suggested.Copy.AlbumCount > 0)
                        {
                            reasons.Add(Strings.Duplicates_WhyInSomeAlbums);
                        }

                        if (suggested.IsFavorite)
                        {
                            reasons.Add(Strings.Duplicates_WhyFavorite);
                        }

                        break;
                    case DuplicateKeepReason.InMainPhotoFolder:
                        reasons.Add(suggested.Copy.PlaceKind == DuplicatePlaceKind.PearlOriginals ? Strings.Duplicates_WhyPearlOriginals : Strings.Duplicates_WhyMainFolder);
                        break;
                    case DuplicateKeepReason.OriginalName:
                        reasons.Add(Strings.Duplicates_WhyOriginalName);
                        break;
                    case DuplicateKeepReason.EarliestFileDate:
                        reasons.Add(Strings.Duplicates_WhyEarliest);
                        break;
                    case DuplicateKeepReason.LongestInLibrary:
                        reasons.Add(Strings.Duplicates_WhyFirstInPearl);
                        break;
                }
            }

            if (reasons.Count == 0)
            {
                reasons.Add(Strings.Duplicates_WhyFirstInPearl);
            }

            // At most three reasons: the strongest say enough.
            return reasons.Take(3).ToList();
        }
    }

    // T180: the group as one row of the list ------------------------------------------------------------------------

    /// <summary>The row's file name (the copy that stays, else the group's picture).</summary>
    public string RowName => (keeper ?? PreviewCopy)?.FileName ?? "";

    /// <summary>"×3" on the row's picture.</summary>
    public string RowBadge => "×" + PearlFormat.Number(Copies.Count);

    /// <summary>"3 copies · 8.4 MB extra".</summary>
    public string RowSummary => PearlText.Plural(Strings.Duplicates_RowSummary, Copies.Count, DesktopMetadataFormatter.FormatFileSize(ExtraBytes));

    /// <summary>"Keep: Main photo folder" (the place of the copy that stays).</summary>
    public string RowKeepText => keeper is null ? "" : PearlText.Format(Strings.Duplicates_RowKeep, keeper.PlaceName);

    /// <summary>
    /// Under it, shortly why: Pearl's reasons (as the card says them), "your choice" when the person picked another copy,
    /// or why the group can't be resolved now.
    /// </summary>
    public string RowKeepWhy => KeepSelectedBlockedReason is { } blocked ? blocked
        : keeper is { IsSuggested: true } && SuggestionReasons() is { Count: > 0 } reasons ? string.Join(", ", reasons.Take(2))
        : keeper is { IsSuggested: false } ? Strings.Duplicates_RowYourChoice
        : "";

    /// <summary>"Remove 2".</summary>
    public string RowRemoveText => PearlText.Format(Strings.Duplicates_RowRemove, ExtraCount);

    /// <summary>The places of the copies that go ("Downloads, Telegram Desktop").</summary>
    public string RowRemovePlaces => string.Join(", ", Others.Select(copy => copy.PlaceName).Distinct(StringComparer.CurrentCultureIgnoreCase));

    /// <summary>The row's tick: this group goes with "Remove N copies…" at the bottom. Only a group that can be resolved.</summary>
    public bool IsPicked
    {
        get => isPicked;
        set => SetProperty(ref isPicked, value && CanBePicked);
    }

    public bool CanBePicked => KeepSelectedBlockedReason is null && !isWorking;

    /// <summary>"Change ▾": the copies show under the row, to pick the one that stays (and Keep all, a copy's ⋯).</summary>
    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (SetProperty(ref isExpanded, value))
            {
                OnPropertyChanged(nameof(ExpandText));
            }
        }
    }

    public string ExpandText => isExpanded ? Strings.Duplicates_RowCollapse : Strings.Duplicates_RowChange;

    /// <summary>Why the last removal of many left this group as it was ("A file changed after Pearl checked it…").</summary>
    public string? RefusalText
    {
        get => refusalText;
        internal set
        {
            if (SetProperty(ref refusalText, value))
            {
                OnPropertyChanged(nameof(HasRefusal));
            }
        }
    }

    public bool HasRefusal => refusalText is not null;

    public bool HasSuggestion => SuggestionText is not null;

    /// <summary>"Keep selected, remove N…" (the confirmation follows).</summary>
    public string KeepSelectedText => PearlText.Format(Strings.Duplicates_KeepSelectedRemove, ExtraCount);

    public bool CanKeepSelected => KeepSelectedBlockedReason is null && !isWorking;

    /// <summary>Why "Keep selected, remove N…" is off, said under the copies and in the button's tooltip.</summary>
    public string? KeepSelectedBlockedReason
    {
        get
        {
            if (View.Motion == DuplicateGroupMotion.Differs)
            {
                return Strings.Duplicates_BlockedMoviesDiffer;
            }

            if (View.HasSameFileCopies)
            {
                return Strings.Duplicates_SameFileTwoPaths;
            }

            if (keeper is null)
            {
                return Strings.Duplicates_BlockedNoneReachable;
            }

            if (Others.FirstOrDefault(copy => !copy.Copy.CanRemoveFromPearlOnly) is { } stuck)
            {
                return stuck.Copy.IsBusy
                    ? Strings.Duplicates_WindowsStillMoving
                    : PearlText.Format(Strings.Duplicates_BlockedCopyNotOnPc, stuck.PlaceName);
            }

            return null;
        }
    }

    /// <summary>The line left of the buttons: what to do, or why the main action is off.</summary>
    public string HintText => KeepSelectedBlockedReason ?? Strings.Duplicates_HintClickToKeep;

    public bool IsHintWarning => KeepSelectedBlockedReason is not null;

    /// <summary>The group the ↑/↓ keys are on.</summary>
    public bool IsFocused
    {
        get => isFocused;
        internal set => SetProperty(ref isFocused, value);
    }

    /// <summary>An action on this group is running: its buttons wait.</summary>
    public bool IsWorking
    {
        get => isWorking;
        internal set
        {
            if (SetProperty(ref isWorking, value))
            {
                OnPropertyChanged(nameof(CanKeepSelected));
                OnPropertyChanged(nameof(CanKeepAll));
                OnPropertyChanged(nameof(CanBePicked));
            }
        }
    }

    public bool CanKeepAll => !isWorking;

    /// <summary>
    /// The copy that stays when <paramref name="copy"/> is removed on its own: the chosen copy, or (when the chosen copy is
    /// the one removed) the first other copy that can be kept.
    /// </summary>
    public DuplicateCopyViewModel? KeeperForRemoving(DuplicateCopyViewModel copy)
        => keeper is not null && keeper != copy ? keeper : Copies.FirstOrDefault(other => other != copy && other.CanBeKept);

    /// <summary>The person picks the copy that stays; a copy that can't be kept is refused (its tooltip says why).</summary>
    public bool SelectKeeper(DuplicateCopyViewModel copy)
    {
        if (!Copies.Contains(copy) || !copy.CanBeKept)
        {
            return false;
        }

        SetKeeper(copy);
        return true;
    }

    private void SetKeeper(DuplicateCopyViewModel? copy)
    {
        keeper = copy;
        foreach (var each in Copies)
        {
            each.IsKeeper = each == copy;
            each.RaiseGroupDerived();
        }

        foreach (var name in new[]
                 {
                     nameof(Keeper), nameof(ExtraBytes), nameof(ExtraText), nameof(CanKeepSelected), nameof(KeepSelectedBlockedReason),
                     nameof(HintText), nameof(IsHintWarning), nameof(RowName), nameof(RowSummary), nameof(RowKeepText), nameof(RowKeepWhy),
                     nameof(RowRemovePlaces), nameof(CanBePicked)
                 })
        {
            OnPropertyChanged(name);
        }
    }
}
