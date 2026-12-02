namespace PearlPhotos.Core;

/// <summary>
/// A camera as people call it (T56, W13): "Canon EOS 5D", not "Canon Canon EOS 5D"; "Nikon D750", not "NIKON
/// CORPORATION NIKON D750". The maker's legal name becomes its short name, and it is not repeated when the model already
/// starts with it. Null when the file says nothing.
/// </summary>
public static class CameraName
{
    // What cameras write as their maker, and the name people use.
    private static readonly (string Written, string Short)[] Makers =
    [
        ("NIKON CORPORATION", "Nikon"),
        ("NIKON", "Nikon"),
        ("OLYMPUS IMAGING CORP.", "Olympus"),
        ("OLYMPUS CORPORATION", "Olympus"),
        ("OLYMPUS OPTICAL CO.,LTD", "Olympus"),
        ("OM Digital Solutions", "OM System"),
        ("Canon", "Canon"),
        ("SONY", "Sony"),
        ("FUJIFILM", "Fujifilm"),
        ("Panasonic", "Panasonic"),
        ("PENTAX Corporation", "Pentax"),
        ("RICOH IMAGING COMPANY, LTD.", "Ricoh"),
        ("EASTMAN KODAK COMPANY", "Kodak"),
        ("SAMSUNG", "Samsung"),
        ("LEICA CAMERA AG", "Leica"),
        ("HUAWEI", "Huawei"),
        ("Xiaomi", "Xiaomi"),
        ("Google", "Google"),
        ("Apple", "Apple"),
        ("GoPro", "GoPro"),
        ("DJI", "DJI"),
    ];

    public static string? Format(string? make, string? model)
    {
        var maker = Short(make?.Trim());
        var name = model?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return string.IsNullOrEmpty(maker) ? null : maker;
        }

        if (string.IsNullOrEmpty(maker))
        {
            return name;
        }

        // "NIKON D750" from Nikon: the model already says the maker; it is written the maker's way.
        foreach (var written in new[] { maker, make!.Trim() }.Concat(Makers.Where(entry => entry.Short == maker).Select(entry => entry.Written)))
        {
            if (name.StartsWith(written + " ", StringComparison.OrdinalIgnoreCase) || name.Equals(written, StringComparison.OrdinalIgnoreCase))
            {
                return maker + name[written.Length..];
            }
        }

        return $"{maker} {name}";
    }

    private static string? Short(string? make)
    {
        if (string.IsNullOrEmpty(make))
        {
            return null;
        }

        foreach (var (written, shortName) in Makers)
        {
            if (make.Equals(written, StringComparison.OrdinalIgnoreCase))
            {
                return shortName;
            }
        }

        // An unknown maker in capitals ("ACME OPTICS"): as a name ("Acme Optics"); otherwise as written.
        return make.Any(char.IsLower) ? make : string.Join(" ", make.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Length <= 3 ? word : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));
    }

}
