using System.Globalization;

namespace PearlPhotos.Core;

/// <summary>
/// T119: a Pearl version as its release tag writes it (<c>v0.9.0-beta.5</c>) or as the build knows it (<c>0.9.0-beta.5</c>).
/// Compared as numbers, the way semantic versions are: 0.9.0-beta.10 is newer than 0.9.0-beta.5, and 0.9.0 is newer than
/// any 0.9.0-beta.N. A tag that is not a version is not parsed (no newer version is assumed then).
/// </summary>
public sealed record PearlVersion(int Major, int Minor, int Patch, IReadOnlyList<string> PreRelease) : IComparable<PearlVersion>
{
    public static bool TryParse(string? text, out PearlVersion version)
    {
        version = null!;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        // Build metadata ("+abc123") does not count.
        value = value.Split('+', 2)[0];
        var parts = value.Split('-', 2);
        var numbers = parts[0].Split('.');
        if (numbers.Length != 3 || !numbers.All(IsNumber))
        {
            return false;
        }

        var preRelease = parts.Length == 2 ? parts[1].Split('.') : [];
        if (parts.Length == 2 && (preRelease.Length == 0 || preRelease.Any(identifier => identifier.Length == 0 || !identifier.All(char.IsAsciiLetterOrDigit))))
        {
            return false;
        }

        version = new PearlVersion(Number(numbers[0]), Number(numbers[1]), Number(numbers[2]), preRelease);
        return true;
    }

    public bool IsPreRelease => PreRelease.Count > 0;

    public int CompareTo(PearlVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var core = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (core != 0)
        {
            return core;
        }

        // A release is newer than its betas.
        if (!IsPreRelease || !other.IsPreRelease)
        {
            return IsPreRelease == other.IsPreRelease ? 0 : IsPreRelease ? -1 : 1;
        }

        for (var index = 0; index < Math.Min(PreRelease.Count, other.PreRelease.Count); index++)
        {
            var mine = PreRelease[index];
            var theirs = other.PreRelease[index];
            var mineNumber = IsNumber(mine);
            var theirsNumber = IsNumber(theirs);
            var order = (mineNumber, theirsNumber) switch
            {
                (true, true) => decimal.Parse(mine, CultureInfo.InvariantCulture).CompareTo(decimal.Parse(theirs, CultureInfo.InvariantCulture)),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(mine.ToLowerInvariant(), theirs.ToLowerInvariant())
            };
            if (order != 0)
            {
                return order;
            }
        }

        return PreRelease.Count.CompareTo(other.PreRelease.Count);
    }

    public bool IsNewerThan(PearlVersion other) => CompareTo(other) > 0;

    /// <summary><c>0.9.0-beta.6</c>: as the build writes it.</summary>
    public override string ToString()
        => FormattableString.Invariant($"{Major}.{Minor}.{Patch}") + (IsPreRelease ? "-" + string.Join('.', PreRelease) : "");

    /// <summary>What a person reads: <c>0.9.0 Beta 6</c>.</summary>
    public string Display => PearlRelease.Display(ToString());

    private static bool IsNumber(string text) => text.Length is > 0 and < 10 && text.All(char.IsAsciiDigit);

    private static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);
}
