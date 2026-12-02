using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed record ImportCandidate(
    string CandidateId,
    ImportSourceType SourceType,
    string SourcePath,
    string SourceName,
    string OriginalFilename,
    string Extension,
    long FileSize,
    MediaType MediaTypeGuess,
    DateTimeOffset? CreatedAtUtc = null,
    DateTimeOffset? ModifiedAtUtc = null,
    string? FastFingerprint = null,
    ImportCandidatePlanningStatus PlanningStatus = ImportCandidatePlanningStatus.Pending);
