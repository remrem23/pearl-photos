using PearlPhotos.Core;
using Xunit.Abstractions;

namespace PearlPhotos.Tests;

/// <summary>
/// One file read through FILE_ID_INFO (64-bit volume serial, 128-bit id) and through the classic file information
/// (32-bit serial, 64-bit index) must be recognised as the same file.
/// </summary>
public sealed class FileIdentityTests(ITestOutputHelper output)
{
    private static readonly FileIdentity Full = new(0x1234_5678_9ABC_DEF0, 0, 0x0005_0000_0000_1234);

    [Fact]
    public void The_short_form_of_a_file_matches_its_full_form()
    {
        var classic = new FileIdentity(0x9ABC_DEF0, 0, 0x0005_0000_0000_1234);

        Assert.True(FileIdentity.SameFile(Full, classic));
        Assert.True(FileIdentity.SameFile(classic, Full));
        Assert.True(FileIdentity.SameFile(Full, Full));
    }

    [Fact]
    public void Different_files_or_volumes_do_not_match()
    {
        Assert.False(FileIdentity.SameFile(Full, new FileIdentity(0x9ABC_DEF0, 0, 0x0005_0000_0000_1235)));
        Assert.False(FileIdentity.SameFile(Full, new FileIdentity(0x9ABC_DEF1, 0, 0x0005_0000_0000_1234)));
        Assert.False(FileIdentity.SameFile(Full, new FileIdentity(0x1234_5678_9ABC_DEF1, 0, 0x0005_0000_0000_1234)));

        // Two full 128-bit ids (ReFS) that differ only in the upper half are different files.
        var refsA = new FileIdentity(0x1234_5678_9ABC_DEF0, 7, 42);
        var refsB = new FileIdentity(0x1234_5678_9ABC_DEF0, 8, 42);
        Assert.False(FileIdentity.SameFile(refsA, refsB));
    }

    [Fact]
    public void A_real_file_read_both_ways_is_one_file()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "a.bin");
            var other = Path.Combine(folder, "b.bin");
            File.WriteAllBytes(path, [1, 2, 3]);
            File.WriteAllBytes(other, [1, 2, 3]);

            var full = FileSystemLinks.TryGetIdentity(path)!.Value;
            var classic = FileSystemLinks.TryGetClassicIdentity(path)!.Value;
            output.WriteLine($"full {full}, classic {classic}");

            Assert.True(FileIdentity.SameFile(full, classic));
            Assert.False(FileIdentity.SameFile(full, FileSystemLinks.TryGetIdentity(other)!.Value));
            Assert.False(FileIdentity.SameFile(classic, FileSystemLinks.TryGetClassicIdentity(other)!.Value));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    /// <summary>
    /// Manual: the same local file through the administrative share \\localhost\c$ (needs that share; set
    /// PEARL_TEST_LOCALHOST_SHARE=1). Both forms through both paths must be one file.
    /// </summary>
    [Fact]
    public void The_same_file_through_a_localhost_share_is_one_file()
    {
        if (Environment.GetEnvironmentVariable("PEARL_TEST_LOCALHOST_SHARE") != "1")
        {
            return;
        }

        var folder = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(folder);
        try
        {
            var local = Path.Combine(folder, "shared.bin");
            File.WriteAllBytes(local, [4, 5, 6]);
            var unc = $@"\\localhost\{local[0]}${local[2..]}";
            var identities = new[]
            {
                FileSystemLinks.TryGetIdentity(local)!.Value,
                FileSystemLinks.TryGetClassicIdentity(local)!.Value,
                FileSystemLinks.TryGetIdentity(unc)!.Value,
                FileSystemLinks.TryGetClassicIdentity(unc)!.Value
            };
            output.WriteLine(string.Join(Environment.NewLine, identities.Select(identity => identity.ToString())));

            foreach (var a in identities)
            {
                foreach (var b in identities)
                {
                    Assert.True(FileIdentity.SameFile(a, b), $"{a} vs {b}");
                }
            }
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }
}
