namespace PearlPhotos.Core;

/// <summary>
/// Lightweight full-result date index used by the catalog scrollbar without loading asset rows.
/// </summary>
public sealed record LibraryDateTimelineEntry(
    int Year,
    int Month,
    long StartIndex,
    long ItemCount,
    long TotalCount)
{
    public double NormalizedPosition
        => TotalCount <= 1 ? 0d : Math.Clamp(StartIndex / (double)(TotalCount - 1), 0d, 1d);
}
