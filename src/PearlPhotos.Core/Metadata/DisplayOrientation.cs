using System.Globalization;

namespace PearlPhotos.Core;

/// <summary>
/// How stored pixels must be turned to be shown upright: first mirrored left-right (when <see cref="Mirror"/>),
/// then rotated clockwise by <see cref="RotationDegrees"/>. This is the one orientation model used for stills
/// (EXIF Orientation 1-8) and videos (track rotation), so every view applies the same transform exactly once.
/// </summary>
public readonly record struct DisplayOrientation(int RotationDegrees, bool Mirror)
{
    public static DisplayOrientation Upright { get; } = new(0, false);

    public bool IsUpright => RotationDegrees == 0 && !Mirror;

    /// <summary>A quarter turn: the displayed width and height are the stored height and width.</summary>
    public bool SwapsDimensions => RotationDegrees is 90 or 270;

    /// <summary>EXIF/TIFF Orientation tag (1-8). Unknown values are treated as upright.</summary>
    public static DisplayOrientation FromExif(int value) => value switch
    {
        2 => new(0, true),
        3 => new(180, false),
        4 => new(180, true),
        5 => new(270, true),
        6 => new(90, false),
        7 => new(90, true),
        8 => new(270, false),
        _ => Upright
    };

    /// <summary>A clockwise rotation (video track matrix). Values are normalised to 0, 90, 180 or 270.</summary>
    public static DisplayOrientation FromRotation(int clockwiseDegrees)
    {
        var normalized = ((clockwiseDegrees % 360) + 360) % 360;
        return new((int)(Math.Round(normalized / 90.0) * 90) % 360, false);
    }

    /// <summary>
    /// Stored orientation text: the EXIF number ("6"), Magick names ("RightTop") or ExifTool text
    /// ("Rotate 90 CW", "Mirror horizontal and rotate 270 CW"). Unknown or empty text is upright.
    /// </summary>
    public static DisplayOrientation Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Upright;
        }

        var value = text.Trim();
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            return FromExif(number);
        }

        var normalized = value.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
        switch (normalized)
        {
            case "topleft" or "horizontal(normal)" or "normal": return FromExif(1);
            case "topright" or "mirrorhorizontal": return FromExif(2);
            case "bottomright" or "rotate180": return FromExif(3);
            case "bottomleft" or "mirrorvertical": return FromExif(4);
            case "lefttop" or "mirrorhorizontalandrotate270cw": return FromExif(5);
            case "righttop" or "rotate90cw": return FromExif(6);
            case "rightbottom" or "mirrorhorizontalandrotate90cw": return FromExif(7);
            case "leftbottom" or "rotate270cw": return FromExif(8);
        }

        return Upright;
    }
}
