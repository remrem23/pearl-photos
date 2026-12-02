using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PearlPhotos.Desktop.Places.CountryMaps;

/// <summary>One file of a country's map as published (a GitHub release file is under 2 GiB: large maps have several).</summary>
public sealed record CountryMapPart(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>A country whose detailed map can be downloaded (tools\map\build-country-map.ps1 makes it and its entry).</summary>
public sealed record CountryMapEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("nameEn")] string NameEn,
    [property: JsonPropertyName("nameRu")] string NameRu,
    [property: JsonPropertyName("bounds")] double[] Bounds,
    [property: JsonPropertyName("maxZoom")] int MaxZoom,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("parts")] IReadOnlyList<CountryMapPart> Parts)
{
    public string Name(bool russian) => russian ? NameRu : NameEn;
}

/// <summary>
/// T203 (D54, D56): the countries whose detailed maps can be downloaded, shipped with Pearl
/// (Places\Catalog\country-maps.json beside the exe). Pearl reads no list from the internet: the sizes and SHA-256 every
/// download is checked against come with Pearl itself; new countries come with a new Pearl.
/// </summary>
public sealed class CountryMapCatalog
{
    private readonly Dictionary<string, CountryMapEntry> byId;

    public CountryMapCatalog(string baseUrl, IReadOnlyList<CountryMapEntry> countries, string osmDate = "", string release = "")
    {
        BaseUrl = baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/";
        Countries = countries;
        OsmDate = osmDate;
        Release = release;
        byId = countries.ToDictionary(country => country.Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Where the parts are: the GitHub release of the maps (each part's address is this plus its file name).</summary>
    public string BaseUrl { get; }

    public IReadOnlyList<CountryMapEntry> Countries { get; }

    public string OsmDate { get; }

    public string Release { get; }

    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "PlacesCatalog", "country-maps.json");

    public CountryMapEntry? Find(string id) => byId.TryGetValue(id, out var entry) ? entry : null;

    public Uri PartAddress(CountryMapPart part) => new(BaseUrl + Uri.EscapeDataString(part.File));

    public static CountryMapCatalog Load(string path)
    {
        using var stream = File.OpenRead(path);
        var file = JsonSerializer.Deserialize<CatalogFile>(stream) ?? throw new InvalidDataException($"{path} is empty.");
        var countries = (file.Countries ?? []).Where(Valid).ToList();
        return new CountryMapCatalog(file.BaseUrl ?? throw new InvalidDataException($"{path} has no baseUrl."), countries, file.OsmDate ?? "", file.Release ?? "");
    }

    /// <summary>The list Pearl ships; empty when it is missing (the window then lists no country).</summary>
    public static CountryMapCatalog LoadDefault()
    {
        try
        {
            return Load(DefaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            PearlPhotos.Core.PearlLog.Warning("places", "The list of country maps could not be read.", ex);
            return new CountryMapCatalog("https://github.com/" + UpdateChecker.ReleasesRepository + "/releases/download/maps/", []);
        }
    }

    private static bool Valid(CountryMapEntry entry)
        => entry.Id is { Length: > 0 } id && id.All(char.IsAsciiLetterOrDigit)
           && entry.Parts is { Count: > 0 } parts && parts.Sum(part => part.Size) == entry.Size
           && entry.Sha256 is { Length: 64 } && parts.All(part => part.Sha256 is { Length: 64 } && part.File is { Length: > 0 } name && !name.Contains('/') && !name.Contains('\\'))
           && entry.Bounds is { Length: 4 };

    private sealed class CatalogFile
    {
        [JsonPropertyName("baseUrl")]
        public string? BaseUrl { get; set; }

        [JsonPropertyName("osmDate")]
        public string? OsmDate { get; set; }

        [JsonPropertyName("release")]
        public string? Release { get; set; }

        [JsonPropertyName("countries")]
        public List<CountryMapEntry>? Countries { get; set; }
    }
}
