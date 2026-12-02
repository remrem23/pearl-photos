using PearlPhotos.Core.Localization;

namespace PearlPhotos.Media;

public static class MetadataExtractorFactory
{
    public static IMetadataExtractor CreateDefault(ExifToolOptions? options = null)
    {
        var resolvedOptions = options ?? new ExifToolOptions();
        var builtIn = new MagickMetadataExtractor();
        return ExifToolRunner.TryResolveExecutablePath(resolvedOptions, out _)
            ? new PrimaryFallbackMetadataExtractor(
                new ExifToolMetadataExtractor(options: resolvedOptions),
                builtIn)
            : builtIn;
    }

    public static string DescribeAvailability(ExifToolOptions? options = null)
        => ExifToolRunner.TryResolveExecutablePath(options ?? new ExifToolOptions(), out var path)
            ? $"ExifTool: {path}"
            : Strings.Media_BuiltInExifReader;

    private sealed class PrimaryFallbackMetadataExtractor : IMetadataExtractor
    {
        private readonly IMetadataExtractor primary;
        private readonly IMetadataExtractor fallback;

        public PrimaryFallbackMetadataExtractor(IMetadataExtractor primary, IMetadataExtractor fallback)
        {
            this.primary = primary;
            this.fallback = fallback;
        }

        public async Task<PearlPhotos.Core.MetadataExtractionResult> ExtractAsync(
            PearlPhotos.Core.LibraryPaths paths,
            PearlPhotos.Core.Asset asset,
            CancellationToken cancellationToken = default)
        {
            var result = await primary.ExtractAsync(paths, asset, cancellationToken).ConfigureAwait(false);
            return result.Success
                ? result
                : await fallback.ExtractAsync(paths, asset, cancellationToken).ConfigureAwait(false);
        }
    }
}
