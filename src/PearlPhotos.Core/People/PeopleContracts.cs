namespace PearlPhotos.Core;

/// <summary>T205: where the face search of People is.</summary>
public enum PeopleScanState
{
    /// <summary>People is off (the default): no model is loaded, no photo is looked at.</summary>
    Off,

    /// <summary>On, and photos wait to be looked at; the search has not started yet.</summary>
    NotStarted,

    Running,

    /// <summary>Paused by the person (or by Pearl when the library closed): it goes on from where it stopped.</summary>
    Paused,

    /// <summary>D60: the first look waits while the laptop runs on its battery; it goes on by itself on mains power.</summary>
    OnBattery,

    /// <summary>Waits while an import or a copy runs.</summary>
    Waiting,

    /// <summary>Every photo is looked at; new ones are looked at when they come.</summary>
    Done,

    /// <summary>
    /// T207: all background work is paused (the tray's "Pause background work"); it goes on when that is resumed. The
    /// person's own pause of People and the battery's stay as they are.
    /// </summary>
    BackgroundPaused
}

/// <summary>
/// T205: People for the screen: on or off, "checked N of M" photos, faces and people found, about how long is left, and
/// whether people are being put together again just now.
/// </summary>
/// <param name="FirstPassDone">D60: the library was looked through once; only then does the Review tab ask "Is this Anna?".</param>
/// <param name="AnswersSinceRebuild">D60: the person's answers since people were last put together.</param>
/// <param name="SuggestRebuild">D60: <see cref="PeopleRules.SuggestRebuildAfterAnswers"/> answers or more: time to offer "Rebuild people".</param>
public sealed record PeopleStatus(
    bool IsEnabled,
    PeopleScanState State,
    int PhotosChecked,
    int PhotosTotal,
    int Faces,
    int People,
    int ToReview,
    TimeSpan? Remaining,
    bool IsRebuilding,
    bool ModelsInstalled = true,
    bool FirstPassDone = false,
    int AnswersSinceRebuild = 0,
    bool SuggestRebuild = false);

/// <summary>T205 (D60): People's rules that the screen also needs.</summary>
public static class PeopleRules
{
    /// <summary>A person's card appears from this many photos with their face (fewer: kept, not a person, unless the person names them).</summary>
    public const int MinPhotos = 5;

    /// <summary>After this many answers since the last rebuild, Pearl offers "Rebuild people with your answers".</summary>
    public const int SuggestRebuildAfterAnswers = 100;
}

/// <summary>T205 (D60): the Review tab's view, remembered in the settings.</summary>
public enum PeopleReviewView
{
    /// <summary>One face at a time, large (the first time).</summary>
    OneByOne,

    /// <summary>A grid of one person's faces, to untick the wrong ones.</summary>
    Grid
}

/// <summary>T205: a face's place on its photo, as fractions (0..1) of the upright photo.</summary>
public sealed record FaceBox(double X, double Y, double Width, double Height);

/// <summary>T205: how a face belongs to its person.</summary>
public enum FaceAssignment
{
    /// <summary>Nobody yet (seen once or twice, or not sure).</summary>
    None,

    /// <summary>Pearl put it there.</summary>
    Auto,

    /// <summary>The person said "yes" (or chose it as the cover): never moved by Pearl.</summary>
    Confirmed
}

/// <summary>
/// T205: one face on a photo. <see cref="IsSmall"/>: too small or unclear to be compared on its own (it joins a person
/// only when very close). <see cref="ThumbnailPath"/>: the photo's small thumbnail (the face is cut from it by the box).
/// <see cref="IsManual"/> (T207): marked by the person ("Mark a face"); only these can be taken away again
/// (<c>RemoveMarkedFaceAsync</c>).
/// </summary>
public sealed record PhotoFace(
    string FaceId,
    string AssetId,
    FaceBox Box,
    string? PersonId,
    string? PersonName,
    FaceAssignment Assignment,
    double Score,
    bool IsSmall,
    string? ThumbnailPath = null,
    bool IsManual = false);

/// <summary>
/// T207: a face the person marked by hand. <see cref="FaceId"/>: the face (a face Pearl had already found in that place,
/// when there was one: <see cref="WasFound"/>); <see cref="PersonId"/>: whose it is now. <see cref="PointsFound"/>: the
/// eyes, nose and mouth were found in the box (a closer look with a lower bar), so the face is compared as well as one
/// Pearl found; false: it was lined up by the box alone (a profile, the back of a head) and is compared less surely.
/// </summary>
public sealed record MarkedFace(string FaceId, string PersonId, bool WasFound, bool PointsFound);

