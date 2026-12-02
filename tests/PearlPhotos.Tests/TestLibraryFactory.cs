using Microsoft.Data.Sqlite;
using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

internal static class TestLibraryFactory
{
    public static string CreateTempLibraryPath()
        => Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests", Guid.NewGuid().ToString("N"));

    public static async Task<LibraryPaths> CreateLayoutAsync()
    {
        var root = CreateTempLibraryPath();
        return await new LibraryLayoutService().CreateLayoutAsync(root);
    }

    public static async Task<LibraryPaths> CreateInitializedDatabaseAsync()
    {
        var paths = await CreateLayoutAsync();
        await new LibraryManifestService().CreateManifestAsync(paths);
        await new LibraryDatabaseService().InitializeAsync(paths);
        return paths;
    }

    /// <summary>
    /// A folder for iPhone imports next to the library, created (T90: never inside it, where the walk would skip its
    /// photos). <see cref="DeleteTempLibrary"/> of the library removes it too.
    /// </summary>
    public static string CreateIPhoneDestination(LibraryPaths paths, string name = "IPhoneDestination")
    {
        var destination = Path.Combine(Path.GetFullPath(paths.Root).TrimEnd(Path.DirectorySeparatorChar) + IPhoneDestinationSuffix, name);
        Directory.CreateDirectory(destination);
        return destination;
    }

    private const string IPhoneDestinationSuffix = "-iphone";

    public static void DeleteTempLibrary(string root)
    {
        var sibling = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + IPhoneDestinationSuffix;
        if (!root.EndsWith(IPhoneDestinationSuffix, StringComparison.OrdinalIgnoreCase) && Directory.Exists(sibling))
        {
            DeleteTempLibrary(sibling);
        }

        var fullRoot = Path.GetFullPath(root);
        var allowedRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PearlPhotos.Tests"));
        if (!Directory.Exists(fullRoot) || !fullRoot.StartsWith(allowedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // A view model keeps the library's session lock open until shutdown; tests end without one.
        LibrarySessionRegistry.Close(fullRoot);

        // Background work started by a view model (for example the info panel loading a preview) may still
        // hold the database for a moment after the test body ends, and antivirus scanners briefly open new
        // files in the temp folder; Windows keeps the file locked until then.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(fullRoot, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 60)
            {
                // Releases any SQLite handle whose connection object is waiting for finalization.
                SqliteConnection.ClearAllPools();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(250);
            }
            catch (IOException ex)
            {
                // Name the process that still holds the files, so a leak in Pearl is told apart from antivirus.
                throw new IOException($"{ex.Message} Held by: {FileLockDiagnostics.DescribeLockingProcesses(fullRoot)}", ex);
            }
        }
    }
}

/// <summary>Asks the Windows Restart Manager which processes have files under a folder open.</summary>
internal static class FileLockDiagnostics
{
    public static string DescribeLockingProcesses(string root)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "unknown (not Windows)";
        }

        try
        {
            var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToArray();
            if (RmStartSession(out var session, 0, Guid.NewGuid().ToString("N")) != 0)
            {
                return "unknown (Restart Manager unavailable)";
            }

            try
            {
                if (RmRegisterResources(session, (uint)files.Length, files, 0, null, 0, null) != 0)
                {
                    return "unknown (could not register files)";
                }

                uint needed = 0;
                uint count = 0;
                uint reasons = 0;
                var result = RmGetList(session, out needed, ref count, null, ref reasons);
                if (result == 234 && needed > 0)
                {
                    var infos = new RmProcessInfo[needed];
                    count = needed;
                    result = RmGetList(session, out needed, ref count, infos, ref reasons);
                    if (result == 0)
                    {
                        var self = Environment.ProcessId;
                        return string.Join(", ", infos.Take((int)count).Select(info =>
                            $"{info.AppName} (pid {info.Process.ProcessId}{(info.Process.ProcessId == self ? ", this test process" : "")})"));
                    }
                }

                return result == 0 ? "no process reported" : $"unknown (Restart Manager error {result})";
            }
            finally
            {
                RmEndSession(session);
            }
        }
        catch (Exception ex)
        {
            return $"unknown ({ex.GetType().Name})";
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int ProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 256)]
        public string AppName;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 64)]
        public string ServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public bool Restartable;
    }

    [System.Runtime.InteropServices.DllImport("rstrtmgr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RmStartSession(out uint sessionHandle, int sessionFlags, string sessionKey);

    [System.Runtime.InteropServices.DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint sessionHandle);

    [System.Runtime.InteropServices.DllImport("rstrtmgr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RmRegisterResources(uint sessionHandle, uint fileCount, string[] fileNames, uint applicationCount, RmUniqueProcess[]? applications, uint serviceCount, string[]? serviceNames);

    [System.Runtime.InteropServices.DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint sessionHandle, out uint procInfoNeeded, ref uint procInfo, [System.Runtime.InteropServices.In, System.Runtime.InteropServices.Out] RmProcessInfo[]? affectedApps, ref uint rebootReasons);
}
