namespace PearlPhotos.Import;

/// <summary>
/// Where an iPhone keeps its photos as Windows shows them (T72): DCIM with 1nnAPPLE folders inside (the iPhone 5c on
/// iOS 10), or month folders such as "202409__" right under Internal Storage with no DCIM at all (the iPhone XS on
/// iOS 18; "201906_a" on the iPhone 15 Pro with iOS 27). Counts and messages that looked for DCIM only saw nothing on iOS 18.
/// </summary>
public static class IPhonePhotoFolders
{
    /// <summary>How counts of these objects are labelled.</summary>
    public const string Label = "photo folder (DCIM, YYYYMM__ or YYYYMM_a)";

    public static bool IsPhotoFolderName(string? name)
        => name is not null && (name.Equals("DCIM", StringComparison.OrdinalIgnoreCase) || IsMonthFolder(name));

    /// <summary>
    /// A folder that holds the photos themselves: a month folder, or a DCIM folder such as "100APPLE" or "101CLOUD" (three
    /// digits and five capitals). A scan knows such a folder by its name, without reading a file in it (T73b).
    /// </summary>
    public static bool IsLeafFolderName(string? name)
        => name is not null
           && (IsMonthFolder(name)
               || (name.Length == 8 && name.AsSpan(0, 3).IndexOfAnyExceptInRange('0', '9') < 0 && name.AsSpan(3).IndexOfAnyExceptInRange('A', 'Z') < 0));

    /// <summary>The object is one of those folders or lies inside one.</summary>
    public static bool Contains(string? name, string? virtualPath)
        => IsPhotoFolderName(name)
           || (virtualPath?.Split('/', '\\').Any(IsPhotoFolderName) ?? false);

    /// <summary>"202409__" on iOS 18; "201906_a" on iOS 27 (iPhone 15 Pro, T73a): six digits, "_", then "_" or a letter.</summary>
    public static bool IsMonthFolder(string name)
        => name.Length == 8
           && name.AsSpan(0, 6).IndexOfAnyExceptInRange('0', '9') < 0
           && name[6] == '_'
           && (name[7] == '_' || char.IsAsciiLetterLower(name[7]));
}
