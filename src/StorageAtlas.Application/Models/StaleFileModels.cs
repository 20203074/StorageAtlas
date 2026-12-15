using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Models;

public sealed record StaleFileEntry(
    FileNode File,
    string RelativeFolder,
    DateTime ReferenceTimestampUtc,
    int InactiveDays);

public sealed record StaleFilesResult(
    IReadOnlyList<StaleFileEntry> Files,
    long TotalMatchingCount,
    long TotalMatchingBytes,
    StaleFileCriteria Criteria);
