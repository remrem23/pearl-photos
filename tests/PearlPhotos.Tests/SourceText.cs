using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Tests;

/// <summary>
/// Reads a source file as a person would read its words (T86): in XAML, {x:Static loc:Strings.Key} becomes the English
/// text as it was written in the attribute before the words moved to Strings.resx; in C#, Strings.Key becomes the English
/// text in quotes. Tests that look for a page's words in its source keep reading them.
/// </summary>
internal static partial class SourceText
{
    private static readonly ResourceManager Resources = new("PearlPhotos.Core.Localization.Strings", typeof(Strings).Assembly);

    public static string Read(string path)
    {
        var text = File.ReadAllText(path);
        if (path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
        {
            return XamlReference().Replace(text, match => EscapeXml(English(match.Groups[1].Value)));
        }

        if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return CodeReference().Replace(text, match => EscapeCode(English(match.Groups[1].Value)));
        }

        return text;
    }

    public static string English(string key)
        => Resources.GetString(key, CultureInfo.InvariantCulture) ?? throw new KeyNotFoundException($"Strings.resx has no {key}.");

    private static string EscapeXml(string value)
        => value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

    private static string EscapeCode(string value)
        => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    [GeneratedRegex(@"\{x:Static\s+loc:Strings\.([A-Za-z0-9_]+)\}")]
    private static partial Regex XamlReference();

    // Strings.Key, not Strings.Culture or Strings.ResourceManager (not words).
    [GeneratedRegex(@"(?<![A-Za-z0-9_.])(?:PearlPhotos\.Core\.Localization\.)?Strings\.(?!Culture\b|ResourceManager\b)([A-Za-z0-9_]+)\b")]
    private static partial Regex CodeReference();
}
