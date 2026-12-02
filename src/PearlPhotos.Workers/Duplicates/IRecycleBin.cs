namespace PearlPhotos.Workers;

public sealed record RecycleBinAvailability(bool IsAvailable, string? Reason)
{
    public static RecycleBinAvailability Available { get; } = new(true, null);

    public static RecycleBinAvailability Unavailable(string reason) => new(false, reason);
}

public enum RecycleStatus
{
    /// <summary>Windows confirmed the file is in the Recycle Bin, and it is gone from its folder.</summary>
    Recycled,

    /// <summary>The file is still where it was; nothing happened to it.</summary>
    NotMoved,

    /// <summary>
    /// The file left its folder but Windows did not confirm it is in the Recycle Bin. Must never happen; treated as an
    /// incident (the operation stops and the person is told to look in the Recycle Bin).
    /// </summary>
    GoneWithoutConfirmation,

    /// <summary>Windows did not finish in time; Pearl stopped waiting. The file may still move later.</summary>
    TimedOut
}

/// <summary>Outcome for one file.</summary>
public sealed record RecycleOutcome(string Path, RecycleStatus Status, string? Reason)
{
    public bool Recycled => Status == RecycleStatus.Recycled;

    /// <summary>
    /// For <see cref="RecycleStatus.TimedOut"/>: completes with the real outcomes once the Windows operation that kept
    /// running in the background has finished.
    /// </summary>
    public Task<IReadOnlyList<RecycleOutcome>>? LateResult { get; init; }
}

/// <summary>
/// Moves files into the Windows Recycle Bin, and only there. An implementation must never delete a file permanently:
/// when Windows cannot put a file in the Recycle Bin, the file stays where it is and the outcome says why.
/// </summary>
public interface IRecycleBin
{
    /// <summary>Whether a file of this size at this path would go to the Recycle Bin (checked before offering the choice).</summary>
    RecycleBinAvailability Check(string path, long size);

    /// <summary>
    /// Moves the files of one copy (a photo and its Live Photo movie) to the Recycle Bin in one Windows operation, silently.
    /// Returns one outcome per path, in order.
    /// </summary>
    IReadOnlyList<RecycleOutcome> MoveToRecycleBin(IReadOnlyList<string> paths);
}
