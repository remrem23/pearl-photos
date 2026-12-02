namespace PearlPhotos.Core;

/// <summary>
/// Metadata source names stored in SQLite.
/// </summary>
public static class MetadataSources
{
    public const string ExifTool = "ExifTool";
    public const string Magick = "BuiltInExif";
    public const string Fallback = "Fallback";
    public const string Unknown = "Unknown";
}
