namespace PearlPhotos.Core;

/// <summary>
/// Validation result for local library layout and manifest checks.
/// </summary>
public sealed record LibraryValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public static LibraryValidationResult Valid(IReadOnlyList<string>? warnings = null)
        => new(true, Array.Empty<string>(), warnings ?? Array.Empty<string>());

    public static LibraryValidationResult From(IReadOnlyList<string> errors, IReadOnlyList<string>? warnings = null)
        => new(errors.Count == 0, errors, warnings ?? Array.Empty<string>());
}
