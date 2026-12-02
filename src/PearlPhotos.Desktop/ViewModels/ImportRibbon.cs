using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using PearlPhotos.Core;
using PearlPhotos.Import;

namespace PearlPhotos.Desktop;

/// <summary>One small picture of an import page: a sample of the folder, or a file the import has just processed.</summary>
public sealed class ImportPreviewItem : ObservableObject
{
    private static readonly SupportedMediaTypePolicy MediaTypes = new();
    private ImageSource? image;

    public ImportPreviewItem(string path)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
        IsVideo = MediaTypes.GetMediaTypeGuess(Name) == MediaType.Video;
    }

    public string Path { get; }

    public string Name { get; }

    public bool IsVideo { get; }

    /// <summary>The preview once decoded; null meanwhile and for files without one (the page shows a placeholder).</summary>
    public ImageSource? Image
    {
        get => image;
        private set
        {
            if (SetProperty(ref image, value))
            {
                OnPropertyChanged(nameof(HasImage));
            }
        }
    }

    public bool HasImage => Image is not null;

    /// <summary>Starts decoding the preview (off the UI thread); the picture appears when it is ready.</summary>
    public async void Load()
    {
        try
        {
            var loaded = await ImportPreviewImages.LoadAsync(Path).ConfigureAwait(true);
            Image = loaded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }
    }
}

/// <summary>
/// The strip of the last files an import processed. Files are remembered on any thread (the import's progress) and
/// shown on the UI thread when the page's throttled progress applies (<see cref="Apply"/>): at most two new pictures
/// each time (the newest), so even a fast import (duplicates skipped at speed) lets each picture fade in and stay a
/// moment. Paths only: nothing is read from the database.
/// </summary>
public sealed class ImportRibbon
{
    public const int Size = 8;
    public const int MaxNewPerApply = 2;

    private readonly object gate = new();
    private readonly List<string> recent = [];

    public ObservableCollection<ImportPreviewItem> Items { get; } = [];

    /// <summary>Any thread: the file just processed.</summary>
    public void Remember(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        lock (gate)
        {
            recent.Remove(path);
            recent.Add(path);
            if (recent.Count > Size)
            {
                recent.RemoveAt(0);
            }
        }
    }

    /// <summary>Any thread: several files at once (the newest last).</summary>
    public void RememberAll(IEnumerable<string>? paths)
    {
        foreach (var path in paths ?? [])
        {
            Remember(path);
        }
    }

    /// <summary>
    /// UI thread: adds the newest remembered files processed after the newest one shown (up to
    /// <see cref="MaxNewPerApply"/>, oldest first, so the strip stays in order) and drops the oldest beyond
    /// <see cref="Size"/>. Files passed over meanwhile are not shown.
    /// </summary>
    public void Apply()
    {
        string[] wanted;
        lock (gate)
        {
            wanted = [.. recent];
        }

        var newestShown = Items.Count == 0
            ? -1
            : Array.FindLastIndex(wanted, path => string.Equals(path, Items[^1].Path, StringComparison.OrdinalIgnoreCase));
        var fresh = wanted.Skip(newestShown + 1).TakeLast(MaxNewPerApply);
        foreach (var path in fresh)
        {
            var item = new ImportPreviewItem(path);
            Items.Add(item);
            item.Load();
        }

        while (Items.Count > Size)
        {
            Items.RemoveAt(0);
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            recent.Clear();
        }

        Items.Clear();
    }
}
