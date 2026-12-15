using System.Collections.ObjectModel;
using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

/// <summary>
/// Lazy-loading TreeView node wrapper representing a scanned directory sorted by cumulative size.
/// </summary>
public sealed class FolderTreeItemViewModel : ObservableObject
{
    private static readonly FolderTreeItemViewModel LoadingPlaceholder = new();

    private readonly IStorageAnalysisService? _analysisService;
    private bool _childrenLoaded;
    private bool _isExpanded;
    private bool _isSelected;

    private FolderTreeItemViewModel()
    {
        Node = null!;
        Name = "불러오는 중...";
        FullPath = string.Empty;
        SizeText = string.Empty;
        FileCountText = string.Empty;
        PercentageText = string.Empty;
        Children = [];
        _childrenLoaded = true;
    }

    public FolderTreeItemViewModel(
        FileNode node,
        long parentSizeBytes,
        IStorageAnalysisService analysisService)
    {
        Node = node ?? throw new ArgumentNullException(nameof(node));
        _analysisService = analysisService ?? throw new ArgumentNullException(nameof(analysisService));

        Name = node.Name;
        FullPath = node.FullPath;
        SizeBytes = node.SizeBytes;
        SizeText = ByteSizeFormatter.Format(node.SizeBytes);
        FileCount = node.FileCount;
        FileCountText = $"{node.FileCount:N0}개 파일";
        DirectoryCount = node.DirectoryCount;
        IsProtected = node.IsProtected;
        PercentageOfParent = parentSizeBytes > 0
            ? Math.Clamp((double)node.SizeBytes / parentSizeBytes * 100.0, 0.0, 100.0)
            : 100.0;
        PercentageText = $"{PercentageOfParent:0.0}%";

        Children = [];
        if (node.HasChildDirectories)
        {
            Children.Add(LoadingPlaceholder);
        }
        else
        {
            _childrenLoaded = true;
        }
    }

    public FileNode Node { get; }
    public string Name { get; }
    public string FullPath { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
    public long FileCount { get; }
    public string FileCountText { get; }
    public long DirectoryCount { get; }
    public bool IsProtected { get; }
    public double PercentageOfParent { get; }
    public string PercentageText { get; }
    public ObservableCollection<FolderTreeItemViewModel> Children { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value) && value)
            {
                EnsureChildrenLoaded();
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public void EnsureChildrenLoaded()
    {
        if (_childrenLoaded || _analysisService is null)
        {
            return;
        }

        _childrenLoaded = true;
        Children.Clear();

        IReadOnlyList<FileNode> childDirs = _analysisService.GetSortedChildDirectories(Node);
        for (int i = 0; i < childDirs.Count; i++)
        {
            Children.Add(new FolderTreeItemViewModel(childDirs[i], Node.SizeBytes, _analysisService));
        }
    }
}
