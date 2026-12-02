using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface IIPhoneMediaScanner
{
    Task<IPhoneMediaScanResult> ScanAsync(
        LibraryPaths libraryPaths,
        IPhoneDeviceView device,
        CancellationToken cancellationToken = default);

    Task<IPhoneMediaScanResult> ScanFirstAvailableAsync(
        LibraryPaths libraryPaths,
        CancellationToken cancellationToken = default);
}
