namespace PearlPhotos.Desktop;

/// <summary>
/// How far the duplicate check is: the files that can have an exact copy (their size matches another file's) and how
/// many of them have a current SHA-256.
/// </summary>
public sealed record DuplicateCheckStatus(int Candidates, int Hashed)
{
    public int Pending => Math.Max(0, Candidates - Hashed);

    public bool IsComplete => Pending == 0;
}

/// <summary>
/// The Duplicates screen's summary over all groups that are not kept ("Keep all"), from the catalog only (no file is
/// read). The extra copies are the copies other than the one Pearl would suggest keeping.
/// </summary>
public sealed record DuplicateSummary(
    int Groups,
    int ExtraCopies,
    long ExtraBytesInOriginals,
    long ExtraBytesInLibraryFolders,
    int GroupsWithPearlCopy,
    int GroupsOnlyInLibraryFolders)
{
    public static DuplicateSummary Empty { get; } = new(0, 0, 0, 0, 0, 0);

    public long ExtraBytes => ExtraBytesInOriginals + ExtraBytesInLibraryFolders;
}
