using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

public sealed record SortFilterOption(string Label, LibraryCatalogSortMode SortMode)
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

    public static IReadOnlyList<SortFilterOption> Defaults { get; } =
    [
        new(Strings.Filter_NewestFirst, LibraryCatalogSortMode.NewestFirst) { Key = nameof(Strings.Filter_NewestFirst) },
        new(Strings.Filter_OldestFirst, LibraryCatalogSortMode.OldestFirst) { Key = nameof(Strings.Filter_OldestFirst) },
        new(Strings.Filter_RecentlyImported, LibraryCatalogSortMode.ImportedNewestFirst) { Key = nameof(Strings.Filter_RecentlyImported) },
        new(Strings.Filter_FilenameAz, LibraryCatalogSortMode.FilenameAscending) { Key = nameof(Strings.Filter_FilenameAz) }
    ];

    public override string ToString()
        => Label;
}
