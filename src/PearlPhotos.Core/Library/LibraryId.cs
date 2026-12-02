using System.Text.Json;
using System.Text.Json.Serialization;

namespace PearlPhotos.Core;

/// <summary>
/// Stable identifier for a Pearl Photos library.
/// </summary>
[JsonConverter(typeof(LibraryIdJsonConverter))]
public readonly record struct LibraryId
{
    public LibraryId(Guid value)
        : this(value.ToString("D"))
    {
    }

    private LibraryId(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static LibraryId New() => new(Guid.NewGuid());

    public static LibraryId Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Library id cannot be empty.", nameof(value));
        }

        if (!Guid.TryParse(value, out var parsed))
        {
            throw new ArgumentException("Library id must be a valid GUID.", nameof(value));
        }

        return new LibraryId(parsed);
    }

    public override string ToString() => Value;
}

public sealed class LibraryIdJsonConverter : JsonConverter<LibraryId>
{
    public override LibraryId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetString();
        return LibraryId.Parse(value ?? string.Empty);
    }

    public override void Write(Utf8JsonWriter writer, LibraryId value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.Value);
    }
}
