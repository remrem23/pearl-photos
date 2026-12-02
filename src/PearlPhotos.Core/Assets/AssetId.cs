using System.Text.Json;
using System.Text.Json.Serialization;

namespace PearlPhotos.Core;

/// <summary>
/// Stable filesystem-safe identifier for an imported asset.
/// </summary>
[JsonConverter(typeof(AssetIdJsonConverter))]
public readonly record struct AssetId
{
    private AssetId(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static AssetId New() => new(Guid.NewGuid().ToString("N"));

    public static AssetId Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Asset id cannot be empty.", nameof(value));
        }

        var trimmed = value.Trim();
        if (trimmed.Length > 128)
        {
            throw new ArgumentException("Asset id cannot be longer than 128 characters.", nameof(value));
        }

        if (trimmed.Any(character => !IsSafeCharacter(character)))
        {
            throw new ArgumentException("Asset id must contain only filesystem-safe characters.", nameof(value));
        }

        return new AssetId(trimmed);
    }

    public override string ToString() => Value;

    private static bool IsSafeCharacter(char character)
        => char.IsAsciiLetterOrDigit(character) || character is '-' or '_';
}

public sealed class AssetIdJsonConverter : JsonConverter<AssetId>
{
    public override AssetId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetString();
        return AssetId.Parse(value ?? string.Empty);
    }

    public override void Write(Utf8JsonWriter writer, AssetId value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.Value);
    }
}
