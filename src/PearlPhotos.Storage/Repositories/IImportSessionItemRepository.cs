using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public interface IImportSessionItemRepository
{
    Task AddAsync(ImportSessionItem item, CancellationToken cancellationToken = default);

    Task<ImportSessionItem?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImportSessionItem>> ListBySessionIdAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<int> CountBySessionIdAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImportSessionItem>> ListPendingBySessionIdAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImportSessionItem>> ListSelectedEligibleBySessionIdAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<int> CountSelectedEligibleAsync(string sessionId, CancellationToken cancellationToken = default);

    Task SetSelectionAsync(string sessionId, string itemId, bool selected, CancellationToken cancellationToken = default);

    Task SetSelectionAsync(string sessionId, IReadOnlyCollection<string> itemIds, bool selected, CancellationToken cancellationToken = default);

    Task<int> SelectEligibleAsync(string sessionId, IReadOnlyCollection<IPhoneMediaPlanningStatus> statuses, CancellationToken cancellationToken = default);

    Task ClearSelectionAsync(string sessionId, CancellationToken cancellationToken = default);

    Task UpdateAsync(ImportSessionItem item, CancellationToken cancellationToken = default);
}
