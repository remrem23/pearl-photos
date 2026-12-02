using System.Globalization;
using System.IO;
using System.Text;

namespace PearlPhotos.Desktop;

/// <summary>
/// Long names and paths shortened for one line (T56, P12): a path loses its middle, so its start (the drive or
/// \\server\share) and its end (the folder's own name) stay ("C:\Users\…\Отпуск 2024"); a name loses its middle too. The
/// cut never splits an emoji or another character outside the BMP (no "�"), and a network path keeps its "\\". The whole
/// text belongs in the tooltip beside it. Counts are in characters as the person reads them (text elements).
/// </summary>
public static class TextFit
{
    private const string Ellipsis = "…";

    /// <summary>"D:\Photos\…\Trips\Summer 2024", "\\nas\photos\…\Отпуск 2024 🏖".</summary>
    public static string ShortenPath(string? path, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(path) || Length(path) <= maxLength)
        {
            return path ?? "";
        }

        var separator = path.Contains('\\') || !path.Contains('/') ? '\\' : '/';
        var (root, rest) = SplitRoot(path, separator);
        var parts = rest.Split(separator, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return ShortenMiddle(path, maxLength);
        }

        var last = parts[^1];
        // The start (root and, room permitting, the first folder) and the end (the last two folders, then one).
        // A relative path has no root: its first two folders are its start.
        foreach (var headCount in root.Length == 0 ? new[] { 2, 1, 0 } : new[] { 1, 0 })
        {
            if (headCount >= parts.Length - 1 && headCount > 0)
            {
                continue;
            }

            var head = root + string.Join(separator, parts.Take(headCount));
            for (var keep = Math.Min(2, parts.Length - headCount); keep >= 1; keep--)
            {
                var tail = string.Join(separator, parts.TakeLast(keep));
                var candidate = Join(head, separator, tail);
                if (Length(candidate) <= maxLength)
                {
                    return candidate;
                }
            }
        }

        // Even the folder's own name is too long: the root, "…", and that name's start and end.
        var rootPart = root.Length > 0 ? root : "";
        var room = maxLength - Length(rootPart) - 2;
        return room >= 8
            ? $"{rootPart}{Ellipsis}{separator}{ShortenMiddle(last, room)}"
            : ShortenMiddle(last, maxLength);
    }

    /// <summary>"Мой 📱 iPhone 15 Pro…очень длинное имя": the start and the end, the middle as "…".</summary>
    public static string ShortenMiddle(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || Length(text) <= maxLength)
        {
            return text ?? "";
        }

        if (maxLength <= 1)
        {
            return Ellipsis;
        }

        var keep = maxLength - 1;
        var tail = keep / 2;
        var head = keep - tail;
        return TakeFirst(text, head).TrimEnd() + Ellipsis + TakeLast(text, tail).TrimStart();
    }

    /// <summary>"Reading photo de…": the start, then "…".</summary>
    public static string ShortenEnd(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || Length(text) <= maxLength)
        {
            return text ?? "";
        }

        return TakeFirst(text, Math.Max(0, maxLength - 1)).TrimEnd() + Ellipsis;
    }

    /// <summary>Characters as read (an emoji, a letter with its accent: one each).</summary>
    public static int Length(string text) => new StringInfo(text).LengthInTextElements;

    private static string TakeFirst(string text, int count)
    {
        var info = new StringInfo(text);
        return count >= info.LengthInTextElements ? text : info.SubstringByTextElements(0, Math.Max(0, count));
    }

    private static string TakeLast(string text, int count)
    {
        var info = new StringInfo(text);
        var length = info.LengthInTextElements;
        return count >= length ? text : count <= 0 ? "" : info.SubstringByTextElements(length - count);
    }

    private static string Join(string head, char separator, string tail)
        => head.Length == 0 ? $"{Ellipsis}{separator}{tail}"
            : head.EndsWith(separator) ? $"{head}{Ellipsis}{separator}{tail}"
            : $"{head}{separator}{Ellipsis}{separator}{tail}";

    /// <summary>"C:\" or "\\server\share\" (a network path keeps its two backslashes and its share), and the rest.</summary>
    private static (string Root, string Remainder) SplitRoot(string path, char separator)
    {
        if (separator == '\\' && path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = path[2..].Split('\\');
            if (parts.Length >= 2)
            {
                var root = new StringBuilder(@"\\").Append(parts[0]).Append('\\').Append(parts[1]).Append('\\').ToString();
                return (root, string.Join('\\', parts.Skip(2)));
            }

            return (@"\\", path[2..]);
        }

        try
        {
            var root = Path.GetPathRoot(path) ?? "";
            return (root, path[root.Length..]);
        }
        catch (ArgumentException)
        {
            return ("", path);
        }
    }
}
