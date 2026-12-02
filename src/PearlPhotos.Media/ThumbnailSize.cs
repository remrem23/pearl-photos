namespace PearlPhotos.Media;

public enum ThumbnailSize
{
    Small,
    Medium
}

public static class ThumbnailDimensions
{
    public const int SmallMaxDimension = 256;
    public const int MediumMaxDimension = 768;

    public static int GetMaxDimension(ThumbnailSize size)
        => size switch
        {
            ThumbnailSize.Small => SmallMaxDimension,
            ThumbnailSize.Medium => MediumMaxDimension,
            _ => throw new ArgumentOutOfRangeException(nameof(size), size, "Unsupported thumbnail size.")
        };
}
