using PearlPhotos.Storage;

namespace PearlPhotos.Import;

/// <summary>
/// The items earlier iPhone imports brought into the library, matched the way the iPhone describes an item on every
/// scan (T58): the same file name and size, and the same creation date (else the same modified date) within two
/// seconds. When the device reports no dates on either side, name and size decide. A match means "imported from an
/// iPhone before": the new scan shows it as already in the library, and an import skips it without copying it again
/// (an iPhone that converts photos while copying gives different bytes each time, so the bytes can't tell).
/// </summary>
public sealed class IPhonePriorImports
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(2);

    /// <summary>The photo extensions one iPhone photo comes as: its HEIC original, or the JPEG the iPhone converts it to.</summary>
    private static readonly HashSet<string> PhotoForms = new(StringComparer.OrdinalIgnoreCase) { ".HEIC", ".HEIF", ".JPG", ".JPEG" };

    private readonly Dictionary<(string Name, long Size), List<IPhoneImportedItem>> byNameAndSize;
    private readonly ILookup<string, IPhoneImportedItem> byName;
    private readonly ILookup<string, IPhoneImportedItem> byPhotoStem;

    public IPhonePriorImports(IEnumerable<IPhoneImportedItem> items)
    {
        var all = items.ToList();
        byNameAndSize = all
            .Where(item => item.FileSize is not null)
            .GroupBy(item => (item.SourceName.ToUpperInvariant(), item.FileSize!.Value))
            .ToDictionary(group => group.Key, group => group.ToList());
        byName = all.ToLookup(item => item.SourceName.ToUpperInvariant());
        byPhotoStem = all.Where(item => PhotoForms.Contains(Path.GetExtension(item.SourceName))).ToLookup(item => PhotoStem(item.SourceName));
    }

    /// <summary>The name without its photo extension ("IMG_2046"), upper case.</summary>
    public static string PhotoStem(string name) => Path.GetFileNameWithoutExtension(name).ToUpperInvariant();

    /// <summary>A photo extension an iPhone photo can come as (HEIC original or JPEG conversion).</summary>
    public static bool IsPhotoForm(string name) => PhotoForms.Contains(Path.GetExtension(name));

    /// <summary>
    /// T133: the asset an earlier import made of this photo in its other form: its HEIC original when the iPhone now gives
    /// a JPEG conversion of it, or the other way round. Same name without extension, same creation date (two seconds).
    /// </summary>
    public string? FindOtherForm(string name, DateTimeOffset? createdAtUtc)
    {
        if (createdAtUtc is not { } created || !IsPhotoForm(name))
        {
            return null;
        }

        var extension = Path.GetExtension(name);
        return byPhotoStem[PhotoStem(name)]
            .FirstOrDefault(item => !string.Equals(Path.GetExtension(item.SourceName), extension, StringComparison.OrdinalIgnoreCase)
                && item.CapturedAtUtc is { } captured && Near(created, captured))?.AssetId;
    }

    public static IPhonePriorImports Empty { get; } = new([]);

    public static async Task<IPhonePriorImports> LoadAsync(Core.LibraryPaths paths, CancellationToken cancellationToken = default)
        => new(await new IPhoneImportHistoryStore(paths).ListImportedItemsAsync(cancellationToken).ConfigureAwait(false));

    public int Count => byNameAndSize.Values.Sum(list => list.Count);

    /// <summary>The asset an earlier import made of this item, or null when it wasn't imported before.</summary>
    public string? Find(string name, long? size, DateTimeOffset? createdAtUtc, DateTimeOffset? modifiedAtUtc)
    {
        // T133: an iPhone converting photos while they are read (Transfer to Mac or PC: Automatic) gives another size for
        // the same JPEG on each scan: with a creation date on both sides, the name and the date decide.
        if (createdAtUtc is { } created
            && byName[name.ToUpperInvariant()].FirstOrDefault(item => item.CapturedAtUtc is { } captured && Near(created, captured)) is { } sameDate)
        {
            return sameDate.AssetId;
        }

        if (size is null || !byNameAndSize.TryGetValue((name.ToUpperInvariant(), size.Value), out var matches))
        {
            return null;
        }

        foreach (var item in matches)
        {
            if (createdAtUtc is not null && item.CapturedAtUtc is not null)
            {
                if (Near(createdAtUtc.Value, item.CapturedAtUtc.Value))
                {
                    return item.AssetId;
                }

                continue;
            }

            if (modifiedAtUtc is not null && item.ModifiedAtUtc is not null)
            {
                if (Near(modifiedAtUtc.Value, item.ModifiedAtUtc.Value))
                {
                    return item.AssetId;
                }

                continue;
            }

            // No date on either side to compare: the iPhone's name and exact size decide.
            if (createdAtUtc is null && modifiedAtUtc is null && item.CapturedAtUtc is null && item.ModifiedAtUtc is null)
            {
                return item.AssetId;
            }
        }

        return null;
    }

    /// <summary>Any earlier import of a file with this name (and size, when known): such a file without dates is ambiguous.</summary>
    public bool HasName(string name, long? size)
        => byNameAndSize.Keys.Any(key => key.Name == name.ToUpperInvariant() && (size is null || key.Size == size.Value));

    private static bool Near(DateTimeOffset left, DateTimeOffset right) => (left - right).Duration() <= Tolerance;
}
