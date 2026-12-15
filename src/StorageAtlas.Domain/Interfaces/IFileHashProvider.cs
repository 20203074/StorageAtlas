using StorageAtlas.Domain.Models;

namespace StorageAtlas.Domain.Interfaces;

public interface IFileHashProvider
{
    /// <summary>
    /// Computes a fast partial SHA-256 hash over the first and last <paramref name="sampleSizeBytes"/>
    /// (or the entire file if the file length is less than or equal to 2 * sampleSizeBytes).
    /// </summary>
    Task<PartialHashResult> ComputePartialSha256Async(
        string filePath,
        int sampleSizeBytes = 4096,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Computes the full SHA-256 hash of the file asynchronously in read-only mode.
    /// </summary>
    Task<string> ComputeFullSha256Async(
        string filePath,
        CancellationToken cancellationToken = default);
}
