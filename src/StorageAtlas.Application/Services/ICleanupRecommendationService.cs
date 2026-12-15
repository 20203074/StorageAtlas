using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

public interface ICleanupRecommendationService
{
    /// <summary>
    /// Analyzes the scanned FileNode tree and produces rule-based cleanup recommendations,
    /// always excluding protected OS/volume paths.
    /// </summary>
    Task<CleanupRecommendationReport> AnalyzeAsync(
        FileNode targetRoot,
        DateTime? referenceTimeUtc = null,
        int maxItems = 1000,
        CancellationToken cancellationToken = default);
}
