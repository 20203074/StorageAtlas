using StorageAtlas.Domain.Models;

namespace StorageAtlas.Domain.Interfaces;

public interface IFileHashCacheRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, FileHashCacheEntry>> GetByPathsAsync(
        IReadOnlyList<string> fullPaths,
        CancellationToken cancellationToken = default);

    Task UpsertBatchAsync(
        IReadOnlyList<FileHashCacheEntry> entries,
        CancellationToken cancellationToken = default);
}
