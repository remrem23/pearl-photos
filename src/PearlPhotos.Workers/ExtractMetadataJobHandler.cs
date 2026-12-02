using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Media;
using PearlPhotos.Storage;
using System.Collections.Concurrent;

namespace PearlPhotos.Workers;

public sealed class ExtractMetadataJobHandler : IJobHandler
{
    private static readonly ConcurrentDictionary<string, byte> ReportedBuiltInFallbackLibraries = new(StringComparer.OrdinalIgnoreCase);
    private readonly LibraryPaths paths;
    private readonly IAssetRepository assetRepository;
    private readonly IAssetMetadataRepository metadataRepository;
    private readonly IMetadataExtractor metadataExtractor;
    private readonly IDiagnosticEventWriter diagnosticWriter;

    public ExtractMetadataJobHandler(
        LibraryPaths paths,
        IAssetRepository? assetRepository = null,
        IAssetMetadataRepository? metadataRepository = null,
        IMetadataExtractor? metadataExtractor = null)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.assetRepository = assetRepository ?? new AssetRepository(paths);
        this.metadataRepository = metadataRepository ?? new AssetMetadataRepository(paths);
        this.metadataExtractor = metadataExtractor ?? MetadataExtractorFactory.CreateDefault();
        diagnosticWriter = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
    }

    public string JobType => JobTypes.ExtractMetadata;

    public async Task HandleAsync(Job job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (string.IsNullOrWhiteSpace(job.AssetId))
        {
            throw new PermanentJobException("Metadata job has no asset id.");
        }

        var asset = await assetRepository.GetByIdAsync(job.AssetId, cancellationToken).ConfigureAwait(false);
        if (asset is null)
        {
            throw new PermanentJobException($"Asset was not found for metadata job: {job.AssetId}");
        }

        var result = await metadataExtractor.ExtractAsync(paths, asset, cancellationToken).ConfigureAwait(false);
        if (!result.Success || result.Metadata is null)
        {
            await diagnosticWriter.ErrorAsync(
                DiagnosticModules.Metadata,
                NormalizeMetadataEventCode(result.ErrorCode),
                result.ErrorMessage ?? "Metadata extraction failed.",
                operationId: job.Id,
                assetId: asset.Id,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            throw new PermanentJobException($"{result.ErrorCode ?? "MetadataExtractionFailed"}: {result.ErrorMessage ?? "Metadata extraction failed."}");
        }

        await metadataRepository.UpsertAsync(result.Metadata, cancellationToken).ConfigureAwait(false);
        await assetRepository.UpdateMetadataFieldsAsync(
            asset.Id,
            result.Metadata.TakenAtUtc,
            result.Metadata.Width,
            result.Metadata.Height,
            result.Metadata.DurationMs,
            cancellationToken).ConfigureAwait(false);
        if (result.Metadata.MetadataSource != MetadataSources.ExifTool
            && ReportedBuiltInFallbackLibraries.TryAdd(Path.GetFullPath(paths.Root), 0))
        {
            await diagnosticWriter.WarningAsync(
                DiagnosticModules.Metadata,
                DiagnosticEventCodes.ExifToolNotFound,
                "Optional ExifTool is not configured. Pearl used its built-in local EXIF reader; advanced or uncommon metadata fields may be unavailable.",
                operationId: job.Id,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        await diagnosticWriter.InfoAsync(
            DiagnosticModules.Metadata,
            DiagnosticEventCodes.MetadataExtracted,
            "Metadata extracted and stored.",
            operationId: job.Id,
            assetId: asset.Id,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static string NormalizeMetadataEventCode(string? errorCode)
        => errorCode switch
        {
            DiagnosticEventCodes.ExifToolNotFound => DiagnosticEventCodes.ExifToolNotFound,
            DiagnosticEventCodes.ExifToolTimedOut => DiagnosticEventCodes.ExifToolTimedOut,
            DiagnosticEventCodes.ExifToolFailed => DiagnosticEventCodes.ExifToolFailed,
            "MetadataUnsupported" => DiagnosticEventCodes.MetadataUnsupported,
            _ => DiagnosticEventCodes.MetadataExtractionFailed
        };
}
