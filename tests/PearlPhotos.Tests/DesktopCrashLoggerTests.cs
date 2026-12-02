using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

public sealed class DesktopCrashLoggerTests
{
    [Fact]
    public void Crash_log_write_falls_back_when_preferred_location_is_unavailable()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(root);
            var blocker = Path.Combine(root, "not-a-directory");
            File.WriteAllText(blocker, "block");
            var preferred = Path.Combine(blocker, "DesktopCrashes");
            var fallback = Path.Combine(root, "fallback", "DesktopCrashes");

            var path = DesktopCrashLogger.WriteToDirectories(
                preferred,
                fallback,
                "desktop-crash-test.log",
                "synthetic crash details");

            Assert.Equal(Path.Combine(fallback, "desktop-crash-test.log"), path);
            Assert.Equal("synthetic crash details", SourceText.Read(path!));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public void Crash_log_write_returns_null_when_both_locations_are_unavailable()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            Directory.CreateDirectory(root);
            var blocker = Path.Combine(root, "not-a-directory");
            File.WriteAllText(blocker, "block");

            var path = DesktopCrashLogger.WriteToDirectories(
                Path.Combine(blocker, "preferred"),
                Path.Combine(blocker, "fallback"),
                "desktop-crash-test.log",
                "synthetic crash details");

            Assert.Null(path);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }
}
