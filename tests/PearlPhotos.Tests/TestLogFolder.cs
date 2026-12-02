using System.Runtime.CompilerServices;
using PearlPhotos.Core;

namespace PearlPhotos.Tests;

/// <summary>
/// T110: the tests never write Pearl's work log into this computer's real %LOCALAPPDATA%\PearlPhotos\Logs. Lines logged
/// while no test library is open go to a folder under the test temp folder instead.
/// </summary>
internal static class TestLogFolder
{
    [ModuleInitializer]
    internal static void Redirect()
        => PearlLog.ComputerFolderOverride = Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", "computer-logs");
}
