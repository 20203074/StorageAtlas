namespace StorageAtlas.Domain.Models;

public enum StaleFileDateBasis
{
    LastWriteTimeUtc = 0,
    LastAccessTimeUtc = 1
}

public sealed record StaleFileCriteria(
    int MinimumAgeDays = 90,
    long MinimumSizeBytes = 10L * 1024 * 1024,
    StaleFileDateBasis DateBasis = StaleFileDateBasis.LastWriteTimeUtc,
    bool IncludeSubdirectories = true,
    int MaxResults = 500,
    DateTime? ReferenceTimeUtc = null);
