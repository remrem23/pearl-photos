using System.Globalization;
using System.Text;

namespace PearlPhotos.Import;

/// <summary>
/// The scan timing (T73a) in words and numbers per object and per folder, and a comparison of two runs' file
/// identities (persistent ids, object ids, names: all hashed) across a reconnect, a lock or another day.
/// </summary>
public static class IPhoneScanTimingSummary
{
    public static string Format(WpdScanTimingReport report, double lookupMs)
    {
        var text = new StringBuilder();
        var first = report.FirstScan;
        text.AppendLine($"Find the iPhone (device list): {Ms(lookupMs)}");
        text.AppendLine($"Open it read-only: {Ms(report.OpenMs)}");
        text.AppendLine($"First read of each object: {Describe(report.FirstRead)}");
        text.AppendLine($"First scan: {first.Objects} objects ({first.Files} files, {first.Folders} folders incl. the device) in {Ms(first.TotalMs)}");
        text.AppendLine($"  listing ids, one at a time: {Ms(first.EnumerateMs)} ({PerItem(first.EnumerateMs, first.Objects)} an object, {PerItem(first.EnumerateMs, first.Folders)} a folder)");
        text.AppendLine($"  reading properties: {Ms(first.PropertiesMs)} ({PerItem(first.PropertiesMs, first.Objects)} an object)");
        text.AppendLine($"Ids only, the same folders again: one at a time {Ms(report.IdsOnlyOneAtATimeMs)} ({PerItem(report.IdsOnlyOneAtATimeMs, first.Objects)} an object), {report.BatchSize} at a time {Ms(report.IdsOnlyBatchedMs)} ({PerItem(report.IdsOnlyBatchedMs, first.Objects)} an object)");
        text.AppendLine($"  against the first scan: {Ratio(report.IdsOnlyBatchedMs, first.TotalMs)} of its time");

        var properties = report.Properties;
        text.AppendLine($"Properties of {properties.Sample} files spread over the scan:");
        text.AppendLine($"  every property: {Ms(properties.AllPropertiesMs)} ({PerItem(properties.AllPropertiesMs, properties.Sample)} a file)");
        text.AppendLine($"  only the {WpdPortableDeviceApi.ScanKeys.Count} a scan needs: {Ms(properties.NeededPropertiesMs)} ({PerItem(properties.NeededPropertiesMs, properties.Sample)} a file)");
        if (!properties.BulkAvailable)
        {
            text.AppendLine($"  bulk: not offered ({properties.BulkError})");
        }
        else
        {
            text.AppendLine(properties.BulkNeededPropertiesMs is { } bulkMs
                ? $"  bulk, the same files in one request: {Ms(bulkMs)} ({PerItem(bulkMs, properties.Sample)} a file), {properties.BulkResults} results"
                : $"  bulk, the same files in one request: failed ({properties.BulkError})");
            if (properties.BulkFolderName is not null)
            {
                text.AppendLine(properties.BulkFolderMs is { } folderMs
                    ? $"  bulk, everything in {properties.BulkFolderName} in one request: {Ms(folderMs)}, {properties.BulkFolderResults} results"
                    : $"  bulk, everything in {properties.BulkFolderName}: failed ({properties.BulkError})");
            }
        }

        var lookup = report.PersistentIdLookup;
        text.AppendLine(lookup.Error is null
            ? $"Persistent ids back to object ids: {lookup.Sample} in one call, {Ms(lookup.Ms)}; found {lookup.Found}, the same object as scanned {lookup.Matching}"
            : $"Persistent ids back to object ids: {lookup.Error}");

        if (NewestFirst(report) is { } newest)
        {
            text.AppendLine($"Newest photo folder first ({newest.Name}, {newest.Files} files): {Ms(newest.Ms)} from an open device (its parent's listing, the folders' properties, then the folder)");
        }

        text.AppendLine("Folders (children, files, listing, children's properties; the folder's own dates and size):");
        foreach (var folder in report.Folders)
        {
            text.AppendLine($"  {new string(' ', folder.Depth * 2)}{folder.Name}: {folder.Children} children, {folder.Files} files, {Ms(folder.EnumerateMs)} + {Ms(folder.ChildPropertiesMs)}; {OwnFacts(folder)}");
        }

        return text.ToString();
    }

    /// <summary>
    /// How long, from an open device, the newest photo folder takes when read first: its parent folder's listing and its
    /// children's properties (to learn the folder names), then the newest folder's listing and properties.
    /// </summary>
    public static (string Name, int Files, double Ms)? NewestFirst(WpdScanTimingReport report)
    {
        if (WpdPortableDeviceApi.NewestPhotoFolder(report.Folders.Select(folder => (folder.Name, folder.Name))) is not { } newest)
        {
            return null;
        }

        var folder = report.Folders.First(candidate => candidate.Name == newest.Name);
        var path = new List<WpdFolderTiming>();
        for (var parent = report.Folders.FirstOrDefault(candidate => candidate.Name == folder.ParentName);
             parent is not null;
             parent = report.Folders.FirstOrDefault(candidate => candidate.Name == parent.ParentName && candidate.Depth < parent.Depth))
        {
            path.Add(parent);
        }

        return (folder.Name, folder.Files, path.Sum(step => step.EnumerateMs + step.ChildPropertiesMs) + folder.EnumerateMs + folder.ChildPropertiesMs);
    }

