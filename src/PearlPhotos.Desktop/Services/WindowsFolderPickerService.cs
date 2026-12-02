using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed class WindowsFolderPickerService : IFolderPickerService
{
    public string? PickFolder(string? initialPath = null, string? title = null)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = string.IsNullOrWhiteSpace(title) ? Strings.Media_ChooseImportFolder : title,
            Multiselect = false
        };

        if (!string.IsNullOrWhiteSpace(initialPath) && System.IO.Directory.Exists(initialPath))
        {
            dialog.InitialDirectory = initialPath;
        }

        return dialog.ShowDialog() == true
            ? dialog.FolderName
            : null;
    }
}
