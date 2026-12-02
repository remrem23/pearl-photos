namespace PearlPhotos.Desktop;

public interface IFolderPickerService
{
    string? PickFolder(string? initialPath = null, string? title = null);
}
