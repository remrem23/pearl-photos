using System.Collections.ObjectModel;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>A face on the photo in the viewer: its frame (fractions of the upright photo) and who it is.</summary>
public sealed class ViewerFaceViewModel(PhotoFace face)
{
    public PhotoFace Face { get; } = face;

    public double Left => Face.Box.X;

    public double Top => Face.Box.Y;

    public double Width => Face.Box.Width;

    public double Height => Face.Box.Height;

    public bool HasName => Face.PersonName is { Length: > 0 };

    /// <summary>The name under the frame ("Who is this?" when nobody, or "No name" for a person without one).</summary>
    public string Label => Face.PersonName is { Length: > 0 } name ? name : Face.PersonId is null ? Strings.People_WhoIsThis : Strings.People_NoName;

    public string Tip => PearlText.Format(Strings.People_FaceTip, Label);
}

/// <summary>
/// T206 (mock T194 §7): the faces on the photo. Their frames show while the pointer is over the photo, or always with
/// "Faces"; a click on a frame corrects who it is (the same answer as Review). T208: "Mark a face" (a face Pearl did not
/// find): a frame drawn by hand, then who it is; a face marked so can be removed.
/// </summary>
public sealed partial class ViewerViewModel
{
    private bool showFaces;
    private int facesVersion;
    private bool peopleOn;
    private bool peopleOnRead;
    private bool isMarkingFace;
    private string faceNotice = "";
    private string? facesAssetId;

    public ObservableCollection<ViewerFaceViewModel> Faces { get; } = [];

    public bool HasFaces => Faces.Count > 0;

    /// <summary>"Faces": the frames always shown (else only while the pointer is over the photo).</summary>
    public bool ShowFaces
    {
        get => showFaces;
        set => SetProperty(ref showFaces, value);
    }

    /// <summary>The frames can stand over the photo: a photo, upright as shown (not turned by hand), not zoomed past fit.</summary>
    public bool CanShowFaces => HasFaces && IsPhotoLike && VisualRotationDegrees % 360 == 0;

    /// <summary>
    /// T208: "Mark a face" (T207's MarkFaceAsync): when People is on, on a photo shown upright. A frame drawn by hand,
    /// then who it is.
    /// </summary>
    public bool IsMarkFaceAvailable => peopleOn && IsPhotoLike && VisualRotationDegrees % 360 == 0;

    /// <summary>The frame is being drawn over the photo (Esc, or the button again, cancels).</summary>
    public bool IsMarkingFace
    {
        get => isMarkingFace;
        set
        {
            if (SetProperty(ref isMarkingFace, value && IsMarkFaceAvailable))
            {
                RaiseFaceLine();
            }
        }
    }

    /// <summary>The quiet line over the photo: how to mark while marking, then what marking did.</summary>
    public string FaceLineText => isMarkingFace ? Strings.Viewer_MarkFaceHint : faceNotice;

    public bool HasFaceLine => FaceLineText.Length > 0;

    public PearlIconKind FaceLineIcon => isMarkingFace ? PearlIconKind.User : PearlIconKind.Info;

    /// <summary>What the last mark or removal did ("" none): stays until another photo.</summary>
    public string FaceNotice
    {
        get => faceNotice;
        private set
        {
            if (SetProperty(ref faceNotice, value))
            {
                RaiseFaceLine();
            }
        }
    }

    /// <summary>"People on the photo", for the details: their names.</summary>
    public string PeopleOnPhotoText => string.Join(", ", Faces.Where(face => face.HasName).Select(face => face.Label).Distinct(StringComparer.CurrentCulture));

    public bool HasPeopleOnPhoto => PeopleOnPhotoText.Length > 0;

    /// <summary>A face was corrected here: People's pages and the search read their names again.</summary>
    public event EventHandler? PeopleChanged;

