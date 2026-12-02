using PearlPhotos.Core;

namespace PearlPhotos.Import;

/// <summary>
/// Minimal read-only import source contract shared by folder and future iPhone USB import.
/// </summary>
public interface IImportSource
{
    string DisplayName { get; }

    ImportSourceKind SourceKind { get; }
}
