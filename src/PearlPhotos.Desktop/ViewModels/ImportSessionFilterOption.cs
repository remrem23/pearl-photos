using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// An import the grid can be narrowed to: its label in the Filters panel ("15.10.2026 14:05 · iPhone 15 Pro"), and how
/// the grid's banner names it (<see cref="Description"/>: "iPhone 15 Pro, 15 Oct", "the Summer 2024 import").
/// </summary>
public sealed record ImportSessionFilterOption(string Label, string? ImportSessionId, string? Description = null)
{
    private readonly string label = Label;

    /// <summary>
    /// The words, read from the resources in the language now when the option was made from one (<see cref="Key"/>), as
    /// the other filter lists do (T138). T161: "All imports" was made once, in the language of that moment, and an
    /// English page could say "Все импорты".
    /// </summary>
    public string Label
    {
        get => Key is null ? label : Strings.ResourceManager.GetString(Key, Strings.Culture) ?? label;
        init => label = value;
    }

    /// <summary>The resource the words come from (null: the words as given, an import's own label).</summary>
    public string? Key { get; init; }

    public static ImportSessionFilterOption All { get; } = new(Strings.History_AllImports, null) { Key = nameof(Strings.History_AllImports) };

    /// <summary>The import's name, first in the list (T56, W9); a long one is cut there with "…".</summary>
    public string? Name { get; init; }

    /// <summary>When it was imported, after the name ("15.10.2026"); empty for All imports.</summary>
    public string When { get; init; } = "";

    public string DisplayName => Name ?? Label;

    public override string ToString()
        => Label;
}
