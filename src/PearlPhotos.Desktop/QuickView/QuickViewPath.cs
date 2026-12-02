using System.IO;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop.QuickView;

public enum QuickViewFileState
{
    Ready,
    NotFound,
    Unsupported,
    Unreadable
}

/// <summary>The file Pearl was asked to show, checked before any window opens.</summary>
public sealed record QuickViewFileCheck(string Path, QuickViewFileState State)
{
    public bool IsReady => State == QuickViewFileState.Ready;

    /// <summary>A short title for the viewer's message when the file cannot be shown.</summary>
    public string Title => State switch
    {
        QuickViewFileState.NotFound => Strings.QuickView_FileGoneTitle,
        QuickViewFileState.Unsupported => Strings.QuickView_UnsupportedTitle,
        QuickViewFileState.Unreadable => Strings.QuickView_UnreadableTitle,
        _ => ""
    };

    public string Message => State switch
    {
        QuickViewFileState.NotFound => Strings.QuickView_FileGoneMessage,
        QuickViewFileState.Unsupported => Strings.QuickView_UnsupportedMessage,
        QuickViewFileState.Unreadable => Strings.QuickView_UnreadableMessage,
        _ => ""
    };
}

/// <summary>
/// Paths as Windows hands them over ("Open with", a double click, a command line): one argument, perhaps with spaces,
/// Cyrillic or emoji, a network share or longer than 260 characters. Normalized to a full path; nothing else is accepted.
/// </summary>
public static class QuickViewPath
{
    /// <summary>The longest path accepted (Windows' own limit for extended paths).</summary>
    public const int MaxLength = 32_767;

    /// <summary>The full path for <paramref name="raw"/>, or null when it is not a usable file path.</summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        // A quote left over from a badly quoted command line (`"C:\Photos\a b.jpg`) is not part of any Windows path.
        var text = raw.Trim().Trim('"').Trim();
        if (text.Length == 0 || text.Length > MaxLength || text.Any(char.IsControl))
        {
            return null;
        }

        if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            text = uri.LocalPath;
        }

        if (!Path.IsPathFullyQualified(text))
        {
            // Relative paths come only from a typed command line: resolved against the current folder, as Windows would.
            if (text.StartsWith('-') || text.StartsWith('/'))
            {
                return null;
            }
        }

        try
        {
            var full = Path.GetFullPath(text);
            return Path.IsPathFullyQualified(full) && !Path.EndsInDirectorySeparator(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// What a channel message may be: one full path and nothing else (no options, no lines, no commands). The receiving
    /// side runs this on every message, so a path is the only thing another process can hand to Pearl.
    /// </summary>
    public static bool IsAcceptableMessage(string? message)
        => message is { Length: > 0 and <= MaxLength }
           && !message.Any(char.IsControl)
           && Path.IsPathFullyQualified(message)
           && string.Equals(Normalize(message), message, StringComparison.Ordinal);

    public static QuickViewFileCheck Check(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new QuickViewFileCheck(path, Directory.Exists(path) ? QuickViewFileState.Unsupported : QuickViewFileState.NotFound);
            }

            if (!QuickViewFormats.IsSupported(path))
            {
                return new QuickViewFileCheck(path, QuickViewFileState.Unsupported);
            }

            return new QuickViewFileCheck(path, QuickViewFileState.Ready);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new QuickViewFileCheck(path, QuickViewFileState.Unreadable);
        }
    }
}
