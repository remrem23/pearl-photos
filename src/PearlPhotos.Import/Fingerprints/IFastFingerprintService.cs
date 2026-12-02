namespace PearlPhotos.Import;

public interface IFastFingerprintService
{
    /// <summary>
    /// Creates a metadata-only planning fingerprint. This is not exact duplicate detection.
    /// </summary>
    string CreateFingerprint(ImportCandidate candidate);
}
