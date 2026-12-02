namespace PearlPhotos.Desktop;

public static class LibraryDisplayModes
{
    public const string LargeGrid = nameof(LargeGrid);
    public const string CompactGrid = nameof(CompactGrid);
    public const string List = nameof(List);

    public static bool IsValid(string? value)
        => value is LargeGrid or CompactGrid or List;
}
