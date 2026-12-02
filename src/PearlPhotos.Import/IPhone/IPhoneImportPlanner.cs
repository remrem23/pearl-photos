using System.Text;
using System.Text.Json;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Import;

public sealed class IPhoneImportPlanner : IIPhoneImportPlanner
{
    private const int AssetPageSize = 500;

    /// <summary>T133: the planning note of a photo the library has in its other form (HEIC original or JPEG conversion).</summary>
    public const string OtherFormInLibraryMessage = "The library has this photo in its other form (HEIC original or JPEG converted by the iPhone).";

    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly TimeProvider timeProvider;

    public IPhoneImportPlanner(
        ISupportedMediaTypePolicy? mediaTypePolicy = null,
        TimeProvider? timeProvider = null)
    {
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IPhoneMediaScanResult> PlanAsync(
        LibraryPaths libraryPaths,
        IPhoneMediaScanResult rawScan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        ArgumentNullException.ThrowIfNull(rawScan);

        if (rawScan.Device is null || rawScan.Candidates.Count == 0)
        {
            return rawScan;
        }

        var existingAssets = await ListExistingAssetsAsync(libraryPaths, cancellationToken).ConfigureAwait(false);
        var priorImports = await IPhonePriorImports.LoadAsync(libraryPaths, cancellationToken).ConfigureAwait(false);
        var assetsByName = existingAssets
            .Where(asset => !asset.IsDeleted)
            .ToLookup(asset => asset.OriginalFilename, StringComparer.OrdinalIgnoreCase);
        var photosByStem = existingAssets
            .Where(asset => !asset.IsDeleted && IPhonePriorImports.IsPhotoForm(asset.OriginalFilename))
            .ToLookup(asset => IPhonePriorImports.PhotoStem(asset.OriginalFilename), StringComparer.Ordinal);
        var plannedCandidates = rawScan.Candidates
            .Select(candidate => PlanCandidate(candidate, assetsByName, priorImports, photosByStem))
            .ToArray();

        var planningSession = await CreatePlanningSessionAsync(
                libraryPaths,
                rawScan,
                plannedCandidates,
                cancellationToken)
            .ConfigureAwait(false);

        var warnings = rawScan.Warnings
            .Concat(plannedCandidates
                .Where(candidate => !string.IsNullOrWhiteSpace(candidate.WarningCode))
                .Select(candidate => new IPhoneMediaScanWarning(
                    candidate.WarningCode!,
                    candidate.WarningMessage ?? "iPhone media candidate needs review.",
                    GetRecommendation(candidate.PlanningStatus),
                    candidate.CandidateId)))
            .ToArray();

        return rawScan with
        {
            Candidates = plannedCandidates,
            Warnings = warnings,
            ImportSessionId = planningSession.SessionId,
            Provenance = planningSession.Provenance,
            UserMessage = string.Equals(rawScan.ScanStatus, IPhoneMediaScanStatuses.Partial, StringComparison.Ordinal)
                ? "iPhone media scan planning completed from a partial device enumeration. No files were copied. Rerun without --limit or with a longer timeout for full DCIM coverage."
                : "iPhone media scan planning completed. No files were copied. Exact duplicates are checked during import."
        };
    }

    /// <summary>
    /// How a scanned item compares with the library (T58). In library: an earlier iPhone import brought it in (the
    /// iPhone's name, size and date match), or an asset has its name, size, kind and date (the date may differ by whole
    /// quarter hours, a time zone). New: nothing in the library has its name (and size), so there is nothing to confuse
    /// it with, whether or not the iPhone gave a date. Unsure: a file of that name is there but the date that would tell
    /// them apart is missing. Exact copies are still checked by SHA-256 during the import.
    /// </summary>
    private IPhoneMediaCandidate PlanCandidate(
        IPhoneMediaCandidate candidate,
        ILookup<string, Asset> assetsByName,
        IPhonePriorImports priorImports,
        ILookup<string, Asset>? photosByStem = null)
    {
        var extension = mediaTypePolicy.NormalizeExtension(candidate.Extension);
        var mediaType = mediaTypePolicy.GetMediaTypeGuess(extension);
        var fingerprint = CreateFastFingerprint(candidate, extension, mediaType);

        if (candidate.AccessStatus == IPhoneMediaAccessStatus.Inaccessible
            || candidate.AccessStatus == IPhoneMediaAccessStatus.ICloudOnlyPossible)
        {
            return candidate with
            {
                Extension = extension,
                MediaTypeGuess = mediaType,
                FastFingerprint = fingerprint,
                PlanningStatus = IPhoneMediaPlanningStatus.Inaccessible,
                // Not readable now doesn't make it any less imported: the tile stays "In library" (T77).
                WarningCode = IsLikelyInLibrary(candidate, mediaType, assetsByName, priorImports)
                    ? DiagnosticEventCodes.IPhoneMediaLikelyExisting
                    : DiagnosticEventCodes.IPhoneMediaAccessUnavailable,
                WarningMessage = "This iPhone item is not currently readable."
            };
        }

        if (!mediaTypePolicy.IsSupported(extension))
        {
            return candidate with
            {
                Extension = extension,
                MediaTypeGuess = MediaType.Unknown,
                FastFingerprint = fingerprint,
                PlanningStatus = IPhoneMediaPlanningStatus.Unsupported,
                WarningCode = DiagnosticEventCodes.IPhoneMediaUnsupported,
                WarningMessage = $"Unsupported iPhone media extension: .{extension}"
            };
        }

        // Imported from an iPhone before: the device describes the item the same way on every scan.
        if (priorImports.Find(candidate.OriginalFilename, candidate.FileSize, candidate.CreatedAtUtc, candidate.ModifiedAtUtc) is not null)
        {
            return candidate with
            {
                Extension = extension,
                MediaTypeGuess = mediaType,
                FastFingerprint = fingerprint,
                PlanningStatus = IPhoneMediaPlanningStatus.LikelyExisting,
                WarningCode = DiagnosticEventCodes.IPhoneMediaLikelyExisting,
                WarningMessage = "An earlier iPhone import brought in an item with this name, size and date."
            };
        }

        // T133: the same photo in its other form: the library has its HEIC original and the iPhone now gives a JPEG
        // conversion (Transfer to Mac or PC: Automatic), or the other way round. Same name without extension, same date.
        if (mediaType == MediaType.Photo && candidate.CreatedAtUtc is { } created
            && (priorImports.FindOtherForm(candidate.OriginalFilename, created) is not null
                || (photosByStem is not null && IPhonePriorImports.IsPhotoForm(candidate.OriginalFilename)
                    && photosByStem[IPhonePriorImports.PhotoStem(candidate.OriginalFilename)].Any(asset =>
                        !string.Equals(Path.GetExtension(asset.OriginalFilename), Path.GetExtension(candidate.OriginalFilename), StringComparison.OrdinalIgnoreCase)
                        && (DatesNear(asset.TakenAtUtc, created) || DatesNear(asset.ModifiedAtUtc, created))))))
        {
            return candidate with
            {
                Extension = extension,
                MediaTypeGuess = mediaType,
                FastFingerprint = fingerprint,
                PlanningStatus = IPhoneMediaPlanningStatus.LikelyExisting,
                WarningCode = DiagnosticEventCodes.IPhoneMediaLikelyExisting,
                WarningMessage = OtherFormInLibraryMessage
            };
        }

        var sameName = assetsByName[candidate.OriginalFilename]
            .Where(asset => candidate.FileSize is null || asset.FileSize == candidate.FileSize.Value)
            .ToArray();
        var comparisonDate = candidate.CreatedAtUtc ?? candidate.ModifiedAtUtc;
        if (candidate.FileSize is null || comparisonDate is null)
        {
            // Nothing to confuse it with: new, even without the facts that would compare it.
            var ambiguous = sameName.Length > 0 || priorImports.HasName(candidate.OriginalFilename, candidate.FileSize);
            return candidate with
            {
                Extension = extension,
                MediaTypeGuess = mediaType,
                FastFingerprint = fingerprint,
                PlanningStatus = ambiguous ? IPhoneMediaPlanningStatus.Unknown : IPhoneMediaPlanningStatus.New,
                WarningCode = ambiguous ? DiagnosticEventCodes.IPhoneMediaUnknown : null,
                WarningMessage = ambiguous
                    ? "A library item has this name, but the iPhone gave no date or size to tell them apart."
                    : null
            };
        }

        // LikelyExisting is only a planning hint. Exact duplicate detection still requires staged SHA-256.
        var likelyExisting = sameName.Any(asset =>
            asset.MediaType == mediaType
            && (DatesNear(asset.TakenAtUtc, comparisonDate.Value) || DatesNear(asset.ModifiedAtUtc, comparisonDate.Value)
                || DatesNear(asset.ImportedAtUtc, comparisonDate.Value)));

        return candidate with
        {
            Extension = extension,
            MediaTypeGuess = mediaType,
            FastFingerprint = fingerprint,
            PlanningStatus = likelyExisting
                ? IPhoneMediaPlanningStatus.LikelyExisting
                : IPhoneMediaPlanningStatus.New,
            WarningCode = likelyExisting ? DiagnosticEventCodes.IPhoneMediaLikelyExisting : null,
            WarningMessage = likelyExisting
                ? "A library item has matching filename, size, media type, and date. This is not exact dedupe."
                : null
        };
    }

    private static bool IsLikelyInLibrary(IPhoneMediaCandidate candidate, MediaType mediaType, ILookup<string, Asset> assetsByName, IPhonePriorImports priorImports)
    {
        if (priorImports.Find(candidate.OriginalFilename, candidate.FileSize, candidate.CreatedAtUtc, candidate.ModifiedAtUtc) is not null)
        {
            return true;
        }

        var date = candidate.CreatedAtUtc ?? candidate.ModifiedAtUtc;
        return candidate.FileSize is { } size && date is { } known
               && assetsByName[candidate.OriginalFilename].Any(asset =>
                   asset.FileSize == size
                   && asset.MediaType == mediaType
                   && (DatesNear(asset.TakenAtUtc, known) || DatesNear(asset.ModifiedAtUtc, known) || DatesNear(asset.ImportedAtUtc, known)));
    }

    private async Task<(string? SessionId, IPhoneScanProvenance? Provenance)> CreatePlanningSessionAsync(
        LibraryPaths libraryPaths,
        IPhoneMediaScanResult scan,
        IReadOnlyList<IPhoneMediaCandidate> candidates,
        CancellationToken cancellationToken)
    {
        if (scan.Device is null)
        {
            return (null, scan.Provenance);
        }

        var sessionId = AssetId.New().Value;
        var provenance = scan.Provenance is null
            ? null
            : scan.Provenance with
            {
                ScanSessionId = sessionId,
                CandidatesEnumerated = candidates.Count,
                CandidatesPersisted = candidates.Count,
                FinishedAtUtc = scan.FinishedAtUtc,
                TerminationReason = scan.TerminationReason
            };

        var session = new ImportSession(
            Id: sessionId,
            SourceType: ImportSourceType.IPhone.ToString(),
            Status: ImportSessionStatus.Pending,
            StartedAtUtc: timeProvider.GetUtcNow(),
            SourceName: scan.Device.DisplayName,
            SourcePath: scan.Device.ConnectionId ?? scan.Device.DeviceId,
            TotalFound: candidates.Count,
            ImportedCount: 0,
            SkippedDuplicates: candidates.Count(candidate => candidate.PlanningStatus == IPhoneMediaPlanningStatus.LikelyExisting),
            ErrorCount: candidates.Count(candidate => candidate.PlanningStatus is IPhoneMediaPlanningStatus.Error or IPhoneMediaPlanningStatus.Inaccessible),
            ScanStatus: scan.ScanStatus,
            ScanTerminationReason: scan.TerminationReason,
            ScanBackend: scan.BackendName,
            IsActionable: string.Equals(scan.ScanStatus, IPhoneMediaScanStatuses.Completed, StringComparison.Ordinal)
                && string.Equals(scan.TerminationReason, IPhoneScanTerminationReasons.Exhausted, StringComparison.Ordinal),
            PartialImportAcknowledged: false,
            ScanProvenanceJson: provenance is null ? null : JsonSerializer.Serialize(provenance));

        var items = candidates
            .Select(candidate => new ImportSessionItem(
                Id: candidate.CandidateId,
                SessionId: session.Id,
                SourceName: candidate.OriginalFilename,
                Status: candidate.PlanningStatus == IPhoneMediaPlanningStatus.Unsupported
                    ? ImportItemStatus.Unsupported
                    : candidate.PlanningStatus is IPhoneMediaPlanningStatus.Inaccessible or IPhoneMediaPlanningStatus.Error
                        ? ImportItemStatus.Failed
                        : ImportItemStatus.Pending,
                SourcePath: candidate.SourcePath ?? candidate.SourceObjectId,
                ErrorCode: candidate.WarningCode,
                ErrorMessage: candidate.WarningMessage,
                IsSelected: false,
                PlanningStatus: candidate.PlanningStatus.ToString(),
                MediaType: candidate.MediaTypeGuess.ToString(),
                FileSize: candidate.FileSize,
                CapturedAtUtc: candidate.CreatedAtUtc,
                ModifiedAtUtc: candidate.ModifiedAtUtc,
                AccessStatus: candidate.AccessStatus.ToString(),
                SourceFolder: candidate.ParentPath))
            .ToArray();

        var sessionRepository = new ImportSessionRepository(libraryPaths);
        var itemRepository = new ImportSessionItemRepository(libraryPaths);

        await sessionRepository.AddAsync(session with { IsActionable = false }, cancellationToken).ConfigureAwait(false);
        await itemRepository.AddRangeAsync(items, cancellationToken).ConfigureAwait(false);
        var persistedCount = await itemRepository.CountBySessionIdAsync(session.Id, cancellationToken).ConfigureAwait(false);
        if (provenance is not null)
        {
            provenance = provenance with
            {
                CandidatesPersisted = items.Length,
                DbCandidateRowCount = persistedCount,
                FirstPersistedAtUtc = timeProvider.GetUtcNow(),
                LastPersistedAtUtc = timeProvider.GetUtcNow()
            };
            session = session with { ScanProvenanceJson = JsonSerializer.Serialize(provenance) };
        }
        if (session.IsActionable)
        {
            await sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        }
        else if (provenance is not null)
        {
            await sessionRepository.UpdateAsync(session, cancellationToken).ConfigureAwait(false);
        }

        return (session.Id, provenance);
    }

    private static async Task<IReadOnlyList<Asset>> ListExistingAssetsAsync(
        LibraryPaths libraryPaths,
        CancellationToken cancellationToken)
    {
        var repository = new AssetRepository(libraryPaths);
        var assets = new List<Asset>();
        var offset = 0;
        while (true)
        {
            var page = await repository.ListAsync(AssetPageSize, offset, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0)
            {
                break;
            }

            assets.AddRange(page);
            if (page.Count < AssetPageSize)
            {
                break;
            }

            offset += page.Count;
        }

        return assets;
    }

    /// <summary>
    /// Within two seconds, or off by whole quarter hours up to 14 hours: an iPhone's date is its own wall clock, read in
    /// this PC's time zone, while the library may hold the photo's date with its real zone.
    /// </summary>
    private static bool DatesNear(DateTimeOffset? left, DateTimeOffset right)
    {
        if (left is null)
        {
            return false;
        }

        var seconds = Math.Abs((left.Value.ToUniversalTime() - right.ToUniversalTime()).TotalSeconds);
        if (seconds <= 2)
        {
            return true;
        }

        const double quarterHour = 15 * 60;
        var remainder = seconds % quarterHour;
        return seconds <= 14 * 3600 + 2 && Math.Min(remainder, quarterHour - remainder) <= 2;
    }

    private static string CreateFastFingerprint(
        IPhoneMediaCandidate candidate,
        string extension,
        MediaType mediaType)
    {
        var payload = string.Join(
            "|",
            "iphone-v1",
            candidate.OriginalFilename.Trim().ToLowerInvariant(),
            candidate.FileSize?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no-size",
            (candidate.CreatedAtUtc ?? candidate.ModifiedAtUtc)?.ToUniversalTime().ToString("O") ?? "no-date",
            extension.Trim().ToLowerInvariant(),
            mediaType.ToString(),
            candidate.Width?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no-width",
            candidate.Height?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no-height",
            candidate.DurationMs?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no-duration");

        // This is a metadata-only planning token, not a content hash or exact duplicate proof.
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(payload))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private static string GetRecommendation(IPhoneMediaPlanningStatus status)
        => status switch
        {
            IPhoneMediaPlanningStatus.LikelyExisting => "This item may already be in the library. Exact duplicate checking happens after staged hash during import.",
            IPhoneMediaPlanningStatus.Unsupported => "This file type is not supported by the current MVP importer.",
            IPhoneMediaPlanningStatus.Inaccessible => "Unlock the iPhone, keep it connected, and ensure the media is available locally on the device.",
            IPhoneMediaPlanningStatus.Unknown => "Review this item during import planning. It may still be imported later.",
            _ => "No action required."
        };
}
