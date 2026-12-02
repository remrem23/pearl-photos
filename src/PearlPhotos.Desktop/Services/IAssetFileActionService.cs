namespace PearlPhotos.Desktop;

public interface IAssetFileActionService
{
    void OpenFile(string absoluteFilePath);

    void RevealInExplorer(string absoluteFilePath);

    void CopyFileToClipboard(string absoluteFilePath);

    void CopyPathToClipboard(string absoluteFilePath);

    string ExportCopy(string absoluteFilePath, string destinationFolder, string preferredFilename);
}
