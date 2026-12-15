using StorageAtlas.Domain.Models;

namespace StorageAtlas.Domain.Interfaces;

public interface IDeletionLogRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task AppendLogsAsync(
        IReadOnlyList<DeletionLogEntry> entries,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DeletionLogEntry>> GetRecentLogsAsync(
        int maxCount = 500,
        CancellationToken cancellationToken = default);
}
