using System.Collections.ObjectModel;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public enum AlbumPickerMode
{
    Existing,
    CreateNew
}

public sealed class AlbumPickerViewModel : ObservableObject
{
    private AlbumPickerMode mode;
    private AlbumChoiceViewModel? selectedAlbum;
    private string newAlbumName = "";

    public AlbumPickerViewModel(IReadOnlyList<AlbumSummary> albums)
    {
        Albums = new ObservableCollection<AlbumChoiceViewModel>(albums.Select(album =>
            new AlbumChoiceViewModel(album.AlbumId, album.Name, album.AssetCount)));
        mode = Albums.Count > 0 ? AlbumPickerMode.Existing : AlbumPickerMode.CreateNew;
        selectedAlbum = Albums.FirstOrDefault();
    }

    public ObservableCollection<AlbumChoiceViewModel> Albums { get; }

    public AlbumChoiceViewModel? SelectedAlbum
    {
        get => selectedAlbum;
        set
        {
            if (SetProperty(ref selectedAlbum, value))
            {
                RaiseValidationState();
            }
        }
    }

    public string NewAlbumName
    {
        get => newAlbumName;
        set
        {
            if (SetProperty(ref newAlbumName, value ?? ""))
            {
                RaiseValidationState();
            }
        }
    }

    public bool IsExistingMode
    {
        get => mode == AlbumPickerMode.Existing;
        set
        {
            if (value)
            {
                SetMode(AlbumPickerMode.Existing);
            }
        }
    }

    public bool IsCreateMode
    {
        get => mode == AlbumPickerMode.CreateNew;
        set
        {
            if (value)
            {
                SetMode(AlbumPickerMode.CreateNew);
            }
        }
    }

    public bool CanSubmit => IsExistingMode
        ? SelectedAlbum is not null
        : !string.IsNullOrWhiteSpace(NewAlbumName) && !IsDuplicateName;

    public bool IsDuplicateName => IsCreateMode && Albums.Any(album =>
        string.Equals(album.DisplayName, NewAlbumName.Trim(), StringComparison.CurrentCultureIgnoreCase));

    public string ValidationMessage => IsCreateMode && IsDuplicateName
        ? Strings.AlbumPicker_NameExists
        : IsCreateMode && string.IsNullOrWhiteSpace(NewAlbumName)
            ? Strings.AlbumPicker_EnterNewName
            : IsExistingMode && SelectedAlbum is null
                ? Strings.AlbumPicker_ChooseExisting
                : "";

    public string SubmitLabel => IsCreateMode ? Strings.AlbumPicker_CreateAndAdd : Strings.AlbumPicker_AddToAlbum;

    public AlbumSelection CreateSelection()
    {
        if (!CanSubmit)
        {
            throw new InvalidOperationException(ValidationMessage);
        }

        return IsCreateMode
            ? new AlbumSelection(null, NewAlbumName.Trim())
            : new AlbumSelection(SelectedAlbum!.AlbumId, null);
    }

    private void SetMode(AlbumPickerMode nextMode)
    {
        if (mode == nextMode)
        {
            return;
        }

        mode = nextMode;
        if (mode == AlbumPickerMode.Existing)
        {
            NewAlbumName = "";
            SelectedAlbum ??= Albums.FirstOrDefault();
        }
        else
        {
            SelectedAlbum = null;
        }

        OnPropertyChanged(nameof(IsExistingMode));
        OnPropertyChanged(nameof(IsCreateMode));
        RaiseValidationState();
    }

    private void RaiseValidationState()
    {
        OnPropertyChanged(nameof(CanSubmit));
        OnPropertyChanged(nameof(IsDuplicateName));
        OnPropertyChanged(nameof(ValidationMessage));
        OnPropertyChanged(nameof(SubmitLabel));
    }
}

public sealed record AlbumChoiceViewModel(string AlbumId, string DisplayName, int AssetCount)
{
    public string ItemCountLabel => PearlText.Plural(Strings.Count_Items, AssetCount);

    public override string ToString() => DisplayName;
}
