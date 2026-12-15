using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

public interface IDuplicateDetectionService
{
    /// <summary>
    /// Detects duplicate files using a 3-stage progressive filter (with protected paths excluded by default):
    /// (1) Size grouping (excluding 0-byte files),
    /// (2) Partial SHA-256 (first 4KB + last 4KB),
    /// (3) Full SHA-256 for partial-hash collisions.
    /// </summary>
    Task<DuplicateAnalysisResult> FindDuplicatesAsync(
        FileNode rootNode,
        IProgress<DuplicateAnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Detects duplicate files with explicit control over whether protected system paths are excluded.
    /// </summary>
    Task<DuplicateAnalysisResult> FindDuplicatesAsync(
        FileNode rootNode,
        bool excludeProtectedPaths,
        IProgress<DuplicateAnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        FindDuplicatesAsync(rootNode, progress, cancellationToken);
}
