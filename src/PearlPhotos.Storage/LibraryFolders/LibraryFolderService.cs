using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public sealed class LibraryFolderService : ILibraryFolderService
{
    public Task<IReadOnlyList<LibraryFolder>> ListAsync(
        LibraryPaths paths,
        bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new LibraryFolderRepository(paths).ListAsync(includeInactive, cancellationToken);
    }

    public async Task<LibraryFolder> AddOrReactivateAsync(
        LibraryPaths paths,
        string folderPath,
        LibraryFolderKind kind = LibraryFolderKind.UserMedia,
        bool makeDefaultImportDestination = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            throw new ArgumentException("Library folder path cannot be empty.", nameof(folderPath));
        }

        var normalizedPath = NormalizeFolderPath(paths, folderPath, kind);
        var repository = new LibraryFolderRepository(paths);
        var existing = await repository.FindByRootPathAsync(normalizedPath, cancellationToken).ConfigureAwait(false);
        if (kind == LibraryFolderKind.UserMedia)
        {
            // Adding an existing photo folder indexes it in place; the folder must already exist.
            if (!Directory.Exists(normalizedPath))
            {
                throw new DirectoryNotFoundException(PearlText.Format(Strings.Folders_FolderNotFound, normalizedPath));
            }

            await EnsureNoOverlapAsync(paths, repository, normalizedPath, existing?.Id, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (kind == LibraryFolderKind.IPhoneImportDestination)
            {
                // T90: like a photo folder, the iPhone import folder may not lie inside the library or overlap another
                // folder: the walk skips files inside the library (imported photos would turn Missing), the thumbnail
                // cache is cleaned by Library Health, and a file inside two folders would get two records.
                await EnsureNoOverlapAsync(paths, repository, normalizedPath, existing?.Id, cancellationToken).ConfigureAwait(false);
            }

            Directory.CreateDirectory(AssetOriginalPathResolver.ResolveStorageRoot(paths, normalizedPath));
        }
        var now = DateTimeOffset.UtcNow;
        var folder = existing is null
            ? new LibraryFolder(
                Id: kind == LibraryFolderKind.InternalOriginals
                    ? LibraryFolderRepository.InternalOriginalsFolderId
                    : AssetId.New().Value,
                DisplayName: BuildDisplayName(normalizedPath),
                RootPath: normalizedPath,
                Kind: kind,
                IsActive: true,
                IsDefaultImportDestination: makeDefaultImportDestination,
                CreatedAtUtc: now,
                UpdatedAtUtc: now)
            : existing with
            {
                Kind = kind == LibraryFolderKind.IPhoneImportDestination && existing.Kind == LibraryFolderKind.UserMedia
                    ? LibraryFolderKind.IPhoneImportDestination
                    : existing.Kind,
                IsActive = true,
                IsDefaultImportDestination = makeDefaultImportDestination || existing.IsDefaultImportDestination,
                UpdatedAtUtc = now
            };

        await repository.UpsertAsync(folder, cancellationToken).ConfigureAwait(false);
        if (makeDefaultImportDestination)
        {
            await repository.SetDefaultImportDestinationAsync(folder.Id, now, cancellationToken).ConfigureAwait(false);
            folder = folder with { IsDefaultImportDestination = true, IsActive = true, UpdatedAtUtc = now };
        }

        return folder;
    }

    /// <summary>
    /// T127 (the owner): the folder chosen for iPhone imports becomes the import folder, whatever it is. A folder already
    /// in the library, or inside one (D:\Photo\iPhone while D:\Photo is in the library), is used as it is: that library
    /// folder takes the imports, into the chosen folder, and its walk knows the imported files (no second record). Any
    /// other folder is added for imports. Refused only where photos can never go: the library's folder itself and Pearl's
    /// own folders (Pearl Originals takes them as before), Windows' folders, and a folder Pearl cannot write to.
    /// </summary>
    /// <returns>The folder that takes the imports, and whether it was in the library already.</returns>
    public async Task<(LibraryFolder Folder, bool AlreadyInLibrary)> UseForIPhoneImportsAsync(
        LibraryPaths paths,
        string folderPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
        var repository = new LibraryFolderRepository(paths);
        var active = await repository.ListAsync(includeInactive: false, cancellationToken).ConfigureAwait(false);
        var holder = active
            .Select(folder => (Folder: folder, Root: Path.TrimEndingDirectorySeparator(AssetOriginalPathResolver.ResolveStorageRoot(paths, folder.RootPath))))
            .Where(candidate => LibraryPathKeys.IsSameOrInside(chosen, candidate.Root))
            .OrderByDescending(candidate => candidate.Root.Length)
            .FirstOrDefault();
        if (holder.Folder is null || holder.Folder.Kind != LibraryFolderKind.InternalOriginals)
        {
            EnsureNotPearlsOwnOrSystem(paths, chosen);
        }

        EnsureWritable(chosen);
        var now = DateTimeOffset.UtcNow;
        if (holder.Folder is { } folder)
        {
            var subfolder = folder.Kind == LibraryFolderKind.InternalOriginals || string.Equals(chosen, holder.Root, StringComparison.OrdinalIgnoreCase)
                ? null
                : Path.GetRelativePath(holder.Root, chosen).Replace('\\', '/');
            await repository.SetDefaultImportDestinationAsync(folder.Id, now, cancellationToken).ConfigureAwait(false);
            await repository.SetImportSubfolderAsync(folder.Id, subfolder, now, cancellationToken).ConfigureAwait(false);
            return ((await repository.GetByIdAsync(folder.Id, cancellationToken).ConfigureAwait(false))!, true);
        }

        var added = await AddOrReactivateAsync(paths, chosen, LibraryFolderKind.IPhoneImportDestination, makeDefaultImportDestination: true, cancellationToken).ConfigureAwait(false);
        await repository.SetImportSubfolderAsync(added.Id, null, now, cancellationToken).ConfigureAwait(false);
        return (added with { ImportSubfolder = null }, false);
    }

    /// <summary>The folder iPhone imports go to, on disk (the library folder, or the folder chosen inside it).</summary>
    public static string ImportFolderPath(LibraryPaths paths, LibraryFolder folder)
    {
        var root = AssetOriginalPathResolver.ResolveStorageRoot(paths, folder.RootPath);
        return string.IsNullOrWhiteSpace(folder.ImportSubfolder) ? root : AssetOriginalPathResolver.ResolveInsideDirectory(root, folder.ImportSubfolder);
    }

    private static void EnsureNotPearlsOwnOrSystem(LibraryPaths paths, string chosen)
    {
        if (LibraryServiceFolders.IsLibraryRoot(paths, chosen))
        {
            throw new InvalidOperationException(Strings.Folders_LibraryRootItself);
        }

        if (LibraryServiceFolders.Containing(paths, chosen) is { } pearlFolder)
        {
            throw new InvalidOperationException(PearlText.Format(Strings.Folders_InsidePearlFolder, pearlFolder));
        }

        foreach (var system in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
        {
            var folder = Environment.GetFolderPath(system);
            if (folder.Length > 0 && LibraryPathKeys.IsSameOrInside(chosen, Path.TrimEndingDirectorySeparator(folder)))
            {
                throw new InvalidOperationException(PearlText.Format(Strings.Folders_SystemFolder, chosen));
            }
        }
    }

    /// <summary>Pearl must be able to put files there: a probe file is made and removed.</summary>
    private static void EnsureWritable(string chosen)
    {
        try
        {
            Directory.CreateDirectory(chosen);
            var probe = Path.Combine(chosen, $".pearl-write-check-{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(PearlText.Format(Strings.Folders_NotWritable, chosen, ex.Message), ex);
        }
    }

    public async Task<LibraryFolder> ResolveImportDestinationAsync(
        LibraryPaths paths,
        string? folderId,
        string? folderPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var repository = new LibraryFolderRepository(paths);
        if (!string.IsNullOrWhiteSpace(folderId))
        {
            var byId = await repository.GetByIdAsync(folderId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"iPhone import destination folder was not found: {folderId}");
            if (!byId.IsActive)
            {
                throw new InvalidOperationException($"iPhone import destination folder is removed from the library: {byId.DisplayName}");
            }

            return await EnsureSafeDestinationAsync(paths, repository, byId, cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            // T127: a folder in the library (or inside one) takes the imports as it is.
            return (await UseForIPhoneImportsAsync(paths, folderPath, cancellationToken).ConfigureAwait(false)).Folder;
        }

        var defaultFolder = (await repository.ListAsync(includeInactive: false, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(folder => folder.IsDefaultImportDestination);
        if (defaultFolder is not null)
        {
            return await EnsureSafeDestinationAsync(paths, repository, defaultFolder, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException(Strings.Folders_ChooseIPhoneDestination);
    }

    public async Task RemoveAsync(
        LibraryPaths paths,
        string folderIdOrPath,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var folder = await ResolveFolderAsync(paths, folderIdOrPath, includeInactive: true, cancellationToken).ConfigureAwait(false);
        if (folder.Kind == LibraryFolderKind.InternalOriginals)
        {
            throw new InvalidOperationException(Strings.Folders_OriginalsCannotBeRemoved);
        }

        // T126 (D38): the folder leaves the library completely: its records, previews and jobs, after a catalog backup.
        // Media files in the folder are never touched.
        await new LibraryFolderRemovalService(paths).RemoveFolderAsync(folder.Id, cancellationToken, progress).ConfigureAwait(false);
    }

    /// <summary>
    /// Points an existing library folder at a new location (the drive letter changed, the folder was moved). Only the
    /// catalog's folder record changes; assets keep their folder-relative paths, so nothing is re-imported or duplicated
    /// and no file is touched. Callers validate the new location first (<c>LibraryRootRelinkValidator</c>) and run a
    /// reconciliation afterwards.
    /// </summary>
    public async Task<LibraryFolder> RelinkAsync(
        LibraryPaths paths,
        string folderId,
        string newFolderPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var repository = new LibraryFolderRepository(paths);
        var folder = await repository.GetByIdAsync(folderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Library folder was not found: {folderId}");
        if (folder.Kind == LibraryFolderKind.InternalOriginals)
        {
            throw new InvalidOperationException("The internal Originals folder cannot be relinked.");
        }

        var normalizedPath = NormalizeFolderPath(paths, newFolderPath, LibraryFolderKind.UserMedia);
        if (!Directory.Exists(normalizedPath))
        {
            throw new DirectoryNotFoundException(PearlText.Format(Strings.Folders_FolderNotFound, normalizedPath));
        }

        var sameKey = await repository.FindByRootPathAsync(normalizedPath, cancellationToken).ConfigureAwait(false);
        if (sameKey is not null && sameKey.Id != folder.Id)
        {
            throw new InvalidOperationException(PearlText.Format(Strings.Folders_AlreadyAdded, sameKey.DisplayName));
        }

        await EnsureNoOverlapAsync(paths, repository, normalizedPath, folder.Id, cancellationToken).ConfigureAwait(false);
        var relinked = folder with
        {
            RootPath = normalizedPath,
            DisplayName = BuildDisplayName(normalizedPath),
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        await repository.UpsertAsync(relinked, cancellationToken).ConfigureAwait(false);
        return relinked;
    }

    /// <summary>
    /// A destination saved by an earlier build is checked again before each import (T90), so photos are never imported into
    /// the library folder or into a folder that is part of another one. The person then chooses another folder.
    /// </summary>
    private static async Task<LibraryFolder> EnsureSafeDestinationAsync(
        LibraryPaths paths,
        LibraryFolderRepository repository,
        LibraryFolder destination,
        CancellationToken cancellationToken)
    {
        if (destination.Kind == LibraryFolderKind.IPhoneImportDestination && Path.IsPathRooted(destination.RootPath))
        {
            await EnsureNoOverlapAsync(paths, repository, destination.RootPath, destination.Id, cancellationToken).ConfigureAwait(false);
        }

        return destination;
    }

    private static async Task EnsureNoOverlapAsync(
        LibraryPaths paths,
        LibraryFolderRepository repository,
        string normalizedPath,
        string? reactivatingId,
        CancellationToken cancellationToken)
    {
        // T135 (D40): the person's own folders may be inside the library's folder, or hold it; the walk skips Pearl's own
        // folders. Only the library's folder itself and Pearl's own folders in it are never photo or import folders.
        if (LibraryServiceFolders.IsLibraryRoot(paths, normalizedPath))
        {
            throw new InvalidOperationException(Strings.Folders_LibraryRootItself);
        }

        if (LibraryServiceFolders.Containing(paths, normalizedPath) is { } pearlFolder)
        {
            throw new InvalidOperationException(PearlText.Format(Strings.Folders_InsidePearlFolder, pearlFolder));
        }

        var active = await repository.ListAsync(includeInactive: false, cancellationToken).ConfigureAwait(false);
        foreach (var other in active.Where(folder => folder.Id != reactivatingId && Path.IsPathRooted(folder.RootPath)))
        {
            if (LibraryPathKeys.IsSameOrInside(normalizedPath, other.RootPath))
            {
                throw new InvalidOperationException(PearlText.Format(Strings.Folders_InsideAnotherFolder, other.DisplayName, other.RootPath));
            }

            if (LibraryPathKeys.IsSameOrInside(other.RootPath, normalizedPath))
            {
                throw new InvalidOperationException(PearlText.Format(Strings.Folders_ContainsAnotherFolder, other.DisplayName, other.RootPath));
            }
        }
    }

    public async Task SetDefaultImportDestinationAsync(
        LibraryPaths paths,
        string folderIdOrPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var folder = await ResolveFolderAsync(paths, folderIdOrPath, includeInactive: false, cancellationToken).ConfigureAwait(false);
        var repository = new LibraryFolderRepository(paths);
        await repository.SetDefaultImportDestinationAsync(folder.Id, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        // "Use for imports" on a folder's row: into the folder itself (T127).
        await repository.SetImportSubfolderAsync(folder.Id, null, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<LibraryFolder> ResolveFolderAsync(
        LibraryPaths paths,
        string folderIdOrPath,
        bool includeInactive,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(folderIdOrPath))
        {
            throw new ArgumentException("Library folder id/path cannot be empty.", nameof(folderIdOrPath));
        }

        var repository = new LibraryFolderRepository(paths);
        var byId = await repository.GetByIdAsync(folderIdOrPath, cancellationToken).ConfigureAwait(false);
        if (byId is not null && (includeInactive || byId.IsActive))
        {
            return byId;
        }

        var normalized = NormalizeFolderPath(paths, folderIdOrPath, LibraryFolderKind.UserMedia);
        var byPath = await repository.FindByRootPathAsync(normalized, cancellationToken).ConfigureAwait(false);
        if (byPath is not null && (includeInactive || byPath.IsActive))
        {
            return byPath;
        }

        throw new InvalidOperationException($"Library folder was not found: {folderIdOrPath}");
    }

    private static string NormalizeFolderPath(LibraryPaths paths, string folderPath, LibraryFolderKind kind)
        => kind == LibraryFolderKind.InternalOriginals
            ? LibraryPaths.OriginalsRelativePath
            : LibraryPathKeys.NormalizeRoot(folderPath);

    private static string BuildDisplayName(string folderPath)
    {
        if (string.Equals(folderPath, LibraryPaths.OriginalsRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            return "Internal Originals";
        }

        var name = new DirectoryInfo(folderPath).Name;
        return string.IsNullOrWhiteSpace(name) ? folderPath : name;
    }
}
