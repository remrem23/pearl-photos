namespace PearlPhotos.Core;

/// <summary>
/// Stable job type names stored in the local jobs table.
/// </summary>
public static class JobTypes
{
    /// <summary>
    /// Retired: thumbnails are made by the thumbnail service from <c>thumbnail_status</c>, not by jobs. The name
    /// stays only so old rows can be recognised; new jobs of this type are refused (see migration 011).
    /// </summary>
    public const string GenerateSmallThumbnail = "GenerateSmallThumbnail";

    /// <summary>Retired, see <see cref="GenerateSmallThumbnail"/>.</summary>
    public const string GenerateMediumThumbnail = "GenerateMediumThumbnail";

    public const string ExtractMetadata = "ExtractMetadata";
    public const string PairLivePhoto = "PairLivePhoto";

    public static bool IsKnown(string jobType)
        => string.Equals(jobType, ExtractMetadata, StringComparison.Ordinal)
            || string.Equals(jobType, PairLivePhoto, StringComparison.Ordinal);

    public static bool IsRetired(string jobType)
        => string.Equals(jobType, GenerateSmallThumbnail, StringComparison.Ordinal)
            || string.Equals(jobType, GenerateMediumThumbnail, StringComparison.Ordinal);
}
