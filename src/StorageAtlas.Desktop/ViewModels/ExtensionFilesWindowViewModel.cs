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
    private readonly Func<IReadOnlyList<DeleteTarget>, string?, Task<IReadOnlyList<string>>>? _deleteTargetsWithWarningAsync;
    private readonly Action<string, bool> _openInExplorer;

    private readonly List<FilteredFileItemViewModel> _loadedFiles = [];
    private readonly List<FilteredFileItemViewModel> _filteredFiles = [];
    private CancellationTokenSource? _loadCts;

    private int _selectedLimit = 500;
    private int _pageSize = 100;
    private int _currentPage = 1;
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
        Action<string, bool> openInExplorer,
        Func<IReadOnlyList<DeleteTarget>, string?, Task<IReadOnlyList<string>>>? deleteTargetsWithWarningAsync = null)
    {
        _targetRootProvider = targetRootProvider ?? throw new ArgumentNullException(nameof(targetRootProvider));
        _analysisService = analysisService ?? throw new ArgumentNullException(nameof(analysisService));
        _isOfflineSnapshotProvider = isOfflineSnapshotProvider ?? throw new ArgumentNullException(nameof(isOfflineSnapshotProvider));
        _deleteTargetsAsync = deleteTargetsAsync ?? throw new ArgumentNullException(nameof(deleteTargetsAsync));
        _deleteTargetsWithWarningAsync = deleteTargetsWithWarningAsync;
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

        LimitOptions = [200, 500, 1000, 5000];
        PageSizeOptions = [50, 100, 200, 500];
        DisplayedFiles = [];

        ReloadCommand = new AsyncRelayCommand(LoadAsync, () => !IsLoading && !IsDeleting);
        SelectCurrentPageCommand = new RelayCommand(SelectCurrentPageFiles, () => DisplayedFiles.Count > 0 && !IsDeleting);
        SelectAllCommand = new RelayCommand(SelectAllFilteredFiles, () => _filteredFiles.Count > 0 && !IsDeleting);
        ClearSelectionCommand = new RelayCommand(ClearSelection, () => SelectedFilesCount > 0 && !IsDeleting);
        PreviousPageCommand = new RelayCommand(GoToPreviousPage, () => CurrentPage > 1 && !IsDeleting);
        NextPageCommand = new RelayCommand(GoToNextPage, () => CurrentPage < TotalPages && !IsDeleting);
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
    public IReadOnlyList<int> PageSizeOptions { get; }
    public ObservableCollection<FilteredFileItemViewModel> DisplayedFiles { get; }

    public AsyncRelayCommand ReloadCommand { get; }
    public RelayCommand SelectCurrentPageCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public RelayCommand PreviousPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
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

    public int PageSize
    {
        get => _pageSize;
        set
        {
            int normalized = Math.Max(1, value);
            if (SetProperty(ref _pageSize, normalized))
            {
                _currentPage = 1;
                RefreshDisplayedPage();
            }
        }
    }

    public int CurrentPage
    {
        get => _currentPage;
        set
        {
            int clamped = Math.Clamp(value, 1, TotalPages);
            if (SetProperty(ref _currentPage, clamped))
            {
                RefreshDisplayedPage();
            }
        }
    }

    public int FilteredFilesCount => _filteredFiles.Count;

    public int TotalPages =>
        Math.Max(1, (int)Math.Ceiling((double)_filteredFiles.Count / Math.Max(1, _pageSize)));

    public string PageSummaryText
    {
        get
        {
            if (_filteredFiles.Count == 0)
            {
                return "1 / 1 페이지 (0개)";
            }

            int start = ((CurrentPage - 1) * _pageSize) + 1;
            int end = Math.Min(CurrentPage * _pageSize, _filteredFiles.Count);
            return $"{CurrentPage:N0} / {TotalPages:N0} 페이지 ({start:N0}~{end:N0} / 총 {_filteredFiles.Count:N0}개)";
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
    public int SelectedFilesCount => _filteredFiles.Count(static f => f.IsSelectedForDeletion);
    public int CurrentPageSelectedFilesCount => DisplayedFiles.Count(static f => f.IsSelectedForDeletion);
    public long SelectedFilesTotalBytes =>
        _filteredFiles.Where(static f => f.IsSelectedForDeletion).Sum(static f => f.SizeBytes);

    public string SelectedFilesSummary
    {
        get
        {
            int selectedCount = SelectedFilesCount;
            string baseText = $"선택: {selectedCount:N0}개 ({ByteSizeFormatter.Format(SelectedFilesTotalBytes)})";
            if (selectedCount == 0 || TotalPages <= 1)
            {
                return baseText;
            }

            if (selectedCount == _filteredFiles.Count)
            {
                return $"{baseText} · 전체 {TotalPages:N0}페이지";
            }

            int currentPageSelected = CurrentPageSelectedFilesCount;
            return selectedCount != currentPageSelected
                ? $"{baseText} · 현재 페이지 {currentPageSelected:N0}개"
                : baseText;
        }
    }

    public bool AreAllDisplayedFilesSelected
    {
        get => DisplayedFiles.Count > 0 && CurrentPageSelectedFilesCount == DisplayedFiles.Count;
        set
        {
            if (IsDeleting || AreAllDisplayedFilesSelected == value)
            {
                return;
            }

            ToggleCurrentPageSelection(value);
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
            _filteredFiles.Clear();
            DisplayedFiles.Clear();
            _currentPage = 1;
            FilterSummaryText = $"{FilterTitle} — 스캔 대상 폴더가 없습니다.";
            NotifyPaginationChanged();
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

            ApplySearchFilter(resetPage: false);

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

        List<DeleteTarget> targets = _filteredFiles
            .Where(static f => f.IsSelectedForDeletion)
            .Select(static f => new DeleteTarget(f.FullPath, f.SizeBytes))
            .ToList();

        if (targets.Count == 0)
        {
            return;
        }

        int offPageSelectedCount = targets.Count - CurrentPageSelectedFilesCount;
        string? extraWarning = offPageSelectedCount > 0
            ? $"안내: 현재 화면(1페이지) 외 다른 페이지에서 선택된 항목 {offPageSelectedCount:N0}개가 함께 포함되어 총 {targets.Count:N0}개 항목을 한 번에 휴지통으로 이동합니다."
            : null;

        IsDeleting = true;
        try
        {
            IReadOnlyList<string> deletedPaths = _deleteTargetsWithWarningAsync is not null
                ? await _deleteTargetsWithWarningAsync(targets, extraWarning)
                : await _deleteTargetsAsync(targets);
            if (deletedPaths.Count > 0)
            {
                var deletedSet = new HashSet<string>(deletedPaths, StringComparer.OrdinalIgnoreCase);
                _loadedFiles.RemoveAll(f => deletedSet.Contains(f.FullPath));
                ApplySearchFilter(resetPage: false);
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
    /// Selects ONLY the items on the current page (clearing off-page selections in the active filter)
    /// for safe page-by-page cleanup.
    /// </summary>
    private void SelectCurrentPageFiles()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _filteredFiles.Count; i++)
            {
                _filteredFiles[i].IsSelectedForDeletion = false;
            }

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

    private void ToggleCurrentPageSelection(bool isSelected)
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < DisplayedFiles.Count; i++)
            {
                DisplayedFiles[i].IsSelectedForDeletion = isSelected;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifySelectionChanged();
    }

    /// <summary>
    /// Selects ALL items across all pages in <see cref="_filteredFiles"/>
    /// (never selecting items hidden by <see cref="SearchText"/>).
    /// </summary>
    private void SelectAllFilteredFiles()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _filteredFiles.Count; i++)
            {
                _filteredFiles[i].IsSelectedForDeletion = true;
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
            for (int i = 0; i < _filteredFiles.Count; i++)
            {
                _filteredFiles[i].IsSelectedForDeletion = false;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifySelectionChanged();
    }

    private void GoToPreviousPage()
    {
        if (CurrentPage > 1)
        {
            CurrentPage--;
        }
    }

    private void GoToNextPage()
    {
        if (CurrentPage < TotalPages)
        {
            CurrentPage++;
        }
    }

    private void ApplySearchFilter(bool resetPage = true)
    {
        string query = SearchText?.Trim() ?? string.Empty;
        bool hasQuery = query.Length > 0;

        _filteredFiles.Clear();
        for (int i = 0; i < _loadedFiles.Count; i++)
        {
            FilteredFileItemViewModel item = _loadedFiles[i];
            if (!hasQuery ||
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.FullPath.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                _filteredFiles.Add(item);
            }
        }

        if (resetPage)
        {
            _currentPage = 1;
        }

        RefreshDisplayedPage();
    }

    private void RefreshDisplayedPage()
    {
        int totalPages = TotalPages;
        if (_currentPage > totalPages)
        {
            _currentPage = totalPages;
        }
        else if (_currentPage < 1)
        {
            _currentPage = 1;
        }

        DisplayedFiles.Clear();
        int skip = (_currentPage - 1) * _pageSize;
        int end = Math.Min(skip + _pageSize, _filteredFiles.Count);
        for (int i = skip; i < end; i++)
        {
            DisplayedFiles.Add(_filteredFiles[i]);
        }

        NotifyPaginationChanged();
        NotifySelectionChanged();
    }

    private void NotifyPaginationChanged()
    {
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(FilteredFilesCount));
        OnPropertyChanged(nameof(PageSummaryText));
        PreviousPageCommand.RaiseCanExecuteChanged();
        NextPageCommand.RaiseCanExecuteChanged();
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
        OnPropertyChanged(nameof(CurrentPageSelectedFilesCount));
        OnPropertyChanged(nameof(SelectedFilesTotalBytes));
        OnPropertyChanged(nameof(SelectedFilesSummary));
        OnPropertyChanged(nameof(AreAllDisplayedFilesSelected));
        DeleteSelectedFilesCommand.RaiseCanExecuteChanged();
        SelectCurrentPageCommand.RaiseCanExecuteChanged();
        SelectAllCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
    }

    private void RaiseCommandStates()
    {
        ReloadCommand.RaiseCanExecuteChanged();
        DeleteSelectedFilesCommand.RaiseCanExecuteChanged();
        SelectCurrentPageCommand.RaiseCanExecuteChanged();
        SelectAllCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
        PreviousPageCommand.RaiseCanExecuteChanged();
        NextPageCommand.RaiseCanExecuteChanged();
        OpenSelectedInExplorerCommand.RaiseCanExecuteChanged();
    }
}
