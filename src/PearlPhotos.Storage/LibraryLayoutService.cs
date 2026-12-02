using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Storage;

public sealed class LibraryLayoutService : ILibraryLayoutService
{
    public LibraryPaths GetPaths(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("Library root path cannot be empty.", nameof(rootPath));
        }

        try
        {
            var paths = LibraryPaths.FromRoot(rootPath);
            if (File.Exists(paths.Root))
            {
                throw new IOException($"Library root path points to a file: {paths.Root}");
            }

            return paths;
        }
        catch (ArgumentException)
        {
            throw;
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception ex) when (ex is NotSupportedException or PathTooLongException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"Invalid library root path: {rootPath}", nameof(rootPath), ex);
        }
    }

    public Task<LibraryPaths> CreateLayoutAsync(string rootPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var paths = GetPaths(rootPath);
        try
        {
            Directory.CreateDirectory(paths.Root);

            foreach (var relativeFolder in LibraryPaths.RequiredRelativeFolders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.Combine(paths.Root, relativeFolder));
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            // T11: a folder Windows does not let this account write to (Program Files, a read-only share).
            throw new LibraryNotWritableException(CannotWriteMessage(paths.Root), ex);
        }

        return Task.FromResult(paths);
    }

    /// <summary>What a person reads when the library folder cannot be written.</summary>
    public static string CannotWriteMessage(string root)
        => PearlText.Format(Strings.Folders_CannotWrite, root);

    public LibraryValidationResult ValidateLayout(string rootPath)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        LibraryPaths paths;

        try
        {
            paths = GetPaths(rootPath);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            errors.Add(ex.Message);
            return LibraryValidationResult.From(errors, warnings);
        }

        if (!Directory.Exists(paths.Root))
        {
            errors.Add($"Library root folder is missing: {paths.Root}");
            return LibraryValidationResult.From(errors, warnings);
        }

        foreach (var relativeFolder in LibraryPaths.RequiredRelativeFolders)
        {
            var folderPath = Path.Combine(paths.Root, relativeFolder);
            if (!Directory.Exists(folderPath))
            {
                errors.Add($"Required library folder is missing: {relativeFolder}");
            }
        }

        return LibraryValidationResult.From(errors, warnings);
    }
}
