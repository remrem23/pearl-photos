namespace PearlPhotos.Storage;

internal static class FileNameSanitizer
{
    public static string SanitizeFileName(string filename)
    {
        if (string.IsNullOrWhiteSpace(filename))
        {
            return "asset";
        }

        var leafName = GetLeafName(filename);
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var sanitized = new char[leafName.Length];

        for (var index = 0; index < leafName.Length; index++)
        {
            var character = leafName[index];
            sanitized[index] = invalidCharacters.Contains(character) || char.IsControl(character)
                ? '_'
                : character;
        }

        var result = new string(sanitized).Trim().Trim('.');
        return string.IsNullOrWhiteSpace(result) ? "asset" : result;
    }

    /// <param name="keepCase">Keep the extension as written (a file's name in a folder the person sees: IMG_0001.HEIC stays
    /// IMG_0001.HEIC, T67); otherwise lower case, as the catalog and Pearl's own Originals names use it.</param>
    public static string GetSafeExtension(string filename, bool keepCase = false)
    {
        var extension = Path.GetExtension(GetLeafName(filename));
        if (string.IsNullOrWhiteSpace(extension))
        {
            return ".bin";
        }

        var body = new string(extension
            .Skip(1)
            .Where(char.IsAsciiLetterOrDigit)
            .ToArray());
        if (!keepCase)
        {
            body = body.ToLowerInvariant();
        }

        return string.IsNullOrWhiteSpace(body) ? ".bin" : $".{body}";
    }

    public static string SanitizePathSegment(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Path segment cannot be empty.", parameterName);
        }

        return SanitizeFileName(value);
    }

    private static string GetLeafName(string filename)
    {
        var normalized = filename.Replace('\\', '/');
        var lastSlash = normalized.LastIndexOf('/');
        return lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
    }
}
