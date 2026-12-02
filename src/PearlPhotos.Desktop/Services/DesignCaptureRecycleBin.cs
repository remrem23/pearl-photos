using System.IO;
using PearlPhotos.Workers;

namespace PearlPhotos.Desktop;

/// <summary>
/// Design capture only: a pretend Windows Recycle Bin for the Duplicates screen's states. "Recycling" moves the file into
/// a holding folder; the real Windows Recycle Bin is never touched. It takes only files inside
/// <paramref name="syntheticRoot"/>, the temporary folder the capture made for its own synthetic copies: any other file
/// (a real library's, a person's folder) is refused and not touched, and without a root it takes nothing at all.
/// Files under <see cref="NoRecycleBinRoot"/> behave like a removable drive (no Recycle Bin), and <see cref="LoseNext"/>
/// makes the next file leave its folder without a confirmation (the incident state).
/// </summary>
internal sealed class DesignCaptureRecycleBin(string? syntheticRoot, string? holding) : IRecycleBin
{
    public const string RemovableDriveReason = "This drive is removable; Windows keeps no Recycle Bin for it.";

    public const string NotSyntheticReason = "The design capture's pretend Recycle Bin takes only its own synthetic copies.";

    /// <summary>Files under this folder have no Recycle Bin (like a memory card).</summary>
    public string? NoRecycleBinRoot { get; set; }

    /// <summary>The next file "recycled" leaves its folder without Windows confirming it (once).</summary>
    public bool LoseNext { get; set; }

    public List<string> Recycled { get; } = [];

    public RecycleBinAvailability Check(string path, long size)
        => !IsInside(path, syntheticRoot) ? RecycleBinAvailability.Unavailable(NotSyntheticReason)
            : IsInside(path, NoRecycleBinRoot) ? RecycleBinAvailability.Unavailable(RemovableDriveReason)
            : RecycleBinAvailability.Available;

    /// <summary>Inside the folder (full paths, compared with the separator: "C:\A" is not inside "C:\AB").</summary>
    private static bool IsInside(string path, string? root)
        => root is not null && Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<RecycleOutcome> MoveToRecycleBin(IReadOnlyList<string> paths)
    {
        var outcomes = new List<RecycleOutcome>();
        foreach (var path in paths)
        {
            // Outside the capture's own synthetic folder (or no holding folder): refused, the file is not touched.
            if (holding is null || Check(path, 0) is { IsAvailable: false } refused)
            {
                outcomes.Add(new RecycleOutcome(path, RecycleStatus.NotMoved, holding is null ? NotSyntheticReason : Check(path, 0).Reason));
                continue;
            }

            Directory.CreateDirectory(holding);
            File.Move(path, Path.Combine(holding, Guid.NewGuid().ToString("N") + Path.GetExtension(path)));
            if (LoseNext)
            {
                LoseNext = false;
                outcomes.Add(new RecycleOutcome(path, RecycleStatus.GoneWithoutConfirmation, "Windows did not answer for this file."));
                continue;
            }

            Recycled.Add(path);
            outcomes.Add(new RecycleOutcome(path, RecycleStatus.Recycled, null));
        }

        return outcomes;
    }
}

/// <summary>
/// Design capture only: is this the capture's own temporary library? capture-design.ps1 creates the library in a new
/// folder under %TEMP% and leaves <see cref="MarkerName"/> in that folder. Only then may the capture change files (its
/// synthetic copies); for any other library the scenes that act are skipped.
/// </summary>
internal static class DesignCaptureLibrary
{
    public const string MarkerName = ".pearl-design-capture";

    /// <summary>The capture's work folder (the library's parent), or null when this is not a capture library.</summary>
    public static string? TryGetWorkRoot(string? libraryPath)
    {
        if (string.IsNullOrWhiteSpace(libraryPath))
        {
            return null;
        }

        var library = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryPath));
        var workRoot = Path.GetDirectoryName(library);
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
        return workRoot is not null
               && workRoot.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
               && File.Exists(Path.Combine(workRoot, MarkerName))
            ? workRoot
            : null;
    }

    /// <summary>The folder the capture makes for its synthetic duplicate copies (the pretend Recycle Bin's only root).</summary>
    public static string SyntheticRoot(string workRoot) => Path.Combine(workRoot, "Synthetic duplicates");
}

/// <summary>
/// Design capture only: the duplicate confirmation, rendered to a file instead of waiting for a click; the capture says
/// what the answer is.
/// </summary>
internal sealed class DesignCaptureDuplicateDialog : IDuplicateRemovalDialogService
{
    public Func<DuplicateRemovalDialogViewModel, bool>? OnConfirm { get; set; }

    public List<DuplicateRemovalDialogViewModel> Asked { get; } = [];

    public bool Confirm(DuplicateRemovalDialogViewModel dialog)
    {
        Asked.Add(dialog);
        return OnConfirm?.Invoke(dialog) ?? false;
    }
}
