using System.Security.Cryptography;
using System.Text;
using PearlPhotos.Core;

namespace PearlPhotos.Media;

/// <summary>
/// T130: Windows' players choose how to open a file by its extension, so a Live Photo's movie saved as ".HEIC" or ".JPG"
/// (some transfer programs do this) would never play. Such a movie is played from a copy named ".mov" in Pearl's own
/// temporary folder; the original is only read. Copies older than a day are removed when the next one is made.
/// </summary>
public static class PlayableMoviePath
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "PearlPhotos", "Movies");

    /// <summary>
    /// The path a player can open: <paramref name="path"/> itself for a file with a movie extension or that is no movie
    /// under a photo name; otherwise a ".mov" copy. Falls back to <paramref name="path"/> when the copy cannot be made.
    /// </summary>
    public static string For(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!MediaContentSniffer.IsMovieDisguiseExtension(Path.GetExtension(path)) || MediaContentSniffer.SniffFile(path) != SniffedContent.Movie)
        {
            return path;
        }

        try
        {
            var info = new FileInfo(path);
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")))[..24];
            Directory.CreateDirectory(Folder);
            var copy = Path.Combine(Folder, key + ".mov");
            if (!File.Exists(copy) || new FileInfo(copy).Length != info.Length)
            {
                RemoveOldCopies();
                var part = copy + ".part";
                File.Copy(path, part, overwrite: true);
                File.Move(part, copy, overwrite: true);
            }

            return copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    private static void RemoveOldCopies()
    {
        try
        {
            foreach (var old in new DirectoryInfo(Folder).EnumerateFiles("*.mov").Where(file => file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)))
            {
                old.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy still open in a player stays until next time.
        }
    }
}
