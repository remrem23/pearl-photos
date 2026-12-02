namespace PearlPhotos.Media;

public enum LivePhotoMatchLevel
{
    /// <summary>Not the same Live Photo (or no evidence at all).</summary>
    None,

    /// <summary>Evidence contradicts a pair, or several files qualify: keep the files separate.</summary>
    Rejected,

    /// <summary>Filename, folder, capture time and Apple motion markers all agree; no identifier to confirm.</summary>
    Fallback,

    /// <summary>Both resources carry the same Apple content identifier.</summary>
    Strong
}

public sealed record LivePhotoMatch(LivePhotoMatchLevel Level, string Reason, long? CaptureDeltaMs = null);

/// <summary>A catalog file as the matcher sees it: where it lives and what Apple metadata it carries.</summary>
public sealed record LivePhotoFileFacts(
    string AssetId,
    string Directory,
    string FileName,
    StillLivePhotoEvidence? Still = null,
    MotionLivePhotoEvidence? Motion = null)
{
    public string Stem => Path.GetFileNameWithoutExtension(FileName);
}

/// <summary>
/// Decides whether a still image and a movie are the two resources of one Apple Live Photo.
/// The Apple content identifier decides whenever both files have one; a filename match alone never pairs.
/// </summary>
public static class LivePhotoMatcher
{
    /// <summary>Live Photo motion is about 1.5-3 s; anything much longer is a real video.</summary>
    public const long MaxMotionDurationMs = 6_000;

    /// <summary>Still and motion are captured together; Apple writes both timestamps within a second.</summary>
    public const long MaxCaptureDeltaMs = 2_000;

    public static LivePhotoMatch Evaluate(LivePhotoFileFacts still, LivePhotoFileFacts motion)
    {
        ArgumentNullException.ThrowIfNull(still);
        ArgumentNullException.ThrowIfNull(motion);
        var stillId = still.Still?.ContentIdentifier;
        var motionId = motion.Motion?.ContentIdentifier;

        if (stillId is not null && motionId is not null)
        {
            return string.Equals(stillId, motionId, StringComparison.Ordinal)
                ? new LivePhotoMatch(LivePhotoMatchLevel.Strong, "Apple content identifier matches.", CaptureDelta(still, motion))
                : new LivePhotoMatch(LivePhotoMatchLevel.Rejected, "Apple content identifiers differ.");
        }

        var sameFolder = string.Equals(still.Directory, motion.Directory, StringComparison.OrdinalIgnoreCase);
        var sameStem = string.Equals(still.Stem, motion.Stem, StringComparison.OrdinalIgnoreCase);
        if (!sameFolder || !sameStem)
        {
            return new LivePhotoMatch(LivePhotoMatchLevel.None, "Different folder or file name and no shared identifier.");
        }

        if (motion.Motion is not { LooksLikeLivePhotoMotion: true })
        {
            return new LivePhotoMatch(LivePhotoMatchLevel.None, "The movie has no Apple Live Photo markers; treated as a regular video.");
        }

        if (motion.Motion.DurationMs is > MaxMotionDurationMs)
        {
            return new LivePhotoMatch(LivePhotoMatchLevel.Rejected, $"The movie is {motion.Motion.DurationMs / 1000.0:0.#} s long; Live Photo motion is only a few seconds.");
        }

        var delta = CaptureDelta(still, motion);
        if (delta is null)
        {
            return new LivePhotoMatch(LivePhotoMatchLevel.Rejected, "Same name, but capture times are missing; kept separate.");
        }

        return delta <= MaxCaptureDeltaMs
            ? new LivePhotoMatch(LivePhotoMatchLevel.Fallback, "Same folder and name, Live Photo motion markers, capture times agree.", delta)
            : new LivePhotoMatch(LivePhotoMatchLevel.Rejected, $"Same name, but captured {delta / 1000.0:0.#} s apart.", delta);
    }

    /// <summary>
    /// Milliseconds between the two capture times. When only one side carries a time zone, the difference is
    /// taken modulo whole quarter hours (every real time-zone offset), so a missing zone does not hide a match.
    /// </summary>
    public static long? CaptureDelta(LivePhotoFileFacts still, LivePhotoFileFacts motion)
    {
        var stillEvidence = still.Still;
        var motionEvidence = motion.Motion;
        if (stillEvidence?.CaptureLocal is not { } stillLocal || motionEvidence is null)
        {
            return null;
        }

        if (motionEvidence.CreationDate is { } creation)
        {
            if (stillEvidence.CaptureUtc is { } stillUtc)
            {
                return (long)Math.Abs((stillUtc - creation).TotalMilliseconds);
            }

            // Apple's creation date carries the local wall clock; EXIF without an offset is the same wall clock.
            return (long)Math.Abs((stillLocal - creation.DateTime).TotalMilliseconds);
        }

        if (motionEvidence.CreationDateUtcFromHeader is { } headerUtc)
        {
            if (stillEvidence.CaptureUtc is { } stillUtc)
            {
                return (long)Math.Abs((stillUtc.UtcDateTime - headerUtc).TotalMilliseconds);
            }

            var raw = (long)Math.Abs((stillLocal - headerUtc).TotalMilliseconds);
            const long quarterHour = 15 * 60 * 1000;
            var remainder = raw % quarterHour;
            return raw <= 14 * 60 * 60 * 1000 + MaxCaptureDeltaMs ? Math.Min(remainder, quarterHour - remainder) : raw;
        }

        return null;
    }
}
