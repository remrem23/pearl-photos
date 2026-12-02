using PearlPhotos.Core;

namespace PearlPhotos.Media;

/// <summary>
/// Where cached thumbnails live inside the library's own Cache folder (never next to originals) and how
/// their key is built: asset id + source fingerprint (size and last write time) + size variant + renderer version.
/// A changed original gets a new fingerprint and therefore a new file; unchanged originals reuse the cache.
/// </summary>
public static class ThumbnailCacheLayout
{
    public static string Fingerprint(long size, long lastWriteTicksUtc)
    {
        // FNV-1a over the two numbers; a short stable token for file names and change detection.
        unchecked
        {
            var hash = 14695981039346656037UL;
            foreach (var value in new[] { (ulong)size, (ulong)lastWriteTicksUtc, (ulong)ThumbnailRenderer.CacheVersion })
            {
                for (var shift = 0; shift < 64; shift += 8)
                {
                    hash ^= (value >> shift) & 0xFF;
                    hash *= 1099511628211UL;
                }
            }

            return hash.ToString("x16");
        }
    }

    public static string? TryFingerprint(string sourcePath)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            return info.Exists ? Fingerprint(info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static string RelativePath(string assetId, ThumbnailSize size, string fingerprint)
    {
        var id = AssetId.Parse(assetId).Value;
        var shard = id.Length >= 2 ? id[..2] : "00";
        var variant = size == ThumbnailSize.Small ? "small" : "medium";
        return $"{LibraryPaths.ThumbnailCacheRelativePath}/v{ThumbnailRenderer.CacheVersion}/{variant}/{shard}/{id}_{fingerprint[..12]}.jpg";
    }

    public static string ToAbsolute(LibraryPaths paths, string relativePath)
        => AssetOriginalPathResolver.ResolveInsideDirectory(paths.Root, relativePath);
}
