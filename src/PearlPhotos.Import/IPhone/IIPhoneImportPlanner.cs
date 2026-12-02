using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface IIPhoneImportPlanner
{
    Task<IPhoneMediaScanResult> PlanAsync(
        LibraryPaths libraryPaths,
        IPhoneMediaScanResult rawScan,
        CancellationToken cancellationToken = default);
}
