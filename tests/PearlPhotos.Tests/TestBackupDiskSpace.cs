using System.Runtime.CompilerServices;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T114: the photo backups stop below a free-space reserve. Tests copy small files into the temp folder, whatever room
/// this computer's drive has: they see a roomy drive unless a test says otherwise (the low-space test does).
/// </summary>
internal static class TestBackupDiskSpace
{
    private const long Gb = 1024L * 1024 * 1024;

    [ModuleInitializer]
    internal static void Roomy() => PhotoBackupDisk.SpaceOverride = _ => (500 * Gb, 1000 * Gb);
}
