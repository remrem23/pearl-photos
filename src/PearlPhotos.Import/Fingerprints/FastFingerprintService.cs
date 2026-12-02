using System.Security.Cryptography;
using System.Text;

namespace PearlPhotos.Import;

public sealed class FastFingerprintService : IFastFingerprintService
{
    public string CreateFingerprint(ImportCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        // Planning-only metadata fingerprint. Exact dedupe still requires SHA-256 after staging copy.
        var payload = string.Join(
            "|",
            "v1",
            candidate.OriginalFilename.Trim().ToLowerInvariant(),
            candidate.FileSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
            candidate.ModifiedAtUtc?.ToUniversalTime().ToString("O") ?? "no-modified-time",
            candidate.Extension.Trim().ToLowerInvariant(),
            candidate.MediaTypeGuess.ToString());
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