    /// <summary>The faces of the photo on screen (none while People is off: the catalog has none).</summary>
    private async Task LoadFacesAsync()
    {
        var mine = ++facesVersion;
        var assetId = Asset?.AssetId;
        if (assetId != facesAssetId)
        {
            // Another photo: what was said about the last one goes, and so does a frame being drawn.
            facesAssetId = assetId;
            IsMarkingFace = false;
            FaceNotice = "";
        }

        Faces.Clear();
        RaiseFaces();
        if (assetId is null)
        {
            return;
        }

        if (!peopleOnRead)
        {
            // Once per viewer: People on or off (Mark a face only when on).
            peopleOnRead = true;
            try
            {
                peopleOn = (await coordinator.GetPeopleStatusAsync(paths).ConfigureAwait(true)).IsEnabled;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PearlLog.Warning("people", "Could not read whether People is on.", ex);
            }

            OnPropertyChanged(nameof(IsMarkFaceAvailable));
        }

        IReadOnlyList<PhotoFace> faces;
        try
        {
            faces = await coordinator.GetPhotoFacesAsync(paths, assetId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("people", "Could not read the faces of a photo.", ex);
            return;
        }

        if (mine != facesVersion)
        {
            return;
        }

        foreach (var face in faces)
        {
            Faces.Add(new ViewerFaceViewModel(face));
        }

        RaiseFaces();
    }

    /// <summary>The people to choose from when correcting a face (not hidden; favorites, named, without a name).</summary>
    public async Task<IReadOnlyList<PersonSummary>> PeopleForChoiceAsync()
    {
        var list = await coordinator.ListPeopleAsync(paths).ConfigureAwait(true);
        return list.Favorites.Concat(list.Named).Concat(list.Unnamed).ToList();
    }

    /// <summary>"This is…": someone else (or a new person); "Not them": a lasting no. A face gone meanwhile: said plainly.</summary>
    public async Task<string?> CorrectFaceAsync(ViewerFaceViewModel face, string? personId, string? newName, bool notThem)
    {
        try
        {
            if (notThem && face.Face.PersonId is { } wrong)
            {
                await coordinator.AnswerFaceAsync(paths, face.Face.FaceId, wrong, FaceAnswerKind.No).ConfigureAwait(true);
            }
            else if (personId is not null || newName is not null)
            {
                await coordinator.AssignFaceAsync(paths, face.Face.FaceId, face.Face.PersonId, personId, personId is null ? newName : null).ConfigureAwait(true);
            }

            await LoadFacesAsync().ConfigureAwait(true);
            PeopleChanged?.Invoke(this, EventArgs.Empty);
            return null;
        }
        catch (KeyNotFoundException)
        {
            await LoadFacesAsync().ConfigureAwait(true);
            return Strings.People_FaceGoneViewer;
        }
    }

    /// <summary>
    /// The frame drawn (fractions of the upright photo) and who it is: a person (<paramref name="personId"/>), a new one
    /// with <paramref name="newName"/>, or a new one without a name (both null). The line says what happened.
    /// </summary>
    public async Task MarkFaceAsync(FaceBox box, string? personId, string? newName, string? personName)
    {
        IsMarkingFace = false;
        if (Asset?.AssetId is not { } assetId || box.Width <= 0.005 || box.Height <= 0.005)
        {
            return;
        }

        newName = string.IsNullOrWhiteSpace(newName) ? null : newName.Trim();
        MarkedFace? marked;
        try
        {
            marked = await coordinator.MarkFaceAsync(paths, assetId, box, personId, personId is null ? newName : null).ConfigureAwait(true);
        }
        catch (KeyNotFoundException)
        {
            FaceNotice = Strings.Viewer_MarkFacePersonGone;
            return;
        }
        catch (ArgumentException)
        {
            // A frame without a size: nothing to mark.
            return;
        }

        if (marked is null)
        {
            FaceNotice = Strings.Viewer_MarkFaceUnreadable;
            return;
        }

        var name = personId is not null ? personName : newName;
        var done = name is { Length: > 0 } ? PearlText.Format(Strings.Viewer_MarkFaceDone, name) : Strings.Viewer_MarkFaceDoneNoName;
        FaceNotice = marked.WasFound
            ? name is { Length: > 0 } ? PearlText.Format(Strings.Viewer_MarkFaceWasFound, name) : Strings.Viewer_MarkFaceWasFoundNoName
            // Taken by its frame (no eyes and mouth found in it): who it is, then the quiet word that it is known less well.
            : !marked.PointsFound ? done + " " + Strings.Viewer_MarkFaceByFrame
            : done;
        await LoadFacesAsync().ConfigureAwait(true);
        PeopleChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>"Remove the marked face": only a face marked by hand (<see cref="PhotoFace.IsManual"/>).</summary>
    public async Task RemoveMarkedFaceAsync(ViewerFaceViewModel face)
    {
        if (!face.Face.IsManual)
        {
            return;
        }

        if (await coordinator.RemoveMarkedFaceAsync(paths, face.Face.FaceId).ConfigureAwait(true))
        {
            FaceNotice = Strings.Viewer_MarkedFaceRemoved;
        }

        await LoadFacesAsync().ConfigureAwait(true);
        PeopleChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseFaceLine()
    {
        OnPropertyChanged(nameof(FaceLineText));
        OnPropertyChanged(nameof(HasFaceLine));
        OnPropertyChanged(nameof(FaceLineIcon));
    }

    private ICommand? toggleFacesCommand;

    public ICommand ToggleFacesCommand => toggleFacesCommand ??= new RelayCommand(() => ShowFaces = !ShowFaces);

    private void RaiseFaces()
    {
        OnPropertyChanged(nameof(HasFaces));
        OnPropertyChanged(nameof(CanShowFaces));
        OnPropertyChanged(nameof(IsMarkFaceAvailable));
        OnPropertyChanged(nameof(PeopleOnPhotoText));
        OnPropertyChanged(nameof(HasPeopleOnPhoto));
    }
}
