namespace PearlPhotos.Media;

/// <summary>
/// Configuration for an external ExifTool executable.
/// </summary>
public sealed record ExifToolOptions(
    string? ExecutablePath = null,
    int TimeoutSeconds = 30,
    bool Enabled = true)
{
    public const string EnvironmentVariableName = "PEARL_EXIFTOOL_PATH";
}

