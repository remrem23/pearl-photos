namespace PearlPhotos.Storage;

/// <summary>SQL about which folder a record belongs to (T126).</summary>
public static class LibraryFolderSql
{
    /// <summary>
    /// SQL condition: the asset <paramref name="alias"/> belongs to a folder that is in the library now (or to Pearl
    /// Originals). The library's size, its counts and the background work count only these: a removed folder's records
    /// are gone since T126, and older ones are cleaned when the library opens; this keeps the numbers right meanwhile.
    /// </summary>
    public static string InActiveFolder(string alias)
        => $"({alias}.storage_folder_id IS NULL OR {alias}.storage_folder_id = 'internal-originals' OR EXISTS (SELECT 1 FROM library_folders lf_active WHERE lf_active.id = {alias}.storage_folder_id AND lf_active.is_active = 1))";
}
