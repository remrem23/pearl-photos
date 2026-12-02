using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed record MediaFilterOption(string Label, MediaType? MediaType, bool IsLivePhotoFilter = false)
{
    private readonly string label = Label;

    /// <summary>
    /// The words, read from the resources in the language now when the option was made from one (<see cref="Key"/>), so a
    /// language applied after the options were first made is followed (T138: "Most space" stayed English).
    /// </summary>
    public string Label
    {
        get => Key is null ? label : Strings.ResourceManager.GetString(Key, Strings.Culture) ?? label;
        init => label = value;
    }

    /// <summary>The resource the words come from (null: the words as given).</summary>
    public string? Key { get; init; }

    public static IReadOnlyList<MediaFilterOption> Defaults { get; } =
    [
        new(Strings.Filter_All, null) { Key = nameof(Strings.Filter_All) },
        new(Strings.Filter_Photos, Core.MediaType.Photo) { Key = nameof(Strings.Filter_Photos) },
        new(Strings.Filter_Videos, Core.MediaType.Video) { Key = nameof(Strings.Filter_Videos) },
        new(Strings.Filter_Raw, Core.MediaType.Raw) { Key = nameof(Strings.Filter_Raw) },
        new(Strings.Filter_LivePhotos, null, IsLivePhotoFilter: true) { Key = nameof(Strings.Filter_LivePhotos) }
    ];

    public override string ToString()
        => Label;
}
