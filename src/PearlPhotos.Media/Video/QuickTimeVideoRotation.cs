using System.Buffers.Binary;
using System.Text;

namespace PearlPhotos.Media;

/// <summary>
/// Reads the display rotation of a QuickTime/MP4 video track from its track header matrix. iPhone movies store
/// landscape frames with a 90 degree matrix; players that ignore the matrix show them sideways. Read-only.
/// </summary>
public static class QuickTimeVideoRotation
{
    /// <summary>Clockwise rotation in degrees (0, 90, 180 or 270); 0 when unknown or unreadable.</summary>
    public static int ReadRotationDegrees(string path) => TryReadRotationDegrees(path) ?? 0;

    /// <summary>
    /// Clockwise rotation of the first video track, or null when the file is not an ISO base media / QuickTime
    /// file with a readable video track header (then another source, such as the decoder, may know better).
    /// </summary>
    public static int? TryReadRotationDegrees(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var moov = AppleLivePhotoMetadataReader.ReadTopLevelAtom(stream, "moov");
            return moov is null ? null : TryReadRotationDegrees(moov);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    internal static int ReadRotationDegrees(byte[] moov) => TryReadRotationDegrees(moov) ?? 0;

    internal static int? TryReadRotationDegrees(byte[] moov)
    {
        int? rotation = null;
        var found = false;
        AppleLivePhotoMetadataReader.WalkAtoms(moov, 0, moov.Length, (type, start, length) =>
        {
            if (found || type != "trak")
            {
                return;
            }

            int? trackRotation = null;
            var isVideo = false;
            AppleLivePhotoMetadataReader.WalkAtoms(moov, start, start + length, (childType, childStart, childLength) =>
            {
                if (childType == "tkhd")
                {
                    trackRotation = ReadMatrixRotation(moov.AsSpan(childStart, childLength));
                }
                else if (childType == "hdlr" && childLength >= 12)
                {
                    isVideo |= Encoding.ASCII.GetString(moov, childStart + 8, 4) == "vide";
                }
            });

            if (isVideo && trackRotation is not null)
            {
                rotation = trackRotation.Value;
                found = true;
            }
        });

        return rotation;
    }

    private static int? ReadMatrixRotation(ReadOnlySpan<byte> tkhd)
    {
        if (tkhd.Length < 1)
        {
            return null;
        }

        var matrixOffset = tkhd[0] == 1 ? 52 : 40;
        if (tkhd.Length < matrixOffset + 20)
        {
            return null;
        }

        // Matrix [a b u; c d v; x y w], a/b/c/d in 16.16 fixed point.
        var a = BinaryPrimitives.ReadInt32BigEndian(tkhd[matrixOffset..]) / 65536.0;
        var b = BinaryPrimitives.ReadInt32BigEndian(tkhd[(matrixOffset + 4)..]) / 65536.0;
        if (Math.Abs(a) < 1e-9 && Math.Abs(b) < 1e-9)
        {
            return 0;
        }

        var degrees = (int)Math.Round(Math.Atan2(b, a) * 180 / Math.PI);
        degrees = ((degrees % 360) + 360) % 360;
        return (int)(Math.Round(degrees / 90.0) * 90) % 360;
    }
}
