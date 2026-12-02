using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IImportSessionRepository
{
    Task AddAsync(ImportSession session, CancellationToken cancellationToken = default);

    Task<ImportSession?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task UpdateAsync(ImportSession session, CancellationToken cancellationToken = default);

    /// <summary>iPhone lists that can't be imported from any more (a newer one replaces them), except <paramref name="exceptSessionId"/>.</summary>
    Task InvalidateActionableIPhoneSessionsAsync(string? exceptSessionId = null, CancellationToken cancellationToken = default);
}
