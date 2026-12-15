using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

public static class FileCategoryVisualMetadata
{
    public static string GetDisplayName(FileCategory category) => category switch
    {
        FileCategory.Video => "영상",
        FileCategory.Image => "이미지",
        FileCategory.Audio => "오디오",
        FileCategory.Archive => "압축/디스크",
        FileCategory.Document => "문서",
        FileCategory.Executable => "실행/바이너리",
        FileCategory.Code => "소스 코드",
        _ => "기타"
    };

    public static string GetColorHex(FileCategory category) => category switch
    {
        FileCategory.Video => "#2563EB",
        FileCategory.Image => "#10B981",
        FileCategory.Audio => "#8B5CF6",
        FileCategory.Archive => "#F59E0B",
        FileCategory.Document => "#0EA5E9",
        FileCategory.Executable => "#EF4444",
        FileCategory.Code => "#EC4899",
        _ => "#64748B"
    };
}

public sealed class CategoryStatItemViewModel : ObservableObject
{
    private bool _isSelectedFilter;

    public CategoryStatItemViewModel(CategoryStatEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        Category = entry.Category;
        DisplayName = FileCategoryVisualMetadata.GetDisplayName(entry.Category);
        ColorHex = FileCategoryVisualMetadata.GetColorHex(entry.Category);
        FileCount = entry.FileCount;
        FileCountText = $"{entry.FileCount:N0}개 파일";
        TotalBytes = entry.TotalBytes;
        SizeText = ByteSizeFormatter.Format(entry.TotalBytes);
        Percentage = entry.Percentage;
        PercentageText = $"{entry.Percentage:0.0}%";
        ToolTipText = $"{DisplayName}: {SizeText} ({PercentageText} · {FileCountText}) — 클릭하여 확장자 필터";
    }

    public FileCategory Category { get; }
    public string DisplayName { get; }
    public string ColorHex { get; }
    public long FileCount { get; }
    public string FileCountText { get; }
    public long TotalBytes { get; }
    public string SizeText { get; }
    public double Percentage { get; }
    public string PercentageText { get; }
    public string ToolTipText { get; }

    public bool IsSelectedFilter
    {
        get => _isSelectedFilter;
        set => SetProperty(ref _isSelectedFilter, value);
    }
}

public sealed class ExtensionStatItemViewModel
{
    public ExtensionStatItemViewModel(ExtensionStatEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        Extension = entry.Extension;
        Category = entry.Category;
        CategoryDisplayName = FileCategoryVisualMetadata.GetDisplayName(entry.Category);
        CategoryColorHex = FileCategoryVisualMetadata.GetColorHex(entry.Category);
        FileCount = entry.FileCount;
        TotalBytes = entry.TotalBytes;
        SizeText = ByteSizeFormatter.Format(entry.TotalBytes);
        Percentage = entry.Percentage;
        PercentageText = $"{entry.Percentage:0.0}%";
    }

    public string Extension { get; }
    public FileCategory Category { get; }
    public string CategoryDisplayName { get; }
    public string CategoryColorHex { get; }
    public long FileCount { get; }
    public long TotalBytes { get; }
    public string SizeText { get; }
    public double Percentage { get; }
    public string PercentageText { get; }
}

public sealed class FilteredFileItemViewModel : ObservableObject
{
    private readonly Action? _onSelectionChanged;
    private bool _isSelectedForDeletion;

    public FilteredFileItemViewModel(FilteredFileEntry entry, Action? onSelectionChanged = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _onSelectionChanged = onSelectionChanged;

        Name = entry.File.Name;
        FullPath = entry.File.FullPath;
        RelativeFolder = entry.RelativeFolder;
        Extension = entry.NormalizedExtension;
        Category = entry.Category;
        CategoryDisplayName = FileCategoryVisualMetadata.GetDisplayName(entry.Category);
        CategoryColorHex = FileCategoryVisualMetadata.GetColorHex(entry.Category);
        SizeBytes = entry.File.SizeBytes;
        SizeText = ByteSizeFormatter.Format(entry.File.SizeBytes);
        LastModifiedDisplay = entry.File.LastModifiedUtc == DateTime.MinValue
            ? "-"
            : entry.File.LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        IsProtected = entry.File.IsProtected;
    }

    public string Name { get; }
    public string FullPath { get; }
    public string RelativeFolder { get; }
    public string Extension { get; }
    public FileCategory Category { get; }
    public string CategoryDisplayName { get; }
    public string CategoryColorHex { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
    public string LastModifiedDisplay { get; }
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
