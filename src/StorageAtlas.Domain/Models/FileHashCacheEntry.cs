namespace StorageAtlas.Domain.Models;

/// <summary>
/// Cached SHA-256 partial/full hashes invalidated whenever SizeBytes or LastWriteTimeUtcTicks changes.
/// </summary>
public sealed record FileHashCacheEntry(
    string FullPath,
    long SizeBytes,
    long LastWriteTimeUtcTicks,
    string? PartialSha256,
    string? FullSha256,
    DateTime UpdatedAtUtc);
