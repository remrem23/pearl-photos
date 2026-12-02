using System.Text.Json.Serialization;

namespace PearlPhotos.Core;

/// <summary>
/// Minimal human-readable sidecar metadata for an imported original.
/// </summary>
public sealed record AssetSidecar(
    [property: JsonPropertyName("asset_id")] AssetId AssetId,
    [property: JsonPropertyName("original_filename")] string OriginalFilename,
    [property: JsonPropertyName("library_filename")] string LibraryFilename,
    [property: JsonPropertyName("relative_originals_path")] string RelativeOriginalsPath,
    [property: JsonPropertyName("imported_at_utc")] DateTimeOffset ImportedAtUtc,
    [property: JsonPropertyName("media_type")] MediaType MediaType,
    [property: JsonPropertyName("file_size")] long FileSize,
    [property: JsonPropertyName("sha256")] string? Sha256 = null,
    [property: JsonPropertyName("source_path")] string? SourcePath = null,
    [property: JsonPropertyName("import_session_id")] string? ImportSessionId = null,
    [property: JsonPropertyName("storage_folder_id")] string? StorageFolderId = null,
    [property: JsonPropertyName("relative_path_within_folder")] string? RelativePathWithinFolder = null,
    [property: JsonPropertyName("metadata")] Dictionary<string, string>? Metadata = null);
