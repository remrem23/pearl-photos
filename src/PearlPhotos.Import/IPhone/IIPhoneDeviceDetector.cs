using PearlPhotos.Core;

namespace PearlPhotos.Import;

public interface IIPhoneDeviceDetector
{
    Task<IPhoneDetectionResult> DetectAsync(CancellationToken cancellationToken = default);
}
