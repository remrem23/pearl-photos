using PearlPhotos.Core;

namespace PearlPhotos.Media;

public sealed class ExifToolMetadataExtractor : IMetadataExtractor
{
    private readonly IExifToolRunner runner;
    private readonly IExifToolJsonParser parser;

    public ExifToolMetadataExtractor(IExifToolRunner? runner = null, IExifToolJsonParser? parser = null, ExifToolOptions? options = null)
    {
        this.runner = runner ?? new ExifToolRunner(options);
        this.parser = parser ?? new ExifToolJsonParser();
    }

    public async Task<MetadataExtractionResult> ExtractAsync(
        LibraryPaths paths,
        Asset asset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(asset);

        try
        {
            var sourcePath = AssetOriginalPathResolver.ResolveAbsolutePath(paths, asset);
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                return MetadataExtractionResult.Failed(asset.Id, "MetadataSourceMissing", $"Original file was not found: {asset.LibraryPath}");
            }

            var json = await runner.ReadJsonAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            var metadata = parser.Parse(asset.Id, json);
            return MetadataExtractionResult.Succeeded(metadata);
        }
        catch (ExifToolException ex)
        {
            return MetadataExtractionResult.Failed(asset.Id, ex.ErrorCode, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return MetadataExtractionResult.Failed(asset.Id, "MetadataReadFailed", ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return MetadataExtractionResult.Failed(asset.Id, "MetadataPathInvalid", ex.Message);
        }
    }

}
