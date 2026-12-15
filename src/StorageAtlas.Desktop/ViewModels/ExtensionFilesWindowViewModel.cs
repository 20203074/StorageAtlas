using System.Collections.ObjectModel;
using StorageAtlas.Application.Models;
using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

/// <summary>
/// Standalone non-modal window ViewModel for inspecting, searching, opening in Explorer,
/// and safely moving category/extension-filtered files to the Windows Recycle Bin.
/// </summary>
public sealed class ExtensionFilesWindowViewModel : ObservableObject
{
    private readonly Func<FileNode?> _targetRootProvider;
    private readonly IStorageAnalysisService _analysisService;
    private readonly Func<bool> _isOfflineSnapshotProvider;
    private readonly Func<IReadOnlyList<DeleteTarget>, Task<IReadOnlyList<string>>> _deleteTargetsAsync;
    private readonly Action<string, bool> _openInExplorer;

    private readonly List<FilteredFileItemViewModel> _loadedFiles = [];
    private CancellationTokenSource? _loadCts;

    private int _selectedLimit = 500;
    private string _searchText = string.Empty;
    private bool _isLoading;
    private bool _isDeleting;
    private bool _isBulkUpdatingSelection;
    private FilteredFileItemViewModel? _selectedFile;
    private string _filterSummaryText = "불러오는 중...";
    private string _statusMessage = string.Empty;

    public ExtensionFilesWindowViewModel(
        Func<FileNode?> targetRootProvider,
        FileCategory? categoryFilter,
        string? extensionFilter,
        bool includeSubdirectories,
        IStorageAnalysisService analysisService,
        Func<bool> isOfflineSnapshotProvider,
        Func<IReadOnlyList<DeleteTarget>, Task<IReadOnlyList<string>>> deleteTargetsAsync,
        Action<string, bool> openInExplorer)
    {
        _targetRootProvider = targetRootProvider ?? throw new ArgumentNullException(nameof(targetRootProvider));
        _analysisService = analysisService ?? throw new ArgumentNullException(nameof(analysisService));
        _isOfflineSnapshotProvider = isOfflineSnapshotProvider ?? throw new ArgumentNullException(nameof(isOfflineSnapshotProvider));
        _deleteTargetsAsync = deleteTargetsAsync ?? throw new ArgumentNullException(nameof(deleteTargetsAsync));
        _openInExplorer = openInExplorer ?? throw new ArgumentNullException(nameof(openInExplorer));

        CategoryFilter = categoryFilter;
        ExtensionFilter = extensionFilter;
        IncludeSubdirectories = includeSubdirectories;

        FilterTitle = !string.IsNullOrWhiteSpace(extensionFilter)
            ? $"확장자: {extensionFilter}"
            : categoryFilter.HasValue
                ? $"카테고리: {FileCategoryVisualMetadata.GetDisplayName(categoryFilter.Value)}"
                : "전체 파일";

        WindowTitle = $"StorageAtlas — {FilterTitle} 파일 목록";

        LimitOptions = [200, 500, 1000];
        DisplayedFiles = [];

        ReloadCommand = new AsyncRelayCommand(LoadAsync, () => !IsLoading && !IsDeleting);
        SelectAllCommand = new RelayCommand(SelectAllDisplayedFiles, () => DisplayedFiles.Count > 0 && !IsDeleting);
        ClearSelectionCommand = new RelayCommand(ClearSelection, () => SelectedFilesCount > 0 && !IsDeleting);
        DeleteSelectedFilesCommand = new AsyncRelayCommand(DeleteSelectedFilesAsync, CanDeleteSelectedFiles);
        OpenSelectedInExplorerCommand = new RelayCommand<FilteredFileItemViewModel?>(
            OpenItemInExplorer,
            item => !IsOfflineSnapshot && (item ?? SelectedFile) is not null);
    }