    /// <summary>One file a line: hashes and facts, for comparing runs.</summary>
    public static IEnumerable<string> IdentityLines(IEnumerable<WpdObjectIdentity> files)
    {
        yield return "object_id_hash\tpersistent_id_hash\tname_hash\tsize\tcreated_utc\tfolder";
        foreach (var file in files)
        {
            yield return string.Join('\t',
                file.ObjectIdHash,
                file.PersistentIdHash ?? "-",
                file.NameHash,
                file.Size?.ToString(CultureInfo.InvariantCulture) ?? "-",
                file.CreatedAtUtc?.ToString("O", CultureInfo.InvariantCulture) ?? "-",
                file.Folder);
        }
    }

    public static IReadOnlyList<WpdObjectIdentity> ParseIdentityLines(IEnumerable<string> lines)
        => lines.Skip(1)
            .Select(line => line.Split('\t'))
            .Where(parts => parts.Length >= 6)
            .Select(parts => new WpdObjectIdentity(
                parts[0],
                parts[1] == "-" ? null : parts[1],
                parts[2],
                parts[3] == "-" ? null : long.Parse(parts[3], CultureInfo.InvariantCulture),
                parts[4] == "-" ? null : DateTimeOffset.Parse(parts[4], CultureInfo.InvariantCulture),
                parts[5]))
            .ToList();

    /// <summary>What stayed the same from one run to the next, matched by persistent id.</summary>
    public sealed record Comparison(int Before, int After, int SamePersistentId, int SamePersistentIdSameObjectId, int SamePersistentIdSameNameAndSize, int NameAndSizeWithoutTheirPersistentId);

    public static Comparison Compare(IReadOnlyList<WpdObjectIdentity> before, IReadOnlyList<WpdObjectIdentity> after)
    {
        var earlier = before.Where(file => file.PersistentIdHash is not null).GroupBy(file => file.PersistentIdHash!).ToDictionary(group => group.Key, group => group.First());
        var same = after.Where(file => file.PersistentIdHash is not null && earlier.ContainsKey(file.PersistentIdHash)).ToList();
        var nameAndSize = before.Select(file => (file.NameHash, file.Size)).ToHashSet();
        return new Comparison(
            before.Count,
            after.Count,
            same.Count,
            same.Count(file => earlier[file.PersistentIdHash!].ObjectIdHash == file.ObjectIdHash),
            same.Count(file => earlier[file.PersistentIdHash!] is var old && old.NameHash == file.NameHash && old.Size == file.Size),
            // Known by name and size, but under a persistent id not seen before: what matching by persistent id would miss.
            after.Count(file => (file.PersistentIdHash is null || !earlier.ContainsKey(file.PersistentIdHash))
                                && nameAndSize.Contains((file.NameHash, file.Size))));
    }

    private static string OwnFacts(WpdFolderTiming folder)
    {
        var interesting = folder.OwnProperties
            .Where(property => property.Name.Contains("DATE", StringComparison.Ordinal)
                               || property.Name.Contains("SIZE", StringComparison.Ordinal)
                               || property.Name.Contains("COUNT", StringComparison.Ordinal)
                               || property.Name.Contains("CHILD", StringComparison.Ordinal))
            .Select(property => $"{property.Name}={property.Value ?? "-"}")
            .ToList();
        return interesting.Count == 0
            ? $"{folder.OwnProperties.Count} own properties, no date, size or count among them"
            : string.Join(", ", interesting);
    }

    private static string Describe(WpdFirstRead firstRead) => firstRead switch
    {
        WpdFirstRead.Needed => $"only the {WpdPortableDeviceApi.ScanKeys.Count} properties a scan needs, one object at a time",
        WpdFirstRead.NameOnly => $"only the name and kind ({WpdPortableDeviceApi.NameKeys.Count} properties), one object at a time",
        WpdFirstRead.Bulk => $"the {WpdPortableDeviceApi.ScanKeys.Count} properties a scan needs, each folder in one bulk request",
        _ => "every property, one object at a time (as the scanner does)"
    };

    private static string Ms(double ms) => ms >= 10_000
        ? $"{ms / 1000:0.0} s"
        : $"{ms:0} ms";

    private static string PerItem(double ms, int count) => count == 0 ? "-" : $"{ms / count:0.00} ms";

    private static string Ratio(double part, double whole) => whole <= 0 ? "-" : $"{part / whole:P0}";
}
