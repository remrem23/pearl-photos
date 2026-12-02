using System.Reflection;

namespace PearlPhotos.Core;

/// <summary>
/// The version and channel of this build, from <c>Directory.Build.props</c> (T10). "0.9.0-beta.1+commit" reads
/// "0.9.0 Beta 1" in Settings and the channel "Beta".
/// </summary>
public static class PearlRelease
{
    /// <summary>The version without the commit, for example <c>0.9.0-beta.1</c>.</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>Beta, Release Candidate, or Release.</summary>
    public static string Channel => ChannelOf(Version);

    /// <summary>What a person reads: <c>0.9.0 Beta 1</c>.</summary>
    public static string DisplayVersion => Display(Version);

    public static string ChannelOf(string version)
    {
        var label = version.Split('-', 2) is [_, var suffix] ? suffix.Split('.')[0] : "";
        return label.ToLowerInvariant() switch
        {
            "beta" => "Beta",
            "rc" => "Release Candidate",
            "" => "Release",
            var other => other
        };
    }

    public static string Display(string version)
    {
        var parts = version.Split('-', 2);
        if (parts.Length == 1)
        {
            return parts[0];
        }

        var suffix = parts[1].Split('.', 2);
        return suffix.Length == 2 ? $"{parts[0]} {ChannelOf(version)} {suffix[1]}" : $"{parts[0]} {ChannelOf(version)}";
    }

    private static string ReadVersion()
    {
        var assembly = typeof(PearlRelease).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                            ?? assembly.GetName().Version?.ToString(3)
                            ?? "0.0.0";
        return informational.Split('+', 2)[0];
    }
}
