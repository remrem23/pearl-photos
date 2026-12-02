using System.Text.Json.Serialization;

namespace PearlPhotos.Core;

/// <summary>
/// Portable JSON manifest stored at the root of a Pearl Photos library.
/// </summary>
public sealed record LibraryManifest(
    [property: JsonPropertyName("library_id")] LibraryId LibraryId,
    [property: JsonPropertyName("app_name")] string AppName,
    [property: JsonPropertyName("created_at_utc")] DateTimeOffset CreatedAtUtc,
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("asset_count")] int AssetCount,
    [property: JsonPropertyName("originals_path")] string OriginalsPath,
    [property: JsonPropertyName("database_path")] string DatabasePath,
    [property: JsonPropertyName("cache_path")] string CachePath,
    [property: JsonPropertyName("last_opened_at_utc")] DateTimeOffset LastOpenedAtUtc,
    [property: JsonPropertyName("last_backup_at_utc")] DateTimeOffset? LastBackupAtUtc);
