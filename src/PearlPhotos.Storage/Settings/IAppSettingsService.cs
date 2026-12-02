using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IAppSettingsService
{
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);

    Task ResetOnboardingAsync(CancellationToken cancellationToken = default);

    Task SetLastLibraryPathAsync(string libraryPath, CancellationToken cancellationToken = default);
}
