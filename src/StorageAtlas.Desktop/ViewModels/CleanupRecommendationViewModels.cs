using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

public static class CleanupRecommendationVisualMetadata
{
    public static string GetRuleTitle(CleanupRuleKind kind) => kind switch
    {
        CleanupRuleKind.TemporaryOrCache => "임시·캐시·로그",
        CleanupRuleKind.BrowserCacheAndLoginData => "로그인·브라우저 정보",
        CleanupRuleKind.OldInstaller => "오래된 설치 파일",
        CleanupRuleKind.LargeStaleFile => "대용량 미사용",
        CleanupRuleKind.OldLargeArchive => "오래된 대용량 압축",
        _ => "기타"
    };

    public static string GetSafetyBadgeText(CleanupSafetyLevel level) => level switch
    {
        CleanupSafetyLevel.Safe => "안전",
        CleanupSafetyLevel.Review => "확인 권장",
        _ => "주의"
    };

    public static string GetSafetyBackgroundHex(CleanupSafetyLevel level) => level switch
    {
        CleanupSafetyLevel.Safe => "#DCFCE7",
        CleanupSafetyLevel.Review => "#FEF3C7",
        _ => "#FEE2E2"
    };

    public static string GetSafetyForegroundHex(CleanupSafetyLevel level) => level switch
    {
        CleanupSafetyLevel.Safe => "#15803D",
        CleanupSafetyLevel.Review => "#B45309",
        _ => "#B91C1C"
    };
}

public sealed class CleanupRuleSummaryItemViewModel : ObservableObject
{
    private bool _isSelectedFilter;

    public CleanupRuleSummaryItemViewModel(CleanupRuleSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        RuleKind = summary.RuleKind;
        SafetyLevel = summary.SafetyLevel;
        Title = CleanupRecommendationVisualMetadata.GetRuleTitle(summary.RuleKind);
        SafetyBadgeText = CleanupRecommendationVisualMetadata.GetSafetyBadgeText(summary.SafetyLevel);
        SafetyBgHex = CleanupRecommendationVisualMetadata.GetSafetyBackgroundHex(summary.SafetyLevel);
        SafetyFgHex = CleanupRecommendationVisualMetadata.GetSafetyForegroundHex(summary.SafetyLevel);
        FileCount = summary.FileCount;
        FileCountText = $"{summary.FileCount:N0}개 항목";
        TotalBytes = summary.TotalBytes;
        SizeText = ByteSizeFormatter.Format(summary.TotalBytes);
    }

    public CleanupRuleKind RuleKind { get; }
    public CleanupSafetyLevel SafetyLevel { get; }
    public string Title { get; }
    public string SafetyBadgeText { get; }
    public string SafetyBgHex { get; }
    public string SafetyFgHex { get; }
    public long FileCount { get; }
    public string FileCountText { get; }
    public long TotalBytes { get; }
    public string SizeText { get; }

    public bool IsSelectedFilter
    {
        get => _isSelectedFilter;
        set => SetProperty(ref _isSelectedFilter, value);
    }
}

public sealed class CleanupRecommendationItemViewModel : ObservableObject
{
    private readonly Action? _onSelectionChanged;
    private bool _isSelectedForDeletion;

    public CleanupRecommendationItemViewModel(
        CleanupRecommendation recommendation,
        Action? onSelectionChanged = null)
    {
        ArgumentNullException.ThrowIfNull(recommendation);
        _onSelectionChanged = onSelectionChanged;

        Name = recommendation.File.Name;
        FullPath = recommendation.File.FullPath;
        RelativeFolder = recommendation.RelativeFolder;
        SizeBytes = recommendation.File.SizeBytes;
        SizeText = ByteSizeFormatter.Format(recommendation.File.SizeBytes);
        LastModifiedDisplay = recommendation.File.LastModifiedUtc == DateTime.MinValue
            ? "-"
            : recommendation.File.LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        InactiveDays = recommendation.InactiveDays;
        RuleKind = recommendation.RuleKind;
        RuleDisplayName = CleanupRecommendationVisualMetadata.GetRuleTitle(recommendation.RuleKind);
        SafetyLevel = recommendation.SafetyLevel;
        SafetyBadgeText = CleanupRecommendationVisualMetadata.GetSafetyBadgeText(recommendation.SafetyLevel);
        SafetyBgHex = CleanupRecommendationVisualMetadata.GetSafetyBackgroundHex(recommendation.SafetyLevel);
        SafetyFgHex = CleanupRecommendationVisualMetadata.GetSafetyForegroundHex(recommendation.SafetyLevel);
        Reason = recommendation.Reason;
        IsProtected = recommendation.File.IsProtected;
    }

    public string Name { get; }
    public string FullPath { get; }
    public string RelativeFolder { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
    public string LastModifiedDisplay { get; }
    public int InactiveDays { get; }
    public CleanupRuleKind RuleKind { get; }
    public string RuleDisplayName { get; }
    public CleanupSafetyLevel SafetyLevel { get; }
    public string SafetyBadgeText { get; }
    public string SafetyBgHex { get; }
    public string SafetyFgHex { get; }
    public string Reason { get; }
    public bool IsProtected { get; }

    public bool IsSelectedForDeletion
    {
        get => _isSelectedForDeletion;
        set
        {
            if (SetProperty(ref _isSelectedForDeletion, value))
            {
                _onSelectionChanged?.Invoke();
            }
        }
    }
}
