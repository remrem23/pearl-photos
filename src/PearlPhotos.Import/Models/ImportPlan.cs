using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed record ImportPlan(
    ImportSession ImportSession,
    IReadOnlyList<ImportCandidate> Candidates,
    IReadOnlyList<ImportSessionItem> Items,
    int TotalFound,
    int PhotoCount,
    int VideoCount,
    int RawCount,
    int UnknownCount,
    int UnsupportedCount,
    int SkippedByExtensionCount);
