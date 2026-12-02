using PearlPhotos.Core;

namespace PearlPhotos.Desktop;

public sealed class JobRowViewModel
{
    public JobRowViewModel(Job job)
    {
        Job = job;
    }

    public Job Job { get; }

    public string Id => Job.Id;

    public string ShortId => Job.Id.Length <= 8 ? Job.Id : Job.Id[..8];

    public string JobType => Job.JobType;

    public string AssetId => string.IsNullOrWhiteSpace(Job.AssetId) ? "-" : Job.AssetId;

    public string Status => Job.Status.ToString();

    public int Attempts => Job.AttemptCount;

    public int Priority => Job.Priority;

    public string Updated => DesktopMetadataFormatter.FormatDate(Job.UpdatedAtUtc);

    public string LastError => Job.LastError ?? "";
}
