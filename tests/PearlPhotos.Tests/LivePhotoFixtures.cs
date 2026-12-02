using System.Text;
using ImageMagick;

namespace PearlPhotos.Tests;

/// <summary>
/// Apple-style Live Photo test files. The still carries the Apple MakerNote ContentIdentifier (tag 0x0011) and
/// EXIF capture time; the movie carries com.apple.quicktime.content.identifier, a creation date and the
/// still-image-time marker, like the iPhone files found in the user's library audit.
/// </summary>
internal static class LivePhotoFixtures
{
    public const string FixtureIdentifier = "4F2A9C1E-1B7D-4E55-9C1A-0D2B7E6A9F31";

    public static string NewIdentifier() => Guid.NewGuid().ToString("D").ToUpperInvariant();

    /// <summary>Still image with an Apple MakerNote; capture time matches the motion fixtures (14:03:12 +02:00).</summary>
    public static void CreateStill(string path, string? contentIdentifier, string captureTime = "2021:01:09 14:03:12", string? offset = "+02:00", ushort? orientation = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var image = new MagickImage(MagickColors.SkyBlue, 640, 480);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, "Apple");
        exif.SetValue(ExifTag.Model, "iPhone XS");
        exif.SetValue(ExifTag.DateTimeOriginal, captureTime);
        if (offset is not null)
        {
            exif.SetValue(ExifTag.OffsetTimeOriginal, offset);
        }

        if (orientation is not null)
        {
            exif.SetValue(ExifTag.Orientation, orientation.Value);
        }

        if (contentIdentifier is not null)
        {
            exif.SetValue(ExifTag.MakerNote, AppleMakerNote(contentIdentifier));
        }

        image.SetProfile(exif);
        if (orientation is not null)
        {
            // ImageMagick writes the image's own orientation into EXIF on save.
            image.Orientation = (OrientationType)orientation.Value;
        }

        image.Write(path, MagickFormat.Jpeg);
    }

    /// <summary>Live Photo movie (H.264, 2 s). A null identifier gives a movie with only the still-image-time marker.</summary>
    public static void CreateMotion(string path, string? contentIdentifier)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (contentIdentifier is null)
        {
            File.Copy(Fixture("live-motion-no-identifier.mov"), path, overwrite: true);
            return;
        }

        // The identifier is stored as plain ASCII of fixed length, so a copy can carry another identifier.
        var bytes = File.ReadAllBytes(Fixture("live-motion.mov"));
        var from = Encoding.ASCII.GetBytes(FixtureIdentifier);
        var to = Encoding.ASCII.GetBytes(contentIdentifier);
        var index = bytes.AsSpan().IndexOf(from);
        to.CopyTo(bytes, index);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>A regular video without any Live Photo markers.</summary>
    public static void CreatePlainVideo(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Video", "black-start-h264.mp4"), path, overwrite: true);
    }

    /// <summary>
    /// A regular iPhone video as iOS 13+ writes it (seen in the user's library): HEVC video track, creation date,
    /// make and model, and <c>com.apple.quicktime.live-photo-info</c> in a timed metadata track, but no
    /// still-image-time marker and no content identifier. Only the movie header is written; there are no frames.
    /// </summary>
    public static void CreateRegularIPhoneVideo(string path, double seconds = 4, string creationDate = "2021-01-09T14:03:12+0200")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var created = (uint)(new DateTime(2021, 1, 9, 12, 3, 12, DateTimeKind.Utc) - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        var matrix = Concat(U32(0x00010000), U32(0), U32(0), U32(0), U32(0x00010000), U32(0), U32(0), U32(0), U32(0x40000000));
        var mvhd = Box("mvhd", U32(0), U32(created), U32(created), U32(600), U32((uint)(seconds * 600)), U32(0x00010000), U16(0x0100), new byte[10], matrix, new byte[24], U32(3));

        byte[] Track(string handler, byte[] sampleEntry)
            => Box("trak", Box("mdia",
                Box("hdlr", U32(0), Ascii("mhlr"), Ascii(handler), new byte[12], [0]),
                Box("minf", Box("stbl", Box("stsd", U32(0), U32(1), sampleEntry)))));

        var video = Track("vide", Box("hvc1", new byte[6], U16(1), new byte[70]));
        var liveInfoKey = Box(U32(1), Box("keyd", Ascii("mdta"), Ascii("com.apple.quicktime.live-photo-info")));
        var timedMetadata = Track("meta", Box("mebx", new byte[6], U16(1), Box("keys", liveInfoKey)));

        var keys = new[] { ("com.apple.quicktime.creationdate", creationDate), ("com.apple.quicktime.make", "Apple"), ("com.apple.quicktime.model", "iPhone XS") };
        var meta = Box("meta",
            Box("hdlr", U32(0), U32(0), Ascii("mdta"), new byte[12], [0]),
            Box("keys", U32(0), U32((uint)keys.Length), Concat(keys.Select(key => Box("mdta", Ascii(key.Item1))).ToArray())),
            Box("ilst", Concat(keys.Select((key, index) => Box(U32((uint)index + 1), Box("data", U32(1), U32(0), Encoding.UTF8.GetBytes(key.Item2)))).ToArray())));

        File.WriteAllBytes(path, Concat(
            Box("ftyp", Ascii("qt  "), U32(0), Ascii("qt  ")),
            Box("mdat"),
            Box("moov", mvhd, video, timedMetadata, meta)));
    }

    public static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "LivePhoto", name);

    private static byte[] Box(string type, params byte[][] body) => Box(Ascii(type), body);

    private static byte[] Box(byte[] type, params byte[][] body)
    {
        var content = Concat(body);
        return Concat(U32((uint)(8 + content.Length)), type, content);
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] U16(ushort value) => [(byte)(value >> 8), (byte)value];

    private static byte[] U32(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(part => part).ToArray();

    internal static byte[] AppleMakerNote(string contentIdentifier)
    {
        var note = new List<byte>(Encoding.ASCII.GetBytes("Apple iOS\0"));
        note.AddRange(new byte[] { 0, 1 });
        note.AddRange(Encoding.ASCII.GetBytes("MM"));
        void U16(int value)
        {
            note.Add((byte)(value >> 8));
            note.Add((byte)value);
        }

        void U32(uint value)
        {
            note.Add((byte)(value >> 24));
            note.Add((byte)(value >> 16));
            note.Add((byte)(value >> 8));
            note.Add((byte)value);
        }

        var idBytes = Encoding.ASCII.GetBytes(contentIdentifier + "\0");
        U16(2);
        U16(0x0011);
        U16(2);
        U32((uint)idBytes.Length);
        U32(16 + 2 * 12 + 4);
        U16(0x0017);
        U16(4);
        U32(1);
        U32(8192);
        U32(0);
        note.AddRange(idBytes);
        return note.ToArray();
    }
}
