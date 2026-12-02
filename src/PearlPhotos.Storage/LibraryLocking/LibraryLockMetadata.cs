using System.Text.Json.Serialization;

namespace PearlPhotos.Storage;

public sealed record LibraryLockMetadata(
    [property: JsonPropertyName("process_id")] int ProcessId,
    [property: JsonPropertyName("owner")] string Owner,
    [property: JsonPropertyName("mode")] LibraryLockMode Mode,
    [property: JsonPropertyName("acquired_at_utc")] DateTimeOffset AcquiredAtUtc,
    [property: JsonPropertyName("app_version")] string? AppVersion);
