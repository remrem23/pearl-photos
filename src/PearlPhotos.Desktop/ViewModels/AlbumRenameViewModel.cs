using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// The album name dialog's state: renaming an album, or naming a new one (T52). Problems with the name are shown next to
/// the field as the user types; a problem found on save (for example a name taken meanwhile) is shown there too and the
/// dialog stays open. The album's own name is never "taken" (only the other albums' names are).
/// </summary>
public sealed class AlbumRenameViewModel : ObservableObject
{
    private readonly IReadOnlyCollection<string> otherAlbumNames;
    private string name;
    private string saveError = "";
    private bool isSaving;

    public AlbumRenameViewModel(string currentName, IReadOnlyCollection<string> otherAlbumNames, bool isNew = false)
    {
        CurrentName = currentName ?? "";
        this.otherAlbumNames = otherAlbumNames ?? [];
        IsNew = isNew;
        name = CurrentName;
    }

    public string CurrentName { get; }

    /// <summary>Naming a new album (New album) rather than renaming one.</summary>
    public bool IsNew { get; }

    public string Title => IsNew ? Strings.AlbumRename_NewTitle : Strings.AlbumRename_RenameTitle;

    public string Subtitle => IsNew ? Strings.AlbumRename_NewSubtitle : Strings.AlbumRename_RenameSubtitle;

    public string SaveLabel => IsNew ? Strings.AlbumRename_Create : Strings.AlbumRename_Save;

    public string Name
    {
        get => name;
        set
        {
            if (SetProperty(ref name, value ?? ""))
            {
                saveError = "";
                RaiseValidationState();
            }
        }
    }

    public string TrimmedName => Name.Trim();

    public bool IsEmpty => TrimmedName.Length == 0;

    public bool IsDuplicateName => otherAlbumNames.Any(other =>
        string.Equals(other.Trim(), TrimmedName, StringComparison.OrdinalIgnoreCase));

    public bool IsUnchanged => string.Equals(TrimmedName, CurrentName, StringComparison.Ordinal);

    public bool IsSaving
    {
        get => isSaving;
        set
        {
            if (SetProperty(ref isSaving, value))
            {
                OnPropertyChanged(nameof(CanSave));
            }
        }
    }

    public bool CanSave => !IsSaving && !IsEmpty && !IsDuplicateName && (IsNew || !IsUnchanged);

    public string ValidationMessage => saveError.Length > 0
        ? saveError
        : IsEmpty
            ? IsNew && Name.Length == 0 ? "" : Strings.AlbumRename_EnterName
            : IsDuplicateName
                ? PearlText.Format(Strings.AlbumRename_NameTaken, TrimmedName)
                : "";

    public void ShowSaveError(string message)
    {
        saveError = message ?? "";
        RaiseValidationState();
    }

    private void RaiseValidationState()
    {
        OnPropertyChanged(nameof(TrimmedName));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsDuplicateName));
        OnPropertyChanged(nameof(IsUnchanged));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(ValidationMessage));
    }
}
