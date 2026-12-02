using Microsoft.Win32;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// The part of the registry the "Open with" registration writes, behind a root that can be replaced: the real one is
/// HKEY_CURRENT_USER; tests use an in-memory store or a temporary HKCU\Software\PearlPhotosTest-{guid} key, so they
/// never touch the owner's real file associations. Paths are relative to the root ("Software\Classes\.jpg").
/// </summary>
public interface IRegistryStore
{
    bool KeyExists(string path);

    /// <summary>A string value; <paramref name="name"/> "" is the key's default value. Null when absent.</summary>
    string? GetString(string path, string name);

    bool HasValue(string path, string name);

    /// <summary>Creates the key when needed and writes the string value.</summary>
    void SetString(string path, string name, string value);

    void DeleteValue(string path, string name);

    /// <summary>Deletes the key and everything under it (nothing when it does not exist).</summary>
    void DeleteTree(string path);

    /// <summary>Whether the key has no values and no subkeys (a key that does not exist is empty).</summary>
    bool IsEmpty(string path);
}

/// <summary>Registry keys under a real <see cref="RegistryKey"/> root (HKCU itself, or a temporary key in tests).</summary>
public sealed class RegistryKeyStore : IRegistryStore
{
    private readonly RegistryKey root;

    public RegistryKeyStore(RegistryKey root)
    {
        this.root = root ?? throw new ArgumentNullException(nameof(root));
    }

    /// <summary>The current user's own hive: what Windows reads for this user's "Open with" (no administrator rights).</summary>
    public static RegistryKeyStore CurrentUser() => new(Registry.CurrentUser);

    public bool KeyExists(string path)
    {
        using var key = root.OpenSubKey(path);
        return key is not null;
    }

    public string? GetString(string path, string name)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue(name) as string;
    }

    public bool HasValue(string path, string name)
    {
        using var key = root.OpenSubKey(path);
        return key is not null && key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    public void SetString(string path, string name, string value)
    {
        using var key = root.CreateSubKey(path, writable: true);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void DeleteValue(string path, string name)
    {
        using var key = root.OpenSubKey(path, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    public void DeleteTree(string path) => root.DeleteSubKeyTree(path, throwOnMissingSubKey: false);

    public bool IsEmpty(string path)
    {
        using var key = root.OpenSubKey(path);
        return key is null || (key.ValueCount == 0 && key.SubKeyCount == 0);
    }
}

/// <summary>The registry as a dictionary, for tests and the design capture: nothing reaches Windows.</summary>
public sealed class InMemoryRegistryStore : IRegistryStore
{
    private readonly Dictionary<string, Dictionary<string, string>> keys = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> Keys => keys.Keys;

    public bool KeyExists(string path) => keys.ContainsKey(Normalize(path));

    public string? GetString(string path, string name)
        => keys.TryGetValue(Normalize(path), out var values) && values.TryGetValue(name, out var value) ? value : null;

    public bool HasValue(string path, string name) => keys.TryGetValue(Normalize(path), out var values) && values.ContainsKey(name);

    public void SetString(string path, string name, string value)
    {
        var normalized = Normalize(path);
        var parts = normalized.Split('\\');
        for (var count = 1; count <= parts.Length; count++)
        {
            var parent = string.Join('\\', parts.Take(count));
            if (!keys.ContainsKey(parent))
            {
                keys[parent] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        keys[normalized][name] = value;
    }

    public void DeleteValue(string path, string name)
    {
        if (keys.TryGetValue(Normalize(path), out var values))
        {
            values.Remove(name);
        }
    }

    public void DeleteTree(string path)
    {
        var normalized = Normalize(path);
        foreach (var key in keys.Keys.Where(key => key.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                                                   || key.StartsWith(normalized + "\\", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            keys.Remove(key);
        }
    }

    public bool IsEmpty(string path)
    {
        var normalized = Normalize(path);
        return !keys.TryGetValue(normalized, out var values)
               || (values.Count == 0 && !keys.Keys.Any(key => key.StartsWith(normalized + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    private static string Normalize(string path) => path.Trim('\\');
}
