using System.Security.Principal;
using System.Text;

namespace PearlPhotos.Tests;

/// <summary>
/// Finds a file in this user's Windows Recycle Bin by its original path (the "$I" record next to the "$R" content) and
/// puts it back, so tests prove the file really is in the Recycle Bin and leave nothing behind. Synthetic files only.
/// </summary>
internal static class RecycleBinTestHelper
{
    public sealed record RecycledFile(string InfoPath, string ContentPath, string OriginalPath, long Size);

    public static RecycledFile? Find(string originalPath)
    {
        var full = Path.GetFullPath(originalPath);
        var root = Path.GetPathRoot(full)!;
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        var bin = Path.Combine(root, "$Recycle.Bin", sid);
        if (!Directory.Exists(bin))
        {
            return null;
        }

        foreach (var info in Directory.EnumerateFiles(bin, "$I*"))
        {
            var record = Read(info);
            if (record is not null && string.Equals(record.Value.Path, full, StringComparison.OrdinalIgnoreCase))
            {
                var content = Path.Combine(bin, "$R" + Path.GetFileName(info)[2..]);
                if (File.Exists(content))
                {
                    return new RecycledFile(info, content, record.Value.Path, record.Value.Size);
                }
            }
        }

        return null;
    }

    /// <summary>Moves the file back to where it was deleted from (what "Restore" in Explorer does) and drops the record.</summary>
    public static void Restore(RecycledFile file)
    {
        EnsureTestFile(file);
        Directory.CreateDirectory(Path.GetDirectoryName(file.OriginalPath)!);
        File.Move(file.ContentPath, file.OriginalPath);
        File.Delete(file.InfoPath);
    }

    /// <summary>Removes a test file from the Recycle Bin (synthetic test data only).</summary>
    public static void Purge(RecycledFile file)
    {
        EnsureTestFile(file);
        File.Delete(file.ContentPath);
        File.Delete(file.InfoPath);
    }

    /// <summary>Only records of files the tests created under %TEMP%\PearlPhotos.Tests may be restored or removed.</summary>
    private static void EnsureTestFile(RecycledFile file)
    {
        var testRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests")) + Path.DirectorySeparatorChar;
        var original = Path.GetFullPath(file.OriginalPath);
        var bin = Path.GetFullPath(Path.Combine(Path.GetPathRoot(original)!, "$Recycle.Bin")) + Path.DirectorySeparatorChar;
        if (!original.StartsWith(testRoot, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFullPath(file.InfoPath).StartsWith(bin, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFullPath(file.ContentPath).StartsWith(bin, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Refusing to touch a Recycle Bin record that is not a test file: {file.OriginalPath}");
        }
    }

    private static (string Path, long Size)? Read(string infoPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(infoPath);
            var version = BitConverter.ToInt64(bytes, 0);
            var size = BitConverter.ToInt64(bytes, 8);
            if (version == 2)
            {
                var chars = BitConverter.ToInt32(bytes, 24);
                return (Encoding.Unicode.GetString(bytes, 28, (chars - 1) * 2), size);
            }

            if (version == 1)
            {
                return (Encoding.Unicode.GetString(bytes, 24, 520).TrimEnd('\0'), size);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return null;
    }
}
