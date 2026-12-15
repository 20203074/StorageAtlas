using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

public interface IStorageCleanupService
{
    DeletePreview PrepareDeletePreview(IReadOnlyList<DeleteTarget> targets);

    Task<DeleteBatchResult> MoveToRecycleBinAsync(
        DeleteRequest request,
        IProgress<DeleteProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DeletionLogEntry>> GetDeletionLogsAsync(
        int maxCount = 500,
        CancellationToken cancellationToken = default);
}
