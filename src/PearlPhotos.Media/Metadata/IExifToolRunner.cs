namespace PearlPhotos.Media;

public interface IExifToolRunner
{
    Task<string> ReadJsonAsync(string filePath, CancellationToken cancellationToken = default);
}

