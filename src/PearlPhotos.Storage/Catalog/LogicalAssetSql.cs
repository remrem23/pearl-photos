namespace PearlPhotos.Storage;

/// <summary>
/// The one definition of a user-visible (logical) asset. A Live Photo is one logical asset: its still photo.
/// The paired movie stays in the catalog as a component of that photo (linked by a <c>live_photos</c> row with
/// status Complete) and is left out of every user-facing list, count, album, favorite, search, timeline and
/// Trash view. Writes that name a component (favorite, album) are redirected to the logical asset.
/// </summary>
public static class LogicalAssetSql
{
    /// <summary>SQL condition: the asset row <paramref name="alias"/> is not the movie of a complete Live Photo.</summary>
    public static string IsVisible(string alias) => IsVisibleId($"{alias}.id");

    /// <summary>
    /// SQL condition: the asset id expression <paramref name="idExpression"/> is not a Live Photo movie, nor (T100) a part
    /// of a DVD movie other than its first (the movie's tile stands for the whole recording).
    /// </summary>
    public static string IsVisibleId(string idExpression)
        => $"NOT EXISTS (SELECT 1 FROM live_photos lp_component WHERE lp_component.motion_asset_id = {idExpression} AND lp_component.status = 'Complete')"
           + $" AND NOT EXISTS (SELECT 1 FROM dvd_movie_parts dvd_part WHERE dvd_part.part_asset_id = {idExpression})";

    /// <summary>
    /// SQL expression: the date an item is sorted and grouped by. The capture date once metadata is known; until
    /// then, for files indexed in place, the file's own date (a 2020 photo stays in 2020 while its metadata is
    /// still being read); the date it was added to the library only as the last resort.
    /// </summary>
    public static string DisplayDate(string alias)
        => $"COALESCE({alias}.taken_at_utc, CASE WHEN {alias}.library_path LIKE 'LibraryFolders/%' THEN {alias}.modified_at_utc END, {alias}.imported_at_utc)";

    /// <summary>
    /// The same expression without a table alias, as used by the display-order index (migration 013). SQLite uses an
    /// expression index only when the query repeats the indexed expression exactly, so both come from here.
    /// </summary>
    public static string DisplayDateColumn
        => "COALESCE(taken_at_utc, CASE WHEN library_path LIKE 'LibraryFolders/%' THEN modified_at_utc END, imported_at_utc)";

    /// <summary>
    /// SQL expression: the logical asset id for the id in <paramref name="parameter"/> (the photo for a Live
    /// Photo movie; the id itself otherwise).
    /// </summary>
    public static string LogicalId(string parameter)
        => $"COALESCE((SELECT lp_logical.still_asset_id FROM live_photos lp_logical WHERE lp_logical.motion_asset_id = {parameter} AND lp_logical.status = 'Complete' AND lp_logical.still_asset_id IS NOT NULL LIMIT 1), "
           + $"(SELECT dvd_logical.movie_asset_id FROM dvd_movie_parts dvd_logical WHERE dvd_logical.part_asset_id = {parameter}), {parameter})";
}
