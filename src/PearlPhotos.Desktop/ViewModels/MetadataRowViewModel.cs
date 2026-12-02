namespace PearlPhotos.Desktop;

public sealed record MetadataRowViewModel(string Label, string Value, string IconKey)
{
    /// <summary>The icon in front of the row (details panel and viewer info panel).</summary>
    public PearlIconKind Icon => IconFor(IconKey);

    public bool IsLocation => IconKey == "location";

    public static PearlIconKind IconFor(string? iconKey) => iconKey switch
    {
        "camera" => PearlIconKind.Camera,
        "lens" => PearlIconKind.Lens,
        "resolution" => PearlIconKind.Resolution,
        "filetype" => PearlIconKind.FileImage,
        "filesize" => PearlIconKind.Drive,
        "iso" => PearlIconKind.Iso,
        "aperture" => PearlIconKind.Exposure,
        "shutter" => PearlIconKind.Timer,
        "focal" => PearlIconKind.FocalLength,
        "location" => PearlIconKind.Places,
        _ => PearlIconKind.Info
    };
}
