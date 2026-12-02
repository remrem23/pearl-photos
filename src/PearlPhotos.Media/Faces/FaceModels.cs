namespace PearlPhotos.Media.Faces;

/// <summary>
/// T205 (D59): People's two models, shipped in <c>Models\Faces</c> beside Pearl's executable: RetinaFace MobileNetV2 finds
/// faces and their five points, SFace makes each face's fingerprint. T192 measured this pair and its thresholds.
/// </summary>
public static class FaceModels
{
    public const string DetectorFile = "retinaface_mv2.onnx";

    public const string RecognizerFile = "face_recognition_sface_2021dec.onnx";

    /// <summary>
    /// The models and the way faces are prepared for them. A photo scanned under another name is scanned again by
    /// "Rescan faces" (the person's answers stay; T205 p. 5).
    /// </summary>
    public const string Version = "retinaface-mv2+sface-2021dec/1024/v1";

    /// <summary>Photos are looked at with their longest side at most this (T192: smaller loses small faces).</summary>
    public const int FrameSize = 1024;

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "Models", "Faces");

    public static bool AreInstalled(string? folder = null)
    {
        folder ??= Folder;
        return File.Exists(Path.Combine(folder, DetectorFile)) && File.Exists(Path.Combine(folder, RecognizerFile));
    }
}

/// <summary>
/// T205: one face found on a photo. The box and the five points are fractions of the upright photo (0..1), so they hold
/// whatever size the photo is shown at; <see cref="SizePixels"/> is the face's height on the 1024-pixel frame it was found
/// on (how much there is to recognise); <see cref="Fingerprint"/> is SFace's 128 numbers, of length 1.
/// </summary>
public sealed record FoundFace(
    float X,
    float Y,
    float Width,
    float Height,
    float[] Points,
    float Score,
    float SizePixels,
    float[] Fingerprint);

/// <summary>
/// T207: a face the person marked by hand: <see cref="Face"/> has the person's box; <see cref="PointsFound"/> says whether
/// its five points were found by a closer look (else they are where a face's usually are in such a box).
/// </summary>
public sealed record RegionFace(FoundFace Face, bool PointsFound);

/// <summary>T205: finds the faces of an upright photo and makes their fingerprints.</summary>
public interface IFaceAnalyzer : IDisposable
{
    IReadOnlyList<FoundFace> Analyze(StillPixels photo, CancellationToken cancellationToken = default);

    /// <summary>
    /// T207: the fingerprint of the face in a box the person drew (fractions of the photo). Null when the box is empty
    /// (no size).
    /// </summary>
    RegionFace? AnalyzeRegion(StillPixels photo, float x, float y, float width, float height, CancellationToken cancellationToken = default);
}
