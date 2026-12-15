using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Models;

public sealed record FilteredFileEntry(
    FileNode File,
    string NormalizedExtension,
    FileCategory Category,
    string RelativeFolder);

public sealed record FilteredFilesResult(
    IReadOnlyList<FilteredFileEntry> Files,
    long TotalMatchingCount,
    long TotalMatchingBytes,
    FileCategory? CategoryFilter,
    string? ExtensionFilter,
    int MaxCount);
