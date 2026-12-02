using PearlPhotos.Core;

namespace PearlPhotos.Media;

/// <summary>
/// One-shot thumbnail generation for a single asset (CLI, legacy job handlers, tests). Uses the same
/// renderer and cache layout as the desktop thumbnail service, so both produce identical cache entries.
/// </summary>
public sealed class ThumbnailGenerator : IThumbnailGenerator
{
    private readonly ThumbnailRenderer renderer;

    public ThumbnailGenerator(ThumbnailRenderer? renderer = null)
    {
        this.renderer = renderer ?? new ThumbnailRenderer();
    }

    public Task<ThumbnailGenerationResult> GenerateAsync(
        LibraryPaths paths,
        Asset asset,
        ThumbnailSize size,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(asset);
        cancellationToken.ThrowIfCancellationRequested();

        string? sourcePath;
        try
        {
            sourcePath = AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset);
        }
        catch (InvalidOperationException)
        {
            sourcePath = null;
        }

        var fingerprint = string.IsNullOrWhiteSpace(sourcePath) ? null : ThumbnailCacheLayout.TryFingerprint(sourcePath);
        if (sourcePath is null || fingerprint is null)
        {
            return Task.FromResult(Failed(asset.Id, size, ThumbnailStatus.Failed, ThumbnailErrorCategories.SourceMissing));
        }

        var relativePath = ThumbnailCacheLayout.RelativePath(asset.Id, size, fingerprint);
        var outputPath = ThumbnailCacheLayout.ToAbsolute(paths, relativePath);
        var result = renderer.Render(new ThumbnailRenderRequest(sourcePath, asset.MediaType, asset.Extension, size, outputPath), cancellationToken);
        return Task.FromResult(result.Status switch
        {
            ThumbnailRenderStatus.Ready => new ThumbnailGenerationResult(
                AssetId: asset.Id,
                Size: size,
                Status: ThumbnailStatus.Completed,
                OutputPath: outputPath,
                RelativePath: relativePath,
                Width: result.Width,
                Height: result.Height)
            {
                Fingerprint = fingerprint,
                DurationMs = result.DurationMs
            },
            ThumbnailRenderStatus.Unsupported => Failed(asset.Id, size, ThumbnailStatus.Unsupported, result.ErrorCategory) with { OutputPath = outputPath, Fingerprint = fingerprint },
            _ => Failed(asset.Id, size, ThumbnailStatus.Failed, result.ErrorCategory) with
            {
                OutputPath = outputPath,
                Fingerprint = fingerprint,
                IsTransient = result.Status == ThumbnailRenderStatus.TransientFailure
            }
        });
    }

    private static ThumbnailGenerationResult Failed(string assetId, ThumbnailSize size, ThumbnailStatus status, string? category)
        => new(assetId, size, status, Error: ThumbnailErrorCategories.Describe(category)) { ErrorCategory = category };
}
