namespace PearlPhotos.Storage;

public enum DuplicateCopyLocation
{
    /// <summary>A copy Pearl made into its own Originals folder.</summary>
    PearlOriginals,

    /// <summary>A file in one of the user's library folders, indexed in place.</summary>
    LibraryFolder
}

/// <summary>A copy's Live Photo movie compared with the movie of the suggested (or chosen) copy to keep.</summary>
public enum DuplicateMotionStatus
{
    /// <summary>Neither this copy nor the kept copy has a Live Photo movie.</summary>
    NoMotion,

    /// <summary>Both have a movie and the movies are byte-identical (same current SHA-256).</summary>
    SameAsKeeper,

    /// <summary>Only one of them has a movie, or the movies differ.</summary>
    Different,

    /// <summary>Both have a movie of the same size, but at least one is not hashed yet.</summary>
    NotChecked
}

public enum DuplicateGroupMotion
{
    NoMotion,
    AllSame,

    /// <summary>The copies' movies differ, are missing on some copies or are not checked yet: no "keep one, remove the rest".</summary>
    Differs
}

/// <summary>What kind of place a copy is in, in a person's words (T129).</summary>
public enum DuplicatePlaceKind
{
    /// <summary>A folder of the person's photos (a library folder that is not one of the places below).</summary>
    PhotoFolder,

    /// <summary>Pearl's own folder in the library (copies made by imports).</summary>
    PearlOriginals,

    Downloads,
    Desktop,

    /// <summary>A temporary folder (%TEMP%, "…\Temp\…").</summary>
    Temporary
}

/// <summary>Why Pearl suggests keeping a copy (T129), the strongest first; see DuplicateKeepRules.</summary>
public enum DuplicateKeepReason
{
    /// <summary>The others can't be kept (their folder is unreachable or the file is not on this PC).</summary>
    OnlyOneCanBeKept,

    /// <summary>It has its Live Photo movie and another copy does not.</summary>
    WithLiveMovie,

    InAlbumsOrFavorites,

    /// <summary>In the main photo folder, the others in Downloads, on the Desktop or in a temporary folder.</summary>
    InMainPhotoFolder,

    /// <summary>Its name is the original one; another copy's is "… - Copy", "(1)"…</summary>
    OriginalName,

    EarliestFileDate,
    LongestInLibrary
}

public enum DuplicateGroupSort
{
    /// <summary>Most space taken by the extra copies first.</summary>
    MostSpace,
    MostCopies,

    /// <summary>Newest photo (display date) first.</summary>
    Newest
}

public enum DuplicateGroupFilter
{
    All,

    /// <summary>Groups with at least one copy in Pearl Originals.</summary>
    HasPearlOriginalsCopy,

    /// <summary>Groups whose copies are all in the user's library folders.</summary>
    OnlyLibraryFolders
}

public sealed record DuplicateGroupQuery(
    DuplicateGroupSort Sort = DuplicateGroupSort.MostSpace,
    DuplicateGroupFilter Filter = DuplicateGroupFilter.All,
    int Offset = 0,
    int Limit = 100,
    bool IncludeDismissed = false);

/// <summary>
/// One copy of a duplicate group. Catalog facts come from <see cref="DuplicateGroupStore"/>; the file facts
/// (<see cref="FileExists"/>, <see cref="IsCloudOnly"/>, Recycle Bin) and the comparison with the copy to keep are filled
/// in by the duplicate service, which checks the disk.
/// </summary>
public sealed record DuplicateCopyView(
    string AssetId,
    DuplicateCopyLocation Location,
    string? FolderId,
    string? FolderDisplayName,
    string? FolderRootPath,
    string LibraryPath,
    string RelativePath,
    long FileSize,
    long? SourceMtimeTicks,
    DateTimeOffset? DisplayDateUtc,
    DateTimeOffset ImportedAtUtc,
    bool IsFavorite,
    int AlbumCount,
    string? MotionAssetId,
    long? MotionFileSize,
    string? MotionSha256,
    bool IsRootAvailable)
{
    /// <summary>Where the Live Photo movie is (null without a movie on disk).</summary>
    public DuplicateFileLocation? Motion { get; init; }

    /// <summary>The albums the copy is in, by name (T129).</summary>
    public IReadOnlyList<string> AlbumNames { get; init; } = [];

    /// <summary>The picture's size in pixels, when known.</summary>
    public int? Width { get; init; }

    public int? Height { get; init; }

    public string? CameraMake { get; init; }

    public string? CameraModel { get; init; }

    /// <summary>The copy is in the folder imports copy into (Settings → Library → Used for imports).</summary>
    public bool IsInImportFolder { get; init; }

    /// <summary>What kind of place the copy is in (filled in by the duplicate service).</summary>
    public DuplicatePlaceKind PlaceKind { get; init; } = DuplicatePlaceKind.PhotoFolder;

    /// <summary>The file's dates on disk (filled in by the duplicate service when it looks at the file).</summary>
    public DateTimeOffset? FileCreatedUtc { get; init; }

    public DateTimeOffset? FileModifiedUtc { get; init; }

    /// <summary>The photo file: Pearl Originals (under the library) or a library folder root plus relative path.</summary>
    public DuplicateFileLocation File => new(LibraryPath, FolderRootPath, Location == DuplicateCopyLocation.LibraryFolder ? RelativePath : null, Location == DuplicateCopyLocation.PearlOriginals, SourceMtimeTicks, FileSize);

    /// <summary>A Live Photo (complete pair): the photo and its hidden movie move together.</summary>
    public bool IsLivePhoto => MotionAssetId is not null;

    /// <summary>Size of the photo plus its Live Photo movie.</summary>
    public long TotalBytes => FileSize + (MotionFileSize ?? 0);

    public bool? FileExists { get; init; }

    /// <summary>Cloud-only placeholder (OneDrive "files on demand"): reading it would download it.</summary>
    public bool? IsCloudOnly { get; init; }

    public DuplicateMotionStatus MotionStatus { get; init; } = DuplicateMotionStatus.NoMotion;

    /// <summary>
    /// A move to the Windows Recycle Bin that involves this copy did not finish in time and Windows may still be working
    /// on it: the copy can be neither kept nor removed until it has finished.
    /// </summary>
    public bool IsBusy { get; init; }

    /// <summary>The copy can be the one that stays: its folder is reachable, its file is on this PC, and it is not busy.</summary>
    public bool CanBeKept => IsRootAvailable && FileExists == true && IsCloudOnly != true && !IsBusy;

    /// <summary>The file's physical identity (volume and file id) when it could be read; compare with <see cref="PearlPhotos.Core.FileIdentity.SameFile"/>.</summary>
    public PearlPhotos.Core.FileIdentity? FileIdentity { get; init; }

    /// <summary>
    /// Another copy in the group is this very file reached by another path (a <c>subst</c> letter, a network share, a
    /// junction or symbolic link, a mount point). It is not a duplicate: removing it would remove the other copy too.
    /// </summary>
    public string? SameFileAsAssetId { get; init; }

    public bool IsSameFileAsAnotherCopy => SameFileAsAssetId is not null;

    /// <summary>
    /// "Remove from Pearl only" is possible: its folder is reachable, it is not another path to a copy in the group, and the
    /// file is on this PC or, for a copy in the user's library folder, only in the cloud (not read; the file is not touched).
    /// A cloud-only copy in Pearl Originals is not offered: deleting it later from Pearl Trash would delete a managed file
    /// whose content was never checked.
    /// </summary>
    public bool CanRemoveFromPearlOnly => IsRootAvailable && !IsSameFileAsAnotherCopy && !IsBusy
        && (CanBeKept || (IsCloudOnly == true && Location == DuplicateCopyLocation.LibraryFolder));

    /// <summary>"Move to the Windows Recycle Bin" is possible for this copy (a library-folder file on a volume with one).</summary>
    public bool CanUseWindowsRecycleBin { get; init; }

    /// <summary>Why the Windows Recycle Bin cannot be used for this copy, in words for the screen.</summary>
    public string? WindowsRecycleBinUnavailableReason { get; init; }
}