    public FileCategory? CategoryFilter { get; }
    public string? ExtensionFilter { get; }
    public bool IncludeSubdirectories { get; }
    public string FilterTitle { get; }
    public string WindowTitle { get; }
    public bool IsOfflineSnapshot => _isOfflineSnapshotProvider();

    public IReadOnlyList<int> LimitOptions { get; }
    public ObservableCollection<FilteredFileItemViewModel> DisplayedFiles { get; }

    public AsyncRelayCommand ReloadCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public AsyncRelayCommand DeleteSelectedFilesCommand { get; }
    public RelayCommand<FilteredFileItemViewModel?> OpenSelectedInExplorerCommand { get; }

    public int SelectedLimit
    {
        get => _selectedLimit;
        set
        {
            if (SetProperty(ref _selectedLimit, value))
            {
                _ = LoadAsync();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplySearchFilter();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public bool IsDeleting
    {
        get => _isDeleting;
        private set
        {
            if (SetProperty(ref _isDeleting, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public FilteredFileItemViewModel? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (SetProperty(ref _selectedFile, value))
            {
                OpenSelectedInExplorerCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string FilterSummaryText
    {
        get => _filterSummaryText;
        private set => SetProperty(ref _filterSummaryText, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool HasDisplayedFiles => DisplayedFiles.Count > 0;
    public int SelectedFilesCount => DisplayedFiles.Count(static f => f.IsSelectedForDeletion);
    public long SelectedFilesTotalBytes =>
        DisplayedFiles.Where(static f => f.IsSelectedForDeletion).Sum(static f => f.SizeBytes);

    public string SelectedFilesSummary =>
        $"선택: {SelectedFilesCount:N0}개 ({ByteSizeFormatter.Format(SelectedFilesTotalBytes)})";

    public bool AreAllDisplayedFilesSelected
    {
        get => DisplayedFiles.Count > 0 && SelectedFilesCount == DisplayedFiles.Count;
        set
        {
            if (IsDeleting || AreAllDisplayedFilesSelected == value)
            {
                return;
            }

            if (value)
            {
                SelectAllDisplayedFiles();
            }
            else
            {
                ClearSelection();
            }
        }
    }

    public string OfflineNoticeText =>
        IsOfflineSnapshot ? "오프라인 스냅샷 보기 중 — 삭제 및 탐색기 열기가 비활성화됩니다." : string.Empty;

    public async Task LoadAsync()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        CancellationToken ct = _loadCts.Token;

        FileNode? targetRoot = _targetRootProvider();
        if (targetRoot is null)
        {
            _loadedFiles.Clear();
            DisplayedFiles.Clear();
            FilterSummaryText = $"{FilterTitle} — 스캔 대상 폴더가 없습니다.";
            NotifySelectionChanged();
            return;
        }

        IsLoading = true;
        FilterSummaryText = $"{FilterTitle} — 용량 상위 {SelectedLimit:N0}개 불러오는 중...";

        try
        {
            FilteredFilesResult result = await _analysisService.GetFilesByFilterAsync(
                targetRoot: targetRoot,
                category: string.IsNullOrWhiteSpace(ExtensionFilter) ? CategoryFilter : null,
                extension: ExtensionFilter,
                includeSubdirectories: IncludeSubdirectories,
                maxCount: SelectedLimit,
                cancellationToken: ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            _loadedFiles.Clear();
            for (int i = 0; i < result.Files.Count; i++)
            {
                _loadedFiles.Add(new FilteredFileItemViewModel(result.Files[i], NotifySelectionChanged));
            }

            ApplySearchFilter();

            FilterSummaryText = result.TotalMatchingCount == 0
                ? $"{FilterTitle} — 일치하는 파일 없음"
                : $"{FilterTitle} — 전체 {result.TotalMatchingCount:N0}개 중 용량 상위 {result.Files.Count:N0}개 표시 (총 {ByteSizeFormatter.Format(result.TotalMatchingBytes)})";
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer reload
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsOfflineSnapshot));
            OnPropertyChanged(nameof(OfflineNoticeText));
            RaiseCommandStates();
        }
    }

    public async Task DeleteSelectedFilesAsync()
    {
        if (IsOfflineSnapshot)
        {
            StatusMessage = "오프라인 스냅샷에서는 삭제할 수 없습니다.";
            return;
        }

        List<DeleteTarget> targets = DisplayedFiles
            .Where(static f => f.IsSelectedForDeletion)
            .Select(static f => new DeleteTarget(f.FullPath, f.SizeBytes))
            .ToList();

        if (targets.Count == 0)
        {
            return;
        }

        IsDeleting = true;
        try
        {
            IReadOnlyList<string> deletedPaths = await _deleteTargetsAsync(targets);
            if (deletedPaths.Count > 0)
            {
                var deletedSet = new HashSet<string>(deletedPaths, StringComparer.OrdinalIgnoreCase);
                _loadedFiles.RemoveAll(f => deletedSet.Contains(f.FullPath));
                ApplySearchFilter();
                StatusMessage = $"{deletedPaths.Count:N0}개 항목을 Windows 휴지통으로 이동했습니다. 메인 창 통계에도 즉시 반영되었습니다.";
                await LoadAsync();
            }
        }
        finally
        {
            IsDeleting = false;
        }
    }

    public void CancelPendingLoads()
    {
        _loadCts?.Cancel();
    }

    private void OpenItemInExplorer(FilteredFileItemViewModel? item)
    {
        FilteredFileItemViewModel? target = item ?? SelectedFile;
        if (target is null)
        {
            return;
        }

        if (IsOfflineSnapshot)
        {
            StatusMessage = "오프라인 스냅샷이라 탐색기에서 열 수 없습니다.";
            return;
        }

        _openInExplorer(target.FullPath, false);
    }

    /// <summary>
    /// Selects ONLY the currently visible items in <see cref="DisplayedFiles"/>
    /// so items hidden by <see cref="SearchText"/> are never accidentally selected.
    /// </summary>
    private void SelectAllDisplayedFiles()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < DisplayedFiles.Count; i++)
            {
                DisplayedFiles[i].IsSelectedForDeletion = true;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifySelectionChanged();
    }

    private void ClearSelection()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < DisplayedFiles.Count; i++)
            {
                DisplayedFiles[i].IsSelectedForDeletion = false;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifySelectionChanged();
    }

    private void ApplySearchFilter()
    {
        string query = SearchText?.Trim() ?? string.Empty;
        bool hasQuery = query.Length > 0;

        DisplayedFiles.Clear();
        for (int i = 0; i < _loadedFiles.Count; i++)
        {
            FilteredFileItemViewModel item = _loadedFiles[i];
            if (!hasQuery ||
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.FullPath.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                DisplayedFiles.Add(item);
            }
        }

        NotifySelectionChanged();
    }

    private bool CanDeleteSelectedFiles() =>
        !IsOfflineSnapshot && !IsLoading && !IsDeleting && SelectedFilesCount > 0;

    private void NotifySelectionChanged()
    {
        if (_isBulkUpdatingSelection)
        {
            return;
        }

        OnPropertyChanged(nameof(HasDisplayedFiles));
        OnPropertyChanged(nameof(SelectedFilesCount));
        OnPropertyChanged(nameof(SelectedFilesTotalBytes));
        OnPropertyChanged(nameof(SelectedFilesSummary));
        OnPropertyChanged(nameof(AreAllDisplayedFilesSelected));
        DeleteSelectedFilesCommand.RaiseCanExecuteChanged();
        SelectAllCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
    }

    private void RaiseCommandStates()
    {
        ReloadCommand.RaiseCanExecuteChanged();
        DeleteSelectedFilesCommand.RaiseCanExecuteChanged();
        SelectAllCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
        OpenSelectedInExplorerCommand.RaiseCanExecuteChanged();
    }
}
