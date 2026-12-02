using PearlPhotos.Media;

namespace PearlPhotos.Tests;

public sealed class FileHashServiceTests
{
    [Fact]
    public async Task ComputeSha256Async_matches_known_value()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(root);
            var file = Path.Combine(root, "fixture.txt");
            await File.WriteAllTextAsync(file, "abc");
            var service = new FileHashService();

            var hash = await service.ComputeSha256Async(file);

            Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task ComputeSha256Async_streams_large_temp_file()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(root);
            var file = Path.Combine(root, "large.bin");
            var buffer = Enumerable.Range(0, 2 * 1024 * 1024)
                .Select(index => (byte)(index % 251))
                .ToArray();
            await File.WriteAllBytesAsync(file, buffer);
            var service = new FileHashService();

            var hash = await service.ComputeSha256Async(file);

            Assert.Equal(64, hash.Length);
            Assert.Equal(hash.ToLowerInvariant(), hash);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task ComputeSha256Async_missing_file_throws_clear_exception()
    {
        var service = new FileHashService();
        var missing = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", Guid.NewGuid().ToString("N"), "missing.jpg");

        var exception = await Assert.ThrowsAsync<FileNotFoundException>(() => service.ComputeSha256Async(missing));

        Assert.Contains("File to hash was not found", exception.Message, StringComparison.Ordinal);
    }
}
