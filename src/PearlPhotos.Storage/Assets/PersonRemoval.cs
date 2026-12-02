namespace PearlPhotos.Storage;

/// <summary>
/// T198: <c>assets.removed_by_person</c>, how the person removed a record's file through Pearl (null: they did not). Such a
/// record is not "missing": "Missing items", the folder counts of Library health and its reports leave it out, while it
/// stays hidden like any record without a file. Cleared when the file is back in its place (the folder check finds it
/// again, with its favorites and albums).
/// <para>
/// Records in Pearl Trash (<c>is_deleted = 1</c>) are the person's choice as well: they are never "missing" either; Library
/// health tells of Trash items without a file under Trash.
/// </para>
/// </summary>
public static class PersonRemoval
{
    /// <summary>"Duplicates" moved the copy's file to the Windows Recycle Bin.</summary>
    public const string DuplicateRecycleBin = "DuplicateRecycleBin";

    /// <summary>SQL: the record <paramref name="alias"/> may count as missing (not removed by the person, not in Pearl Trash).</summary>
    public static string MayBeMissing(string alias) => $"{alias}.removed_by_person IS NULL AND {alias}.is_deleted = 0";
}
