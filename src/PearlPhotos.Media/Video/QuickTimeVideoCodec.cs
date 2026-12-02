using System.Text;

namespace PearlPhotos.Media;

/// <summary>
/// Reads the codec of the first video track of a QuickTime/MP4 file from its sample description
/// (for example <c>hvc1</c> for HEVC or <c>avc1</c> for H.264). Read-only; used by diagnostics.
/// </summary>
public static class QuickTimeVideoCodec
{
    /// <summary>The four-character code of the first video track, or null when the file has no readable movie header.</summary>
    public static string? TryRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var moov = AppleLivePhotoMetadataReader.ReadTopLevelAtom(stream, "moov");
            return moov is null ? null : TryRead(moov);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    internal static string? TryRead(byte[] moov)
    {
        string? codec = null;
        AppleLivePhotoMetadataReader.WalkAtoms(moov, 0, moov.Length, (type, start, length) =>
        {
            if (codec is not null || type != "trak")
            {
                return;
            }

            var isVideo = false;
            string? entry = null;
            AppleLivePhotoMetadataReader.WalkAtoms(moov, start, start + length, (childType, childStart, childLength) =>
            {
                if (childType == "hdlr" && childLength >= 12)
                {
                    isVideo |= Encoding.ASCII.GetString(moov, childStart + 8, 4) == "vide";
                }
                else if (childType == "stsd" && childLength >= 16 && entry is null)
                {
                    // version/flags (4), entry count (4), then the first sample entry: size (4), format (4).
                    entry = Encoding.ASCII.GetString(moov, childStart + 12, 4);
                }
            });

            if (isVideo)
            {
                codec = entry;
            }
        });

        return codec;
    }
}