/// <summary>Where one file of a copy lives, enough to find it on disk.</summary>
public sealed record DuplicateFileLocation(
    string LibraryPath,
    string? FolderRootPath,
    string? RelativePathWithinFolder,
    bool IsPearlOriginal,
    long? SourceMtimeTicks,
    long FileSize)
{
    /// <summary>Same resolution as <see cref="PearlPhotos.Core.AssetOriginalPathResolver.ResolveAbsolutePath"/>.</summary>
    public string ResolveAbsolutePath(PearlPhotos.Core.LibraryPaths paths)
        => !string.IsNullOrWhiteSpace(FolderRootPath) && !string.IsNullOrWhiteSpace(RelativePathWithinFolder)
            ? PearlPhotos.Core.AssetOriginalPathResolver.ResolveInsideDirectory(PearlPhotos.Core.AssetOriginalPathResolver.ResolveStorageRoot(paths, FolderRootPath), RelativePathWithinFolder)
            : PearlPhotos.Core.AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, LibraryPath);

    /// <summary>The library folder root this file is in, or null for Pearl Originals.</summary>
    public string? ResolveRoot(PearlPhotos.Core.LibraryPaths paths)
        => IsPearlOriginal || string.IsNullOrWhiteSpace(FolderRootPath) ? null : PearlPhotos.Core.AssetOriginalPathResolver.ResolveStorageRoot(paths, FolderRootPath);
}

public sealed record DuplicateGroupView(
    string Sha256,
    long FileSize,
    DateTimeOffset? NewestDisplayDateUtc,
    bool IsDismissed,
    IReadOnlyList<DuplicateCopyView> Copies)
{
    public int CopyCount => Copies.Count;

    /// <summary>The copy Pearl suggests keeping (only a suggestion; the person decides).</summary>
    public string? SuggestedKeeperId { get; init; }

    /// <summary>Why that copy, the strongest reason first (T129).</summary>
    public IReadOnlyList<DuplicateKeepReason> SuggestionReasons { get; init; } = [];

    public DuplicateGroupMotion Motion { get; init; } = DuplicateGroupMotion.NoMotion;

    /// <summary>A copy is offline (folder unreachable, file missing or cloud-only): visible, but it cannot be kept.</summary>
    public bool HasOfflineCopy => Copies.Any(copy => !copy.CanBeKept);

    /// <summary>Two of the copies are one file reached by two paths (see <see cref="DuplicateCopyView.SameFileAsAssetId"/>).</summary>
    public bool HasSameFileCopies => Copies.Any(copy => copy.IsSameFileAsAnotherCopy);

    /// <summary>"Keep one, remove the others" is allowed for the whole group (movies identical, no copy is another path to another).</summary>
    public bool CanKeepOneRemoveOthers => Motion != DuplicateGroupMotion.Differs && !HasSameFileCopies && Copies.Any(copy => copy.CanBeKept);

    /// <summary>Space Pearl frees (after "delete permanently" in Pearl Trash) by removing the extra copies in Pearl Originals.</summary>
    public long ReclaimableBytesInOriginals { get; init; }

    /// <summary>Space the extra copies in the user's folders take; freed only if they go to the Windows Recycle Bin and it is emptied.</summary>
    public long ExtraBytesInLibraryFolders { get; init; }
}

public sealed record DuplicateGroupPage(int TotalGroups, int Offset, IReadOnlyList<DuplicateGroupView> Groups);
