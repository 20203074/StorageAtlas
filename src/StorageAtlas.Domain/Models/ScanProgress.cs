namespace StorageAtlas.Domain.Models;

public sealed record ScanProgress(
    long ScannedFilesCount,
    long ScannedDirectoriesCount,
    long ScannedBytes,
    string CurrentPath,
    int SkippedErrorCount,
    int SkippedReparsePointCount,
    TimeSpan Elapsed);
