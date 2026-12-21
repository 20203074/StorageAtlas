namespace StorageAtlas.Domain.Models;

public enum CleanupSafetyLevel
{
    Safe = 0,
    Review = 1,
    Caution = 2
}

public enum CleanupRuleKind
{
    TemporaryOrCache = 0,
    OldInstaller = 1,
    LargeStaleFile = 2,
    OldLargeArchive = 3,
    BrowserCacheAndLoginData = 4
}

public sealed record CleanupRecommendation(
    FileNode File,
    CleanupRuleKind RuleKind,
    CleanupSafetyLevel SafetyLevel,
    string Reason,
    string RelativeFolder,
    int InactiveDays);

public sealed record CleanupRuleSummary(
    CleanupRuleKind RuleKind,
    CleanupSafetyLevel SafetyLevel,
    long FileCount,
    long TotalBytes);

public sealed class CleanupRecommendationReport
{
    public CleanupRecommendationReport(
        string targetPath,
        IReadOnlyList<CleanupRecommendation> items,
        IReadOnlyList<CleanupRuleSummary> ruleSummaries,
        long totalRecommendedFiles,
        long totalReclaimableBytes,
        long excludedProtectedFilesCount)
    {
        TargetPath = targetPath;
        Items = items ?? Array.Empty<CleanupRecommendation>();
        RuleSummaries = ruleSummaries ?? Array.Empty<CleanupRuleSummary>();
        TotalRecommendedFiles = totalRecommendedFiles;
        TotalReclaimableBytes = totalReclaimableBytes;
        ExcludedProtectedFilesCount = excludedProtectedFilesCount;
    }

    public string TargetPath { get; }
    public IReadOnlyList<CleanupRecommendation> Items { get; }
    public IReadOnlyList<CleanupRuleSummary> RuleSummaries { get; }
    public long TotalRecommendedFiles { get; }
    public long TotalReclaimableBytes { get; }
    public long ExcludedProtectedFilesCount { get; }
}
