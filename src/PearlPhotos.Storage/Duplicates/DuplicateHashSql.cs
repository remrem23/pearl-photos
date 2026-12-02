namespace PearlPhotos.Storage;

/// <summary>
/// SQL rules for exact-duplicate hashes, shared by the background hasher, the duplicates report and the importer.
/// </summary>
/// <remarks>
/// When a hash is current (<see cref="IsCurrent"/>):
/// <list type="bullet">
/// <item>A hash written by a managed import has no fingerprint (<c>source_size</c> NULL). It was computed from the
/// verified staged copy, so it is trusted. If the reconciler later sees that file change (a managed copy in a library
/// folder edited by the user), it pins the row to the file's previous size and time, which makes it stale.</item>
/// <item>A background hash stores the size (<c>assets.file_size</c>) and modification time
/// (<c>assets.source_mtime_ticks</c>; NULL for files in Pearl's own Originals) of the file it read. It is current only
/// while the asset still has that size and time; a changed file is hashed again.</item>
/// </list>
/// </remarks>
public static class DuplicateHashSql
{
    public const string HashType = "SHA256";

    /// <summary>The hash row <paramref name="hash"/> describes the current content of asset <paramref name="asset"/>.</summary>
    public static string IsCurrent(string hash, string asset)
        => $"({hash}.hash_type = '{HashType}' AND ({hash}.source_size IS NULL OR ({hash}.source_size = {asset}.file_size AND {hash}.source_mtime_ticks IS {asset}.source_mtime_ticks)))";

    /// <summary>
    /// Assets that take part in duplicate detection: in the catalog (not in Trash, not deleted, not hidden), present on
    /// disk, not empty, in Pearl's Originals or in an active library folder that is not unavailable. Files in a library
    /// folder also need a recorded modification time (the reconciler records it), so a hash can be tied to it.
    /// Live Photo motion files take part too. Needs <c>assets</c> as <paramref name="asset"/> and a LEFT JOIN of
    /// <c>library_folders</c> as <paramref name="folder"/>.
    /// </summary>
    public static string IsEligible(string asset, string folder)
        => $"""
            {asset}.is_deleted = 0 AND {asset}.deleted_permanently_at_utc IS NULL AND {asset}.is_hidden = 0
            AND {asset}.source_state = 'Present' AND {asset}.file_size > 0
            AND ({asset}.storage_folder_id IS NULL OR {folder}.kind = 'InternalOriginals'
                 OR ({folder}.is_active = 1 AND {folder}.availability <> 'Unavailable' AND {asset}.source_mtime_ticks IS NOT NULL))
            """;

    /// <summary>
    /// Assets shown in duplicate groups: in the catalog (not in Trash, not deleted, not hidden), present, not empty, in
    /// Pearl's Originals or an active library folder (an unreachable folder's copies stay visible, marked offline), and a
    /// visible logical asset (a Live Photo's movie is represented by its photo).
    /// </summary>
    public static string IsGroupMember(string asset, string folder)
        => $"""
            {asset}.is_deleted = 0 AND {asset}.deleted_permanently_at_utc IS NULL AND {asset}.is_hidden = 0
            AND {asset}.source_state = 'Present' AND {asset}.file_size > 0
            AND ({asset}.storage_folder_id IS NULL OR {folder}.kind = 'InternalOriginals'
                 OR ({folder}.is_active = 1 AND {asset}.source_mtime_ticks IS NOT NULL))
            AND {LogicalAssetSql.IsVisible(asset)}
            """;

    /// <summary>The asset is a file Pearl copied into its own Originals folder (not a file in the user's folders).</summary>
    public static string IsManagedOriginal(string asset, string folder)
        => $"({asset}.storage_folder_id IS NULL OR {folder}.kind = 'InternalOriginals')";
}
