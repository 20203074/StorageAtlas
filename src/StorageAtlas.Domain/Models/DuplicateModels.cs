namespace StorageAtlas.Domain.Models;

public enum DuplicateDetectionStage
{
    SizeGrouping = 0,
    PartialHashing = 1,
    FullHashing = 2,
    Completed = 3
}

public readonly record struct PartialHashResult(string HashHex, bool CoversEntireFile);

public sealed class DuplicateGroup
{
    public DuplicateGroup(string sha256Hash, long fileSizeBytes, IReadOnlyList<FileNode> files)
    {
        Sha256Hash = sha256Hash;
        FileSizeBytes = fileSizeBytes;
        Files = files;
    }

    public string Sha256Hash { get; }
    public long FileSizeBytes { get; }
    public IReadOnlyList<FileNode> Files { get; }
    public int FileCount => Files.Count;

    /// <summary>
    /// Reclaimable duplicate overhead: (FileCount - 1) * FileSizeBytes.
    /// </summary>
    public long WastedBytes => Files.Count > 1 ? (Files.Count - 1L) * FileSizeBytes : 0L;
}

public sealed record DuplicateAnalysisProgress(
    DuplicateDetectionStage Stage,
    long ProcessedCount,
    long TotalCount,
    string CurrentPath,
    int DuplicateGroupsFound,
    long TotalWastedBytes,
    int SkippedErrorCount,
    long CacheHitCount = 0,
    long ExcludedProtectedFileCount = 0)
{
    public double Percentage =>
        TotalCount > 0
            ? Math.Clamp((double)ProcessedCount / TotalCount * 100.0, 0.0, 100.0)
            : 0.0;
}

public sealed class DuplicateAnalysisResult
{
    public DuplicateAnalysisResult(
        IReadOnlyList<DuplicateGroup> groups,
        long evaluatedFileCount,
        long stage1CandidateCount,
        long stage2CandidateCount,
        long stage3HashedFileCount,
        int skippedErrorCount,
        IReadOnlyList<ScanWarning> warnings,
        TimeSpan duration,
        long cacheHitCount = 0,
        long excludedProtectedFileCount = 0)
    {
        Groups = groups;
        EvaluatedFileCount = evaluatedFileCount;
        Stage1CandidateCount = stage1CandidateCount;
        Stage2CandidateCount = stage2CandidateCount;
        Stage3HashedFileCount = stage3HashedFileCount;
        SkippedErrorCount = skippedErrorCount;
        Warnings = warnings;
        Duration = duration;
        CacheHitCount = cacheHitCount;
        ExcludedProtectedFileCount = excludedProtectedFileCount;

        long totalWasted = 0;
        long totalFiles = 0;
        for (int i = 0; i < groups.Count; i++)
        {
            totalWasted += groups[i].WastedBytes;
            totalFiles += groups[i].FileCount;
        }

        TotalWastedBytes = totalWasted;
        TotalDuplicateFiles = totalFiles;
    }

    public IReadOnlyList<DuplicateGroup> Groups { get; }
    public long TotalWastedBytes { get; }
    public long TotalDuplicateFiles { get; }
    public long EvaluatedFileCount { get; }
    public long Stage1CandidateCount { get; }
    public long Stage2CandidateCount { get; }
    public long Stage3HashedFileCount { get; }
    public int SkippedErrorCount { get; }
    public IReadOnlyList<ScanWarning> Warnings { get; }
    public TimeSpan Duration { get; }
    public long CacheHitCount { get; }
    public long ExcludedProtectedFileCount { get; }
}
