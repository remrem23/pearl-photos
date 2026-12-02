namespace PearlPhotos.Desktop;

/// <summary>
/// What Settings does with a place on disk: opens it in Explorer, opens a document in its usual app, or copies a path.
/// Nothing is created, moved or deleted.
/// </summary>
public interface IFolderActionService
{
    void OpenFolder(string absoluteFolderPath);

    void OpenDocument(string absoluteFilePath);

    void CopyText(string text);
}