/// <summary>T205: a person's cover: one of their faces, its photo and its box (the person's choice or Pearl's best face).</summary>
public sealed record PersonCover(string FaceId, string AssetId, FaceBox Box, string? ThumbnailPath);

/// <summary>
/// T205: a person's card. <see cref="PhotoCount"/>: the photos they are on that the library shows (Live Photo once, not in
/// the trash, not missing); <see cref="IsFavorite"/> people come first in <see cref="FavoriteOrder"/>.
/// </summary>
public sealed record PersonSummary(
    string PersonId,
    string? Name,
    int PhotoCount,
    int FaceCount,
    int ConfirmedFaces,
    bool IsFavorite,
    int? FavoriteOrder,
    bool IsHidden,
    DateOnly? BirthDate,
    PersonCover? Cover,
    DateTimeOffset? FirstPhoto,
    DateTimeOffset? LastPhoto);

/// <summary>
/// T205: the People page: favorites in their order, then named people by number of photos, then people without a name
/// (a block of their own, PEOPLE_WISHES), and how many are hidden and how many questions wait.
/// </summary>
public sealed record PeopleList(
    IReadOnlyList<PersonSummary> Favorites,
    IReadOnlyList<PersonSummary> Named,
    IReadOnlyList<PersonSummary> Unnamed,
    IReadOnlyList<PersonSummary> Hidden,
    int ToReview);

/// <summary>T205: what the "Review" page asks.</summary>
public enum PeopleQuestionKind
{
    /// <summary>"Is this Anna?" about one face: Yes, No, or "This is…".</summary>
    IsThisPerson,

    /// <summary>"Is this one person?" about two people: Merge or Different people.</summary>
    SamePerson
}

/// <summary>
/// T205: one question of the "Review" page, the most useful first: about named and favorite people, about faces that
/// decide many others, the closest ones. <see cref="Similarity"/>: SFace's cosine (0.43–0.53 "maybe the same person").
/// </summary>
public sealed record PeopleQuestion(
    string QuestionId,
    PeopleQuestionKind Kind,
    string PersonId,
    string? PersonName,
    PhotoFace? Face,
    string? OtherPersonId,
    string? OtherPersonName,
    double Similarity,
    double Weight,
    PersonCover? PersonCover = null,
    PersonCover? OtherPersonCover = null);

/// <summary>T205: the "Review" page: a page of questions and how many there are in all.</summary>
public sealed record PeopleQuestionPage(IReadOnlyList<PeopleQuestion> Questions, int Total);

/// <summary>T205: an answer about one face.</summary>
public enum FaceAnswerKind
{
    /// <summary>"Yes, this is them": the face is confirmed and becomes one of the person's samples.</summary>
    Yes,

    /// <summary>"No": a hard rule, Pearl never puts this face with this person again.</summary>
    No
}

/// <summary>T205: "Rebuild people with your answers": what moved and what is left to review.</summary>
public sealed record PeopleRebuildResult(int FacesMoved, int ToReview, int People, int Faces, TimeSpan Took);

/// <summary>T205: photos with several people: all of them together, or any of them.</summary>
public enum PeopleMatch
{
    All,
    Any
}

/// <summary>T206: "Most often with…" on a person's page: another person and the photos they share.</summary>
public sealed record PersonCompanion(string PersonId, string? Name, int PhotosTogether, PersonCover? Cover);

/// <summary>T205: what "Turn off and erase face data" took away.</summary>
public sealed record PeopleEraseResult(int Faces, int People, int Answers);

/// <summary>T205: the progress of the face search, as it goes.</summary>
public sealed record PeopleScanProgress(PeopleScanState State, int PhotosChecked, int PhotosTotal, int Faces, TimeSpan? Remaining);

/// <summary>
/// T205: which faces are clear enough to be compared on their own (T192's gate: the detector at least 0.8 sure, the face at
/// least 48 pixels high on the 1024-pixel frame). Smaller ones are kept and shown, and join a person only when very close.
/// </summary>
public static class FaceQuality
{
    public const double MinScore = 0.8;

    public const double MinPixels = 48;

    public static bool IsClear(double score, double sizePixels) => score >= MinScore && sizePixels >= MinPixels;
}
