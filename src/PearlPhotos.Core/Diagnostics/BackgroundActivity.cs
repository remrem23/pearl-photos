namespace PearlPhotos.Core;

/// <summary>
/// T128: one piece of work Pearl is doing in the background, as the "What Pearl is doing now" panel shows it: what it is,
/// how far, about how long is left, whether it is paused, and the file it is on when it is stuck. The contract between
/// the Platform (who knows the work) and the Interface (who shows it).
/// </summary>
/// <param name="Kind">A stable name of the kind of work ("thumbnails", "details", "folder", "iphone", …).</param>
/// <param name="Title">What it is, in the person's words and language.</param>
/// <param name="Done">How much is done.</param>
/// <param name="Total">Of how much (0 or less: not known yet).</param>
/// <param name="Remaining">About how long is left, when it can be said.</param>
/// <param name="IsPaused">Paused (by the person, or waiting for something).</param>
/// <param name="CurrentItem">The file it is on, when it is stuck on one (else null).</param>
public sealed record BackgroundActivity(string Kind, string Title, long Done, long Total, TimeSpan? Remaining, bool IsPaused, string? CurrentItem);

/// <summary>The background work going on now, and the switch that pauses all of it.</summary>
public interface IBackgroundActivityFeed
{
    /// <summary>The work now, the main one first. Empty: Pearl is doing nothing.</summary>
    IReadOnlyList<BackgroundActivity> Snapshot();

    /// <summary>The work changed (any thread).</summary>
    event EventHandler? Changed;

    void PauseAll();

    void ResumeAll();
}
