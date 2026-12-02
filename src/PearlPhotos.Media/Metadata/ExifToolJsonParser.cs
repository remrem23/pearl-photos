using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PearlPhotos.Core;

namespace PearlPhotos.Media;

public sealed class ExifToolJsonParser : IExifToolJsonParser
{
    public ExtractedMetadata Parse(string assetId, string json)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(assetId));
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ExifToolFailedException("ExifTool returned empty JSON.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0)
            {
                throw new ExifToolFailedException("ExifTool JSON did not contain a metadata object.");
            }

            var item = document.RootElement[0];
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new ExifToolFailedException("ExifTool JSON metadata item was not an object.");
            }

            var takenAtUtc = FirstDate(item, "DateTimeOriginal", "CreateDate", "MediaCreateDate", "TrackCreateDate");
            var width = FirstInt(item, "ImageWidth", "ExifImageWidth");
            var height = FirstInt(item, "ImageHeight", "ExifImageHeight");
            var durationMs = DurationMs(item, "Duration");
            var cameraMake = StringValue(item, "Make");
            var cameraModel = StringValue(item, "Model");
            var lensModel = StringValue(item, "LensModel");
            var gpsLat = MetadataValues.Latitude(DoubleValue(item, "GPSLatitude"));
            var gpsLon = MetadataValues.Longitude(DoubleValue(item, "GPSLongitude"));
            var orientation = StringValue(item, "Orientation");
            var format = StringValue(item, "FileType") ?? StringValue(item, "MIMEType");
            var iso = FirstString(item, "ISO", "ISOSetting", "PhotographicSensitivity");
            var aperture = FirstString(item, "Aperture", "FNumber");
            var shutterSpeed = FirstString(item, "ShutterSpeed", "ExposureTime");
            var focalLength = FirstString(item, "FocalLength", "FocalLengthIn35mmFormat");
            var contentIdentifier = FirstString(
                item,
                "ContentIdentifier",
                "AppleContentIdentifier",
                "QuickTime:ContentIdentifier",
                "QuickTimeContentIdentifier");
            var mediaGroupUuid = FirstString(item, "MediaGroupUUID", "MediaGroupUuid", "MediaGroupIdentifier");
            var quickTimeContentIdentifier = FirstString(item, "QuickTime:ContentIdentifier", "QuickTimeContentIdentifier");
            var livePhotoHint = !string.IsNullOrWhiteSpace(contentIdentifier)
                || !string.IsNullOrWhiteSpace(mediaGroupUuid)
                || BoolValue(item, "LivePhoto")
                || BoolValue(item, "LivePhotoHint");
            var confidence = GetConfidence(takenAtUtc, width, height, cameraMake, cameraModel, gpsLat, gpsLon);

            return new ExtractedMetadata(
                AssetId: assetId,
                MetadataSource: MetadataSources.ExifTool,
                MetadataConfidence: confidence.ToString(),
                TakenAtUtc: takenAtUtc,
                Width: width,
                Height: height,
                DurationMs: durationMs,
                CameraMake: cameraMake,
                CameraModel: cameraModel,
                LensModel: lensModel,
                GpsLat: gpsLat,
                GpsLon: gpsLon,
                Orientation: orientation,
                Format: format,
                Iso: iso,
                Aperture: aperture,
                ShutterSpeed: shutterSpeed,
                FocalLength: focalLength,
                ContentIdentifier: contentIdentifier,
                MediaGroupUuid: mediaGroupUuid,
                QuickTimeContentIdentifier: quickTimeContentIdentifier,
                LivePhotoHint: livePhotoHint,
                RawJson: CreateSanitizedRawJson(item));
        }
        catch (JsonException ex)
        {
            throw new ExifToolFailedException("ExifTool JSON was invalid.", ex);
        }
    }

    private static MetadataConfidence GetConfidence(
        DateTimeOffset? takenAtUtc,
        int? width,
        int? height,
        string? cameraMake,
        string? cameraModel,
        double? gpsLat,
        double? gpsLon)
    {
        if (takenAtUtc is not null || (gpsLat is not null && gpsLon is not null))
        {
            return MetadataConfidence.High;
        }

        if (width is not null || height is not null || !string.IsNullOrWhiteSpace(cameraMake) || !string.IsNullOrWhiteSpace(cameraModel))
        {
            return MetadataConfidence.Medium;
        }

        return MetadataConfidence.Unknown;
    }

    private static DateTimeOffset? FirstDate(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            var value = StringValue(item, name);
            var parsed = ParseExifDate(value);
            if (parsed is not null)
            {
                return parsed;
            }
        }

        return null;
    }

    private static DateTimeOffset? ParseExifDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        var normalized = NormalizeExifDate(trimmed);
        if (HasExplicitOffset(trimmed))
        {
            return DateTimeOffset.TryParse(
                normalized,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out var parsed)
                ? CaptureDates.ToUtc(parsed.DateTime, parsed.Offset)
                : null;
        }

        if (!DateTime.TryParse(
                normalized,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out var localCaptured))
        {
            return null;
        }

        return CaptureDates.ToUtcInLocalZone(localCaptured);
    }

    private static bool HasExplicitOffset(string value)
        => value.EndsWith("Z", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(value, @"[+-]\d{2}:?\d{2}$", RegexOptions.CultureInvariant);

    private static string NormalizeExifDate(string value)
    {
        var normalized = Regex.Replace(
            value,
            @"^(\d{4}):(\d{2}):(\d{2})[ T](\d{2}):(\d{2}):(\d{2})(.*)$",
            "$1-$2-$3T$4:$5:$6$7",
            RegexOptions.CultureInvariant);

        return Regex.Replace(
            normalized,
            @"([+-]\d{2})(\d{2})$",
            "$1:$2",
            RegexOptions.CultureInvariant);
    }

    private static int? FirstInt(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            var value = IntValue(item, name);
            if (value is not null)
            {
                return value;
            }
        }

        return null;
    }

    private static string? FirstString(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            var value = StringValue(item, name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static long? DurationMs(JsonElement item, string name)
    {
        // A broken or absurd length is "unknown", never an overflow that stops the whole batch (T87).
        return CaptureDates.DurationMs(DoubleValue(item, name));
    }

    private static string? StringValue(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.String => EmptyToNull(property.GetString()),
            JsonValueKind.Number => property.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static int? IntValue(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var number))
        {
            return number;
        }

        var text = StringValue(item, name);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private static double? DoubleValue(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out var number))
        {
            return number;
        }

        var text = StringValue(item, name);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private static bool BoolValue(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var property))
        {
            return false;
        }

        return property.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => string.Equals(property.GetString(), "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(property.GetString(), "yes", StringComparison.OrdinalIgnoreCase),
            JsonValueKind.Number => property.TryGetInt32(out var number) && number != 0,
            _ => false
        };
    }

    private static string? EmptyToNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string CreateSanitizedRawJson(JsonElement item)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            foreach (var property in item.EnumerateObject())
            {
                if (property.NameEquals("SourceFile") || property.NameEquals("Directory"))
                {
                    continue;
                }

                property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
