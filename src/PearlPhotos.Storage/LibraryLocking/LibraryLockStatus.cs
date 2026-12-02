namespace PearlPhotos.Storage;

public sealed record LibraryLockStatus(
    string LockFilePath,
    string MetadataFilePath,
    bool IsLocked,
    LibraryLockMetadata? Metadata,
    bool MetadataExists,
    bool MetadataIsStale,
    string? Message);
