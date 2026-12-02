using System.Globalization;
using ImageMagick;
using PearlPhotos.Core;

namespace PearlPhotos.Media;

/// <summary>
/// Reads image dimensions and embedded EXIF directly from the original file.
/// This is the always-available local path when the optional ExifTool executable
/// is not installed.
/// </summary>
public sealed class MagickMetadataExtractor : IMetadataExtractor, ISourceBytesMetadataExtractor
{
    static MagickMetadataExtractor() => MagickGuard.EnsureInitialized();

    public Task<MetadataExtractionResult> ExtractAsync(
        LibraryPaths paths,
        Asset asset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(asset);
        cancellationToken.ThrowIfCancellationRequested();

        var sourcePath = AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset);
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return Task.FromResult(MetadataExtractionResult.Failed(
                asset.Id,
                "MetadataSourceMissing",
                "The original file is missing or its library folder is offline."));
        }

        if (ThumbnailRenderer.IsVideo(asset.MediaType, asset.Extension))
        {
            return Task.FromResult(MetadataExtractionResult.Succeeded(ReadMovie(asset, sourcePath)));
        }

        return Task.FromResult(ReadStill(asset, image => image.Ping(sourcePath, SettingsOrRefuse(MagickGuard.SettingsForFile(sourcePath))), () => ReadHead(sourcePath)));
    }

    /// <summary>
    /// The same details from the whole file the import pass already read (T88), so the file is opened once for its
    /// details and its thumbnail. Movies are read by path (their details sit in the header, the rest is never read).
    /// </summary>
    public MetadataExtractionResult ExtractFromBytes(Asset asset, byte[] sourceBytes)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(sourceBytes);
        return ReadStill(asset, image => image.Ping(sourceBytes, SettingsOrRefuse(MagickGuard.SettingsFor(sourceBytes, asset.Extension))), () => sourceBytes);
    }

    /// <summary>T85: content that is not a photo is never handed to ImageMagick; the file keeps the details its name gives.</summary>
    private static MagickReadSettings SettingsOrRefuse(MagickReadSettings? settings)
        => settings ?? throw new NotSupportedException("The file's content is not a photo Pearl reads.");

    /// <summary>The first megabyte of a file: a TIFF-based RAW's EXIF lies there (T99).</summary>
    private static byte[] ReadHead(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096);
        var head = new byte[(int)Math.Min(1024 * 1024, stream.Length)];
        stream.ReadExactly(head);
        return head;
    }

    /// <param name="head">The file's first bytes (or all of it), read only for a TIFF-based RAW (T99).</param>
    private static MetadataExtractionResult ReadStill(Asset asset, Action<MagickImage> ping, Func<byte[]> head)
    {
        try
        {
            // Header and embedded profiles only: the pixels are not decoded (a 12 MP photo takes milliseconds,
            // not a full decode), which is what makes reading a whole library's details fast.
            using var image = new MagickImage();
            ping(image);
            // T99: ImageMagick's RAW decoder gives no EXIF; a TIFF-based RAW (ARW) holds it in its own TIFF structure.
            var profile = image.GetExifProfile()
                ?? (image.Format is MagickFormat.Arw or MagickFormat.Dng ? TiffRaw.ReadExif(head()) : null);
            var takenAt = ParseCapturedDate(
                profile?.GetValue(ExifTag.DateTimeOriginal)?.Value,
                profile?.GetValue(ExifTag.OffsetTimeOriginal)?.Value);
            var isoValues = profile?.GetValue(ExifTag.ISOSpeedRatings)?.Value;
            var aperture = profile?.GetValue(ExifTag.FNumber)?.Value;
            var exposure = profile?.GetValue(ExifTag.ExposureTime)?.Value;
            var focalLength = profile?.GetValue(ExifTag.FocalLength)?.Value;

            var metadata = new ExtractedMetadata(
                AssetId: asset.Id,
                MetadataSource: MetadataSources.Magick,
                MetadataConfidence: HasUsefulExif(profile)
                    ? MetadataConfidence.Medium.ToString()
                    : MetadataConfidence.Low.ToString(),
                TakenAtUtc: takenAt,
                Width: image.Width <= int.MaxValue ? (int)image.Width : null,
                Height: image.Height <= int.MaxValue ? (int)image.Height : null,
                CameraMake: Clean(profile?.GetValue(ExifTag.Make)?.Value),
                CameraModel: Clean(profile?.GetValue(ExifTag.Model)?.Value),
                LensModel: Clean(profile?.GetValue(ExifTag.LensModel)?.Value),
                // T125: a rational of 0/0 makes NaN; a coordinate that is no number or out of range is left empty.
                GpsLat: MetadataValues.Latitude(ReadCoordinate(
                    profile?.GetValue(ExifTag.GPSLatitude)?.Value,
                    profile?.GetValue(ExifTag.GPSLatitudeRef)?.Value)),
                GpsLon: MetadataValues.Longitude(ReadCoordinate(
                    profile?.GetValue(ExifTag.GPSLongitude)?.Value,
                    profile?.GetValue(ExifTag.GPSLongitudeRef)?.Value)),
                Orientation: profile?.GetValue(ExifTag.Orientation)?.Value.ToString(),
                Format: image.Format.ToString().ToUpperInvariant(),
                Iso: isoValues is { Length: > 0 } ? isoValues[0].ToString(CultureInfo.InvariantCulture) : null,
                Aperture: aperture is null ? null : FormatDecimal(aperture.Value.ToDouble()),
                ShutterSpeed: exposure is null ? null : FormatExposure(exposure.Value.ToDouble()),
                FocalLength: focalLength is null ? null : $"{FormatDecimal(focalLength.Value.ToDouble())} mm");

            return MetadataExtractionResult.Succeeded(metadata);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Whatever one file does (a broken header, a value no type can hold), it keeps only its own details:
            // the file is still in the library with what its name and type tell, and every other file goes on.
            var metadata = new ExtractedMetadata(
                AssetId: asset.Id,
                MetadataSource: MetadataSources.Fallback,
                MetadataConfidence: MetadataConfidence.Low.ToString(),
                Format: asset.Extension.TrimStart('.').ToUpperInvariant());
            return MetadataExtractionResult.Succeeded(metadata);
        }
    }

    /// <summary>
    /// Movies (including Live Photo movies): capture date, camera and duration from the QuickTime metadata. The
    /// frames are never decoded here.
    /// </summary>
    private static ExtractedMetadata ReadMovie(Asset asset, string sourcePath)
        => QuickTimeKeyFrames.AppliesTo(asset.Extension)
            ? ReadMovie(asset, AppleLivePhotoMetadataReader.ReadMotion(sourcePath))
            : ReadOtherMovie(asset, VideoContainerDates.Read(sourcePath, asset.Extension));

    /// <summary>
    /// T99: AVI, WMV, MKV/WebM, VOB/MPG: the date and length their container writes, if any (nothing is guessed: without
    /// one the catalog uses the file's date). The frames are never decoded here.
    /// </summary>
    private static ExtractedMetadata ReadOtherMovie(Asset asset, VideoContainerDates.ContainerFacts facts)
        => new(
            AssetId: asset.Id,
            MetadataSource: MetadataSources.Magick,
            MetadataConfidence: facts.CapturedUtc is null ? MetadataConfidence.Low.ToString() : MetadataConfidence.Medium.ToString(),
            TakenAtUtc: facts.CapturedUtc,
            DurationMs: facts.DurationMs,
            Format: asset.Extension.TrimStart('.').ToUpperInvariant());

    /// <summary>
    /// A movie's details from its header (moov body) the import pass already read (T96); the file is not opened again.
    /// </summary>
    public MetadataExtractionResult ExtractMovie(Asset asset, byte[]? moov)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return MetadataExtractionResult.Succeeded(ReadMovie(asset, AppleLivePhotoMetadataReader.ReadMotion(moov)));
    }

    private static ExtractedMetadata ReadMovie(Asset asset, MotionLivePhotoEvidence movie)
    {
        var taken = movie.CreationDate?.ToUniversalTime()
                    ?? (movie.CreationDateUtcFromHeader is { } header ? new DateTimeOffset(DateTime.SpecifyKind(header, DateTimeKind.Utc)) : null);
        var hasDetails = taken is not null || movie.Make is not null || movie.Model is not null;
        return new ExtractedMetadata(
            AssetId: asset.Id,
            MetadataSource: MetadataSources.Magick,
            MetadataConfidence: hasDetails ? MetadataConfidence.Medium.ToString() : MetadataConfidence.Low.ToString(),
            TakenAtUtc: taken,
            DurationMs: movie.DurationMs,
            CameraMake: Clean(movie.Make),
            CameraModel: Clean(movie.Model),
            // T200: the place an iPhone or Android video was taken (its QuickTime header).
            GpsLat: MetadataValues.Latitude(movie.Latitude),
            GpsLon: MetadataValues.Longitude(movie.Longitude),
            Format: asset.Extension.TrimStart('.').ToUpperInvariant(),
            QuickTimeContentIdentifier: movie.ContentIdentifier);
    }

    private static bool HasUsefulExif(IExifProfile? profile)
        => profile?.GetValue(ExifTag.DateTimeOriginal) is not null
            || profile?.GetValue(ExifTag.Make) is not null
            || profile?.GetValue(ExifTag.Model) is not null
            || profile?.GetValue(ExifTag.LensModel) is not null
            || profile?.GetValue(ExifTag.GPSLatitude) is not null;

    private static DateTimeOffset? ParseCapturedDate(string? value, string? offset)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var formats = new[] { "yyyy:MM:dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss" };
        if (!DateTime.TryParseExact(
                value.Trim(),
                formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out var captured))
        {
            return null;
        }

        // A date from a clock that was never set (0001:01:01) is no date, never an exception (T87).
        return TryParseExifOffset(offset, out var parsedOffset)
            ? CaptureDates.ToUtc(captured, parsedOffset)
            : CaptureDates.ToUtcInLocalZone(captured);
    }

    /// <summary>
    /// EXIF OffsetTime* values look like "+02:00" or "-05:00". TimeSpan parsing rejects a leading '+', so the sign is
    /// handled here; without it every positive offset was ignored and the computer's own time zone was used.
    /// </summary>
    internal static bool TryParseExifOffset(string? value, out TimeSpan offset)
    {
        offset = TimeSpan.Zero;
        var text = value?.Trim().TrimEnd('\0');
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var negative = text[0] == '-';
        if (text[0] is '+' or '-')
        {
            text = text[1..];
        }

        if (!TimeSpan.TryParseExact(text, @"hh\:mm", CultureInfo.InvariantCulture, out var magnitude)
            || magnitude > TimeSpan.FromHours(14))
        {
            return false;
        }

        offset = negative ? magnitude.Negate() : magnitude;
        return true;
    }

    private static double? ReadCoordinate(Rational[]? values, string? reference)
    {
        if (values is not { Length: >= 3 })
        {
            return null;
        }

        var coordinate = values[0].ToDouble() + (values[1].ToDouble() / 60d) + (values[2].ToDouble() / 3600d);
        if (string.Equals(reference?.Trim(), "S", StringComparison.OrdinalIgnoreCase)
            || string.Equals(reference?.Trim(), "W", StringComparison.OrdinalIgnoreCase))
        {
            coordinate *= -1d;
        }

        return coordinate;
    }

    private static string? Clean(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd('\0');

    private static string FormatDecimal(double value)
        => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string FormatExposure(double seconds)
    {
        if (seconds > 0d && seconds < 1d)
        {
            var denominator = Math.Round(1d / seconds);
            if (denominator >= 2d)
            {
                return $"1/{denominator:0} s";
            }
        }

        return $"{seconds.ToString("0.###", CultureInfo.InvariantCulture)} s";
    }
}
