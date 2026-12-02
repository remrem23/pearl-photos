using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class LibraryLockServiceTests
{
    [Fact]
    public async Task AcquireAsync_writes_status_and_releases_lock()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            var service = new LibraryLockService();

            await using (var handle = await service.AcquireAsync(
                             paths,
                             LibraryLockMode.Write,
                             LibraryLockOptions.Default(LibraryLockMode.Write) with { Owner = "test-owner" }))
            {
                Assert.Equal(LibraryLockMode.Write, handle.Mode);
                Assert.True(await service.IsLockedAsync(paths));
                var status = await service.GetStatusAsync(paths);
                Assert.True(status.IsLocked);
                Assert.Equal("test-owner", status.Metadata?.Owner);
                Assert.True(File.Exists(status.MetadataFilePath));
            }

            var released = await service.GetStatusAsync(paths);
            Assert.False(released.IsLocked);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task AcquireAsync_second_exclusive_lock_times_out_until_first_is_released()
    {
        var paths = await TestLibraryFactory.CreateLayoutAsync();
        try
        {
            Directory.CreateDirectory(paths.Database);
            var service = new LibraryLockService();
            await using var first = new FileStream(
                LibraryLockService.GetLockFilePath(paths),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);

            var exception = await Assert.ThrowsAsync<LibraryLockException>(() => service.AcquireAsync(
                paths,
                LibraryLockMode.MigrationExclusive,
                LibraryLockOptions.Default(LibraryLockMode.MigrationExclusive) with
                {
                    Owner = "second",
                    AllowWait = true,
                    Timeout = TimeSpan.FromMilliseconds(150)
                }));
            Assert.Contains("Library is busy", exception.Message, StringComparison.OrdinalIgnoreCase);

            await first.DisposeAsync();
            await using var afterRelease = await service.AcquireAsync(
                paths,
                LibraryLockMode.MigrationExclusive,
                LibraryLockOptions.Default(LibraryLockMode.MigrationExclusive) with { Owner = "after-release" });
            Assert.Equal("after-release", afterRelease.Owner);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }
}
