using PearlPhotos.Core;
using PearlPhotos.Import;

namespace PearlPhotos.Tests;

public sealed class FastFingerprintServiceTests
{
    [Fact]
    public void Same_metadata_creates_same_fingerprint()
    {
        var service = new FastFingerprintService();
        var candidate = CreateCandidate("photo.jpg", 123, DateTimeOffset.Parse("2024-01-02T03:04:05Z"));

        var first = service.CreateFingerprint(candidate);
        var second = service.CreateFingerprint(candidate with { CandidateId = "another-id" });

        Assert.Equal(first, second);
    }

    [Fact]
    public void Changed_name_size_or_timestamp_changes_fingerprint()
    {
        var service = new FastFingerprintService();
        var candidate = CreateCandidate("photo.jpg", 123, DateTimeOffset.Parse("2024-01-02T03:04:05Z"));
        var original = service.CreateFingerprint(candidate);

        Assert.NotEqual(original, service.CreateFingerprint(candidate with { OriginalFilename = "other.jpg" }));
        Assert.NotEqual(original, service.CreateFingerprint(candidate with { FileSize = 124 }));
        Assert.NotEqual(original, service.CreateFingerprint(candidate with { ModifiedAtUtc = DateTimeOffset.Parse("2024-01-03T03:04:05Z") }));
    }

    [Fact]
    public void Fingerprint_is_metadata_only_and_not_exact_dedupe()
    {
        var service = new FastFingerprintService();
        var candidate = CreateCandidate("photo.jpg", 123, DateTimeOffset.Parse("2024-01-02T03:04:05Z"));

        var fingerprint = service.CreateFingerprint(candidate);

        Assert.Equal(64, fingerprint.Length);
        Assert.DoesNotContain("sha256", fingerprint, StringComparison.OrdinalIgnoreCase);
    }

    private static ImportCandidate CreateCandidate(string filename, long fileSize, DateTimeOffset modifiedAtUtc)
        => new(
            CandidateId: "candidate-1",
            SourceType: ImportSourceType.Folder,
            SourcePath: $"C:/source/{filename}",
            SourceName: "source",
            OriginalFilename: filename,
            Extension: Path.GetExtension(filename).TrimStart('.').ToLowerInvariant(),
            FileSize: fileSize,
            MediaTypeGuess: MediaType.Photo,
            ModifiedAtUtc: modifiedAtUtc);
}
