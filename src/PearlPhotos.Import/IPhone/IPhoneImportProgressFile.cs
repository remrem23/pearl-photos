using System.Text.Json;

namespace PearlPhotos.Import;

/// <summary>
/// How the isolated helper and the desktop share an import's progress and a stop request: the helper replaces a small
/// JSON progress file after each item, and stops before the next item once the desktop creates the stop file. Both
/// files sit next to the request file (the helper refuses others) and the desktop removes them afterwards.
/// </summary>
public static class IPhoneImportProgressFile
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public static void Write(string path, IPhoneImportProgress progress)
    {
        // Replaced in one step, so a reader never sees half a file.
        var temporary = $"{path}.{Environment.ProcessId}.tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(progress, JsonOptions));
        File.Move(temporary, path, overwrite: true);
    }

    public static IPhoneImportProgress? TryRead(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<IPhoneImportProgress>(File.ReadAllText(path), JsonOptions)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Being replaced right now: the next read gets it.
            return null;
        }
    }

    /// <summary>
    /// The helper touches this file next to the progress file while it is still reading from the iPhone (between item
    /// reports, during a long video), so the desktop can tell a slow import from a hung one (T58).
    /// </summary>
    public static string HeartbeatPath(string progressPath) => $"{progressPath}.alive";

    /// <summary>The helper's check: a progress or stop file must be absent or next to the request file.</summary>
    public static bool IsBesideRequest(string requestPath, string? path)
        => path is null
           || (Path.IsPathFullyQualified(path)
               && string.Equals(
                   Path.GetDirectoryName(Path.GetFullPath(path)),
                   Path.GetDirectoryName(Path.GetFullPath(requestPath)),
                   StringComparison.OrdinalIgnoreCase));
}
