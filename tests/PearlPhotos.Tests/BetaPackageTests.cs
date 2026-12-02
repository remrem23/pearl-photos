using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>T10: the beta's version and channel, and where a library may not live.</summary>
public sealed class BetaPackageTests
{
    [Theory]
    [InlineData("0.9.0-beta.1", "Beta", "0.9.0 Beta 1")]
    [InlineData("0.1.0-rc.1", "Release Candidate", "0.1.0 Release Candidate 1")]
    [InlineData("1.0.0", "Release", "1.0.0")]
    public void Versions_read_as_people_say_them(string version, string channel, string display)
    {
        Assert.Equal(channel, PearlRelease.ChannelOf(version));
        Assert.Equal(display, PearlRelease.Display(version));
    }

    [Fact]
    public void This_build_is_the_beta()
    {
        Assert.Equal("0.9.0-beta.14", PearlRelease.Version);
        Assert.Equal("Beta", PearlRelease.Channel);
        Assert.Equal("0.9.0 Beta 14", PearlRelease.DisplayVersion);
    }

    [Fact]
    public void A_library_inside_the_unzipped_program_folder_is_allowed_with_a_warning()
    {
        var package = TestLibraryFactory.CreateTempLibraryPath();
        var before = LibraryLocationPolicy.ProgramFolder;
        try
        {
            var desktop = Path.Combine(package, "Desktop");
            Directory.CreateDirectory(desktop);
            File.WriteAllText(Path.Combine(package, "RELEASE_MANIFEST.json"), "{}");

            // The unzipped folder, not just the exe's own folder: Cli, Docs and the rest go when a new version is unzipped.
            Assert.Equal(Path.TrimEndingDirectorySeparator(package), LibraryLocationPolicy.FindProgramFolder(desktop + Path.DirectorySeparatorChar));
            LibraryLocationPolicy.ProgramFolder = LibraryLocationPolicy.FindProgramFolder(desktop);

            // T117 (the owner): not refused any more; marked, so the Desktop warns before it is used.
            foreach (var inside in new[] { Path.Combine(package, "Library"), Path.Combine(desktop, "Library") })
            {
                var check = LibraryLocationPolicy.Check(inside);
                Assert.False(check.IsRefused, inside);
                Assert.True(check.IsInsideProgramFolder, inside);
            }

            // The program folder itself has other files: refused by the usual rule.
            Assert.Equal(LibraryLocationKind.NotEmpty, LibraryLocationPolicy.Check(package).Kind);
            Assert.False(LibraryLocationPolicy.Check(package + "-library").IsInsideProgramFolder);
            LibraryLocationPolicy.EnsureCanCreateOrOpen(Path.Combine(package, "Library"));
        }
        finally
        {
            LibraryLocationPolicy.ProgramFolder = before;
            TestLibraryFactory.DeleteTempLibrary(package);
        }
    }

    [Fact]
    public void Without_a_release_manifest_the_program_folder_is_the_exe_folder()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var bin = Path.Combine(folder, "bin");
            Directory.CreateDirectory(bin);
            Assert.Equal(bin, LibraryLocationPolicy.FindProgramFolder(bin));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    // T11: unzipped to a folder this account cannot write (Program Files, a read-only share), or a library chosen there.
    [Fact]
    public async Task A_library_folder_Windows_does_not_let_us_write_says_so()
    {
        var parent = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(parent);
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(
            user,
            System.Security.AccessControl.FileSystemRights.Write | System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles,
            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
            System.Security.AccessControl.PropagationFlags.None,
            System.Security.AccessControl.AccessControlType.Deny);
        var directory = new DirectoryInfo(parent);
        var security = directory.GetAccessControl();
        security.AddAccessRule(deny);
        directory.SetAccessControl(security);
        try
        {
            var root = Path.Combine(parent, "My Library");
            var error = await Assert.ThrowsAsync<LibraryNotWritableException>(() => new LibraryLayoutService().CreateLayoutAsync(root));
            Assert.Equal(LibraryLayoutService.CannotWriteMessage(Path.GetFullPath(root)), error.Message);
            Assert.Contains("can't write in this folder", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            security.RemoveAccessRule(deny);
            directory.SetAccessControl(security);
            TestLibraryFactory.DeleteTempLibrary(parent);
        }
    }

    // T11: without a codec the viewer says what to install; on Windows N, where no video plays, the Media Feature Pack.
    [Fact]
    public void A_video_Windows_cannot_play_says_what_to_install()
    {
        var before = PearlPhotos.Desktop.VideoFormats.HasMediaFoundation;
        try
        {
            PearlPhotos.Desktop.VideoFormats.HasMediaFoundation = () => true;
            Assert.Contains("HEVC Video Extensions", PearlPhotos.Desktop.VideoFormats.FailureMessage("IMG_0001.MOV"), StringComparison.Ordinal);
            Assert.Contains("another program", PearlPhotos.Desktop.VideoFormats.FailureMessage("clip.webm"), StringComparison.Ordinal);

            PearlPhotos.Desktop.VideoFormats.HasMediaFoundation = () => false;
            Assert.Equal("Windows can't play this video", PearlPhotos.Desktop.VideoFormats.FailureTitle("clip.webm"));
            Assert.Equal(PearlPhotos.Desktop.VideoFormats.MediaFeaturePackMessage, PearlPhotos.Desktop.VideoFormats.FailureMessage("IMG_0001.MOV"));
            Assert.Contains("Media Feature Pack", PearlPhotos.Desktop.VideoFormats.FailureMessage("clip.mp4"), StringComparison.Ordinal);
        }
        finally
        {
            PearlPhotos.Desktop.VideoFormats.HasMediaFoundation = before;
        }
    }
}