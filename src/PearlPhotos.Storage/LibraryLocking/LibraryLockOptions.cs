using System.Diagnostics;

namespace PearlPhotos.Storage;

public sealed record LibraryLockOptions(
    TimeSpan Timeout,
    TimeSpan StaleLockThreshold,
    string Owner,
    bool AllowWait)
{
    public static LibraryLockOptions Default(LibraryLockMode mode)
        => new(
            Timeout: mode == LibraryLockMode.SharedRead ? TimeSpan.Zero : TimeSpan.FromSeconds(5),
            StaleLockThreshold: TimeSpan.FromMinutes(15),
            Owner: CreateDefaultOwner(),
            AllowWait: mode != LibraryLockMode.SharedRead);

    private static string CreateDefaultOwner()
    {
        var process = Process.GetCurrentProcess();
        return $"{Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? process.ProcessName} pid={process.Id}";
    }
}
