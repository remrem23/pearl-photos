using System.IO;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>What the viewers and the tiles say about a video format Windows cannot play or show here (T99).</summary>
public static class VideoFormats
{
    /// <summary>The format's short name for people: "WEBM", "VOB", "MOV".</summary>
    public static string Name(string? fileName)
    {
        var extension = Path.GetExtension(fileName ?? "").TrimStart('.').ToUpperInvariant();
        return extension.Length > 0 ? extension : Strings.Media_UnknownVideoFormat;
    }

    /// <summary>
    /// T11: Windows N (and KN) editions come without Media Foundation until the Media Feature Pack is installed: no
    /// video plays at all, and the HEVC extension would not help. Tests replace the check.
    /// </summary>
    public static Func<bool> HasMediaFoundation { get; set; } =
        () => File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mfplat.dll"));

    public static string MediaFeaturePackMessage => Strings.Media_FeaturePackMissing;

    /// <summary>The heading over <see cref="FailureMessage"/>.</summary>
    public static string FailureTitle(string? fileName)
        => !HasMediaFoundation() || IsHevcFamily(fileName) ? Strings.Media_WindowsCannotPlayVideo : Strings.Media_VideoCannotPlayHere;

    /// <summary>
    /// The sentence under the heading. For an iPhone movie the missing piece is HEVC, which the owner
    /// already knows from earlier versions. For the other formats Pearl names the format and suggests nothing to install:
    /// either this PC has no decoder for it (WebM without VP9, MPEG-2 without its extension), or the player the viewer uses
    /// does not take the format although Windows decodes it (VOB and WebM, measured in T99); another program may play it.
    /// </summary>
    public static string FailureMessage(string? fileName)
        => !HasMediaFoundation()
            ? MediaFeaturePackMessage
            : IsHevcFamily(fileName)
            ? Strings.Media_InstallHevc
            : PearlText.Format(Strings.Media_FormatCannotPlay, Name(fileName));

    private static bool IsHevcFamily(string? fileName)
        => Path.GetExtension(fileName ?? "").ToLowerInvariant() is ".mov" or ".mp4" or ".m4v" or ".hevc";
}
