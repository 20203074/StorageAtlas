using System.Collections.ObjectModel;
using StorageAtlas.Application.Models;
using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

/// <summary>
/// Main MVVM ViewModel coordinating live drive scanning, offline SQLite catalog browsing/search,
/// progressive 3-stage duplicate detection, stale file filtering, safe Recycle Bin cleanup,
/// deletion audit logs, and optional UAC elevation.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private const int DefaultMaxLargeFiles = 1_000;
    private const int DefaultMaxStaleFiles = 2_000;
    private const int DefaultMaxRecommendations = 10_000;
    private const int DefaultMaxCatalogSearchResults = 500;
    private const int DefaultMaxDeletionLogs = 500;
    private const int DefaultPageSize = 100;

    private readonly IStorageScanService _scanService;
    private readonly IStorageAnalysisService _analysisService;
    private readonly Func<string?>? _folderPicker;
    private readonly IStorageCatalogService? _catalogService;
    private readonly IDuplicateDetectionService? _duplicateDetectionService;
    private readonly IStorageCleanupService? _cleanupService;
    private readonly IPrivilegeService? _privilegeService;
    private readonly IExplorerService? _explorerService;
    private readonly ICleanupRecommendationService? _recommendationService;
    private readonly Func<DeleteConfirmationViewModel, bool>? _confirmDeleteDialog;
    private readonly Action<ExtensionFilesWindowViewModel>? _openExtensionFilesWindow;
    private readonly Action? _shutdownApplication;

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _largeFilesCts;
    private CancellationTokenSource? _catalogCts;
    private CancellationTokenSource? _duplicateCts;
    private CancellationTokenSource? _staleCts;
    private CancellationTokenSource? _deleteCts;
    private CancellationTokenSource? _extensionStatsCts;
    private CancellationTokenSource? _drilldownCts;
    private CancellationTokenSource? _recommendationsCts;

    private readonly List<ExtensionStatItemViewModel> _allExtensionStats = [];
    private readonly List<ScanWarningItemViewModel> _allWarnings = [];
    private readonly List<LargeFileItemViewModel> _allLargeFiles = [];
    private readonly List<StaleFileItemViewModel> _allStaleFiles = [];
    private readonly List<CleanupRecommendationItemViewModel> _allRecommendations = [];
    private readonly List<CleanupRecommendationItemViewModel> _filteredRecommendations = [];

    private int _largeFilesPageSize = DefaultPageSize;
    private int _largeFilesCurrentPage = 1;
    private int _staleFilesPageSize = DefaultPageSize;
    private int _staleFilesCurrentPage = 1;
    private int _recommendationsPageSize = DefaultPageSize;
    private int _recommendationsCurrentPage = 1;
    private FileCategory? _selectedCategoryFilter;
    private ExtensionStatItemViewModel? _selectedExtensionStat;
    private CleanupRuleKind? _selectedRecommendationRuleFilter;
    private LargeFileItemViewModel? _selectedLargeFile;
    private DuplicateFileItemViewModel? _selectedDuplicateFile;
    private StaleFileItemViewModel? _selectedStaleFile;
    private CleanupRecommendationItemViewModel? _selectedRecommendation;
    private bool _extensionStatsIncludeSubdirectories = true;
    private bool _isDrilldownLoading;
    private bool _isRecommendationsLoading;
    private int _selectedDrilldownLimit = 500;
    private string _extensionStatsSummary = "폴더를 선택하면 확장자·카테고리 통계가 표시됩니다.";
    private string _drilldownFilterBadgeText = "카테고리 카드 또는 확장자 행을 클릭하면 해당 파일 목록이 표시됩니다.";
    private string _recommendationsSummary = "스캔 완료 후 안전한 정리 추천 항목이 표시됩니다.";

    private bool _showAccessDeniedWarnings = true;
    private bool _showReparsePointWarnings = true;
    private bool _showPathOrIoWarnings = true;
    private string _warningSearchText = string.Empty;

    private ScanResult? _currentScanResult;
    private DriveItemViewModel? _selectedDrive;
    private string? _customTargetPath;
    private FolderTreeItemViewModel? _selectedFolder;
    private CatalogSnapshotItemViewModel? _selectedSnapshot;
    private DuplicateGroupItemViewModel? _selectedDuplicateGroup;

    private bool _isScanning;
    private bool _isCatalogBusy;
    private bool _isDuplicateAnalyzing;
    private bool _isStaleAnalyzing;
    private bool _isDeleting;
    private bool _isViewingOfflineSnapshot;
    private bool _autoSaveSnapshotOnScanComplete = true;
    private bool _includeSubdirectoriesInLargeFiles = true;
    private bool _searchSelectedSnapshotOnly = true;
    private bool _staleIncludeSubdirectories = true;
    private bool _isBulkUpdatingSelection;

    private string _statusMessage = "드라이브 또는 폴더를 선택한 뒤 스캔을 시작하세요.";
    private string _currentScanPath = "-";
    private long _scannedFilesCount;
    private long _scannedDirectoriesCount;
    private string _scannedSizeText = "0 B";
    private int _skippedErrorCount;
    private int _skippedReparsePointCount;
    private string _elapsedText = "00:00";
    private string _selectedFolderSummary = "폴더를 선택하면 대용량 파일 목록이 표시됩니다.";
    private string _scannedVolumeSummary = "스캔 결과 없음";

    private string _catalogStatusSummary = "저장된 카탈로그 없음";
    private string _catalogSearchName = string.Empty;
    private string _catalogSearchExtension = string.Empty;
    private string _catalogSearchSummary = "파일명 또는 확장자를 입력해 오프라인 카탈로그를 검색하세요.";

    private double _duplicateProgressPercentage;
    private bool _excludeProtectedPathsInDuplicates = true;
    private string _duplicateStatusMessage = "스캔 또는 스냅샷을 불러온 뒤 중복 분석을 시작하세요.";
    private string _duplicateTotalWastedText = "총 낭비 용량: 0 B";

    private StaleAgePresetOption _selectedStaleAgePreset;
    private string _customStaleAgeDaysText = "60";
    private StaleSizePresetOption _selectedStaleSizePreset;
    private StaleDateBasisOption _selectedStaleDateBasis;
    private string _staleFilesSummary = "조건을 선택한 뒤 필터를 적용하세요.";

    private string _deletionLogsSummary = "기록된 삭제 이력 없음";

    public MainViewModel(
        IStorageScanService scanService,
        IStorageAnalysisService analysisService,
        Func<string?>? folderPicker = null,
        IStorageCatalogService? catalogService = null,
        IDuplicateDetectionService? duplicateDetectionService = null,
        IStorageCleanupService? cleanupService = null,
        IPrivilegeService? privilegeService = null,
        Func<DeleteConfirmationViewModel, bool>? confirmDeleteDialog = null,
        Action? shutdownApplication = null,
        IExplorerService? explorerService = null,
        ICleanupRecommendationService? recommendationService = null,
        Action<ExtensionFilesWindowViewModel>? openExtensionFilesWindow = null)
    {
        _scanService = scanService ?? throw new ArgumentNullException(nameof(scanService));
        _analysisService = analysisService ?? throw new ArgumentNullException(nameof(analysisService));
        _folderPicker = folderPicker;
        _catalogService = catalogService;
        _duplicateDetectionService = duplicateDetectionService;
        _cleanupService = cleanupService;
        _privilegeService = privilegeService;
        _confirmDeleteDialog = confirmDeleteDialog;
        _shutdownApplication = shutdownApplication;
        _explorerService = explorerService;
        _recommendationService = recommendationService;
        _openExtensionFilesWindow = openExtensionFilesWindow;

        IsAdministrator = _privilegeService?.IsAdministrator() ?? false;

        Drives = [];
        RootFolders = [];
        LargeFiles = [];
        Warnings = [];
        SavedSnapshots = [];
        CatalogSearchResults = [];
        DuplicateGroups = [];
        StaleFiles = [];
        DeletionLogs = [];
        ExtensionCategories = [];
        FilteredExtensionStats = [];
        DrilldownFiles = [];
        DrilldownLimitOptions = [200, 500, 1000];
        PageSizeOptions = [50, 100, 200, 500];
        RecommendationRuleSummaries = [];
        FilteredRecommendations = [];

        StaleAgePresets =
        [
            new StaleAgePresetOption("90일 이상", 90),
            new StaleAgePresetOption("180일 이상", 180),
            new StaleAgePresetOption("365일 이상", 365),
            new StaleAgePresetOption("사용자 지정", 60, IsCustom: true)
        ];
        _selectedStaleAgePreset = StaleAgePresets[0];

        StaleSizePresets =
        [
            new StaleSizePresetOption("전체 (0 B)", 0),
            new StaleSizePresetOption("1 MB 이상", 1L * 1024 * 1024),
            new StaleSizePresetOption("10 MB 이상", 10L * 1024 * 1024),
            new StaleSizePresetOption("100 MB 이상", 100L * 1024 * 1024),
            new StaleSizePresetOption("500 MB 이상", 500L * 1024 * 1024),
            new StaleSizePresetOption("1 GB 이상", 1024L * 1024 * 1024)
        ];
        _selectedStaleSizePreset = StaleSizePresets[2];

        StaleDateBasisOptions =
        [
            new StaleDateBasisOption("수정일 (LastWriteTimeUtc)", StaleFileDateBasis.LastWriteTimeUtc),
            new StaleDateBasisOption("접근일 (LastAccessTimeUtc)", StaleFileDateBasis.LastAccessTimeUtc)
        ];
        _selectedStaleDateBasis = StaleDateBasisOptions[0];

        RefreshDrivesCommand = new RelayCommand(RefreshDrivesAndCatalog, () => !IsScanning && !IsDeleting);
        BrowseFolderCommand = new RelayCommand(BrowseFolder, () => !IsScanning && !IsDeleting && _folderPicker is not null);
        StartScanCommand = new AsyncRelayCommand(StartScanAsync, CanStartScan);
        CancelScanCommand = new RelayCommand(CancelScan, () => IsScanning);
        RestartAsAdminCommand = new RelayCommand(RestartAsAdministrator, () => ShowRestartAsAdminButton && !IsScanning && !IsDeleting);

        RefreshCatalogCommand = new AsyncRelayCommand(RefreshCatalogAsync, () => _catalogService is not null && !IsCatalogBusy);
        SaveCurrentSnapshotCommand = new AsyncRelayCommand(SaveCurrentSnapshotAsync, CanSaveCurrentSnapshot);
        LoadSelectedSnapshotCommand = new AsyncRelayCommand(LoadSelectedSnapshotAsync, CanLoadSelectedSnapshot);
        SearchCatalogCommand = new AsyncRelayCommand(SearchCatalogAsync, () => _catalogService is not null && !IsCatalogBusy);

        StartDuplicateAnalysisCommand = new AsyncRelayCommand(StartDuplicateAnalysisAsync, CanStartDuplicateAnalysis);
        CancelDuplicateAnalysisCommand = new RelayCommand(CancelDuplicateAnalysis, () => IsDuplicateAnalyzing);
        AutoSelectDuplicateCopiesCommand = new RelayCommand(AutoSelectDuplicateCopies, () => SelectedDuplicateGroup is not null && !IsDeleting && !IsViewingOfflineSnapshot);

        ApplyStaleFilterCommand = new AsyncRelayCommand(ApplyStaleFilterAsync, CanApplyStaleFilter);

        DeleteSelectedLargeFilesCommand = new AsyncRelayCommand(DeleteSelectedLargeFilesAsync, CanDeleteSelectedLargeFiles);
        SelectCurrentPageLargeFilesCommand = new RelayCommand(SelectCurrentPageLargeFiles, () => LargeFiles.Count > 0 && !IsDeleting);
        SelectAllLargeFilesCommand = new RelayCommand(SelectAllLargeFiles, () => _allLargeFiles.Count > 0 && !IsDeleting);
        ClearLargeFilesSelectionCommand = new RelayCommand(ClearLargeFilesSelection, () => SelectedLargeFilesCount > 0 && !IsDeleting);
        PreviousLargeFilesPageCommand = new RelayCommand(GoToPreviousLargeFilesPage, () => LargeFilesCurrentPage > 1 && !IsDeleting);
        NextLargeFilesPageCommand = new RelayCommand(GoToNextLargeFilesPage, () => LargeFilesCurrentPage < LargeFilesTotalPages && !IsDeleting);

        DeleteSelectedDuplicateFilesCommand = new AsyncRelayCommand(DeleteSelectedDuplicateFilesAsync, CanDeleteSelectedDuplicateFiles);
        ClearDuplicateFilesSelectionCommand = new RelayCommand(ClearDuplicateFilesSelection, () => SelectedDuplicateFilesCount > 0 && !IsDeleting);

        DeleteSelectedStaleFilesCommand = new AsyncRelayCommand(DeleteSelectedStaleFilesAsync, CanDeleteSelectedStaleFiles);
        SelectCurrentPageStaleFilesCommand = new RelayCommand(SelectCurrentPageStaleFiles, () => StaleFiles.Count > 0 && !IsDeleting);
        SelectAllStaleFilesCommand = new RelayCommand(SelectAllStaleFiles, () => _allStaleFiles.Count > 0 && !IsDeleting);
        ClearStaleFilesSelectionCommand = new RelayCommand(ClearStaleFilesSelection, () => SelectedStaleFilesCount > 0 && !IsDeleting);
        PreviousStaleFilesPageCommand = new RelayCommand(GoToPreviousStaleFilesPage, () => StaleFilesCurrentPage > 1 && !IsDeleting);
        NextStaleFilesPageCommand = new RelayCommand(GoToNextStaleFilesPage, () => StaleFilesCurrentPage < StaleFilesTotalPages && !IsDeleting);

        RefreshDeletionLogsCommand = new AsyncRelayCommand(RefreshDeletionLogsAsync, () => _cleanupService is not null && !IsDeleting);

        ToggleCategoryFilterCommand = new RelayCommand<CategoryStatItemViewModel?>(ToggleCategoryFilter);
        ClearCategoryFilterCommand = new RelayCommand(ClearCategoryFilter, () => SelectedCategoryFilter.HasValue || SelectedExtensionStat is not null);
        DeleteSelectedDrilldownFilesCommand = new AsyncRelayCommand(DeleteSelectedDrilldownFilesAsync, CanDeleteSelectedDrilldownFiles);
        ClearDrilldownSelectionCommand = new RelayCommand(ClearDrilldownSelection, () => SelectedDrilldownFilesCount > 0 && !IsDeleting);

        ShowAllWarningTypesCommand = new RelayCommand(ShowAllWarningTypes);
        ShowAccessDeniedOnlyCommand = new RelayCommand(ShowAccessDeniedOnly);
        HideReparsePointWarningsCommand = new RelayCommand(() => ShowReparsePointWarnings = false, () => ShowReparsePointWarnings);

        OpenInExplorerCommand = new RelayCommand<object?>(OpenTargetInExplorer, CanOpenTargetInExplorer);
        OpenExtensionFilesWindowCommand = new RelayCommand(OpenSelectedExtensionOrCategoryWindow, CanOpenExtensionFilesWindow);

        AnalyzeRecommendationsCommand = new AsyncRelayCommand(RefreshRecommendationsAsync, CanAnalyzeRecommendations);
        ToggleRecommendationRuleFilterCommand = new RelayCommand<CleanupRuleSummaryItemViewModel?>(ToggleRecommendationRuleFilter);
        ClearRecommendationRuleFilterCommand = new RelayCommand(ClearRecommendationRuleFilter, () => SelectedRecommendationRuleFilter.HasValue);
        DeleteSelectedRecommendationsCommand = new AsyncRelayCommand(DeleteSelectedRecommendationsAsync, CanDeleteSelectedRecommendations);
        SelectCurrentPageRecommendationsCommand = new RelayCommand(SelectCurrentPageRecommendations, () => FilteredRecommendations.Count > 0 && !IsDeleting);
        SelectAllRecommendationsCommand = new RelayCommand(SelectAllRecommendations, () => _filteredRecommendations.Count > 0 && !IsDeleting);
        ClearRecommendationsSelectionCommand = new RelayCommand(ClearRecommendationsSelection, () => SelectedRecommendationsCount > 0 && !IsDeleting);
        PreviousRecommendationsPageCommand = new RelayCommand(GoToPreviousRecommendationsPage, () => RecommendationsCurrentPage > 1 && !IsDeleting);
        NextRecommendationsPageCommand = new RelayCommand(GoToNextRecommendationsPage, () => RecommendationsCurrentPage < RecommendationsTotalPages && !IsDeleting);
    }

    public ObservableCollection<DriveItemViewModel> Drives { get; }
    public ObservableCollection<FolderTreeItemViewModel> RootFolders { get; }
    public ObservableCollection<LargeFileItemViewModel> LargeFiles { get; }
    public ObservableCollection<ScanWarningItemViewModel> Warnings { get; }
    public ObservableCollection<CatalogSnapshotItemViewModel> SavedSnapshots { get; }
    public ObservableCollection<CatalogSearchResultItemViewModel> CatalogSearchResults { get; }
    public ObservableCollection<DuplicateGroupItemViewModel> DuplicateGroups { get; }
    public ObservableCollection<StaleFileItemViewModel> StaleFiles { get; }
    public ObservableCollection<DeletionLogItemViewModel> DeletionLogs { get; }
    public ObservableCollection<CategoryStatItemViewModel> ExtensionCategories { get; }
    public ObservableCollection<ExtensionStatItemViewModel> FilteredExtensionStats { get; }
    public ObservableCollection<FilteredFileItemViewModel> DrilldownFiles { get; }
    public IReadOnlyList<int> DrilldownLimitOptions { get; }
    public IReadOnlyList<int> PageSizeOptions { get; }
    public ObservableCollection<CleanupRuleSummaryItemViewModel> RecommendationRuleSummaries { get; }
    public ObservableCollection<CleanupRecommendationItemViewModel> FilteredRecommendations { get; }

    public IReadOnlyList<StaleAgePresetOption> StaleAgePresets { get; }
    public IReadOnlyList<StaleSizePresetOption> StaleSizePresets { get; }
    public IReadOnlyList<StaleDateBasisOption> StaleDateBasisOptions { get; }

    public RelayCommand RefreshDrivesCommand { get; }
    public RelayCommand BrowseFolderCommand { get; }
    public AsyncRelayCommand StartScanCommand { get; }
    public RelayCommand CancelScanCommand { get; }
    public RelayCommand RestartAsAdminCommand { get; }

    public AsyncRelayCommand RefreshCatalogCommand { get; }
    public AsyncRelayCommand SaveCurrentSnapshotCommand { get; }
    public AsyncRelayCommand LoadSelectedSnapshotCommand { get; }
    public AsyncRelayCommand SearchCatalogCommand { get; }

    public AsyncRelayCommand StartDuplicateAnalysisCommand { get; }
    public RelayCommand CancelDuplicateAnalysisCommand { get; }
    public RelayCommand AutoSelectDuplicateCopiesCommand { get; }

    public AsyncRelayCommand ApplyStaleFilterCommand { get; }

    public AsyncRelayCommand DeleteSelectedLargeFilesCommand { get; }
    public RelayCommand SelectCurrentPageLargeFilesCommand { get; }
    public RelayCommand SelectAllLargeFilesCommand { get; }
    public RelayCommand ClearLargeFilesSelectionCommand { get; }
    public RelayCommand PreviousLargeFilesPageCommand { get; }
    public RelayCommand NextLargeFilesPageCommand { get; }
    public AsyncRelayCommand DeleteSelectedDuplicateFilesCommand { get; }
    public RelayCommand ClearDuplicateFilesSelectionCommand { get; }
    public AsyncRelayCommand DeleteSelectedStaleFilesCommand { get; }
    public RelayCommand SelectCurrentPageStaleFilesCommand { get; }
    public RelayCommand SelectAllStaleFilesCommand { get; }
    public RelayCommand ClearStaleFilesSelectionCommand { get; }
    public RelayCommand PreviousStaleFilesPageCommand { get; }
    public RelayCommand NextStaleFilesPageCommand { get; }
    public AsyncRelayCommand RefreshDeletionLogsCommand { get; }
    public RelayCommand<CategoryStatItemViewModel?> ToggleCategoryFilterCommand { get; }
    public RelayCommand ClearCategoryFilterCommand { get; }
    public AsyncRelayCommand DeleteSelectedDrilldownFilesCommand { get; }
    public RelayCommand ClearDrilldownSelectionCommand { get; }
    public RelayCommand ShowAllWarningTypesCommand { get; }
    public RelayCommand ShowAccessDeniedOnlyCommand { get; }
    public RelayCommand HideReparsePointWarningsCommand { get; }
    public RelayCommand<object?> OpenInExplorerCommand { get; }
    public RelayCommand OpenExtensionFilesWindowCommand { get; }
    public AsyncRelayCommand AnalyzeRecommendationsCommand { get; }
    public RelayCommand<CleanupRuleSummaryItemViewModel?> ToggleRecommendationRuleFilterCommand { get; }
    public RelayCommand ClearRecommendationRuleFilterCommand { get; }
    public AsyncRelayCommand DeleteSelectedRecommendationsCommand { get; }
    public RelayCommand SelectCurrentPageRecommendationsCommand { get; }
    public RelayCommand SelectAllRecommendationsCommand { get; }
    public RelayCommand ClearRecommendationsSelectionCommand { get; }
    public RelayCommand PreviousRecommendationsPageCommand { get; }
    public RelayCommand NextRecommendationsPageCommand { get; }

    public bool IsAdministrator { get; }
    public string PrivilegeBadgeText => IsAdministrator ? "관리자 권한" : "일반 권한";
    public bool ShowRestartAsAdminButton => !IsAdministrator && _privilegeService is not null;

    public DriveItemViewModel? SelectedDrive
    {
        get => _selectedDrive;
        set
        {
            if (SetProperty(ref _selectedDrive, value))
            {
                if (value is not null)
                {
                    CustomTargetPath = null;
                }

                OnPropertyChanged(nameof(ActiveTargetPath));
                OnPropertyChanged(nameof(ActiveTargetDisplay));
                StartScanCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? CustomTargetPath
    {
        get => _customTargetPath;
        set
        {
            if (SetProperty(ref _customTargetPath, value))
            {
                OnPropertyChanged(nameof(ActiveTargetPath));
                OnPropertyChanged(nameof(ActiveTargetDisplay));
                StartScanCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? ActiveTargetPath =>
        !string.IsNullOrWhiteSpace(CustomTargetPath) ? CustomTargetPath : SelectedDrive?.RootPath;

    public string ActiveTargetDisplay =>
        !string.IsNullOrWhiteSpace(CustomTargetPath)
            ? $"사용자 폴더: {CustomTargetPath}"
            : SelectedDrive is not null
                ? $"드라이브: {SelectedDrive.HeaderText} [SN: {SelectedDrive.SerialNumberDisplay}]"
                : "선택된 대상 없음";

    public FolderTreeItemViewModel? SelectedFolder
    {
        get => _selectedFolder;
        set
        {
            if (SetProperty(ref _selectedFolder, value))
            {
                _ = RefreshLargeFilesAsync();
                _ = RefreshExtensionStatisticsAsync();
                _ = RefreshDrilldownFilesAsync();
                StartDuplicateAnalysisCommand.RaiseCanExecuteChanged();
                ApplyStaleFilterCommand.RaiseCanExecuteChanged();
                OpenExtensionFilesWindowCommand.RaiseCanExecuteChanged();
                AnalyzeRecommendationsCommand.RaiseCanExecuteChanged();
                OpenInExplorerCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public CatalogSnapshotItemViewModel? SelectedSnapshot
    {
        get => _selectedSnapshot;
        set
        {
            if (SetProperty(ref _selectedSnapshot, value))
            {
                LoadSelectedSnapshotCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public DuplicateGroupItemViewModel? SelectedDuplicateGroup
    {
        get => _selectedDuplicateGroup;
        set
        {
            if (SetProperty(ref _selectedDuplicateGroup, value))
            {
                AutoSelectDuplicateCopiesCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                RaiseAllCommandStates();
            }
        }
    }

    public bool IsCatalogBusy
    {
        get => _isCatalogBusy;
        private set
        {
            if (SetProperty(ref _isCatalogBusy, value))
            {
                RaiseAllCommandStates();
            }
        }
    }

    public bool IsDuplicateAnalyzing
    {
        get => _isDuplicateAnalyzing;
        private set
        {
            if (SetProperty(ref _isDuplicateAnalyzing, value))
            {
                StartDuplicateAnalysisCommand.RaiseCanExecuteChanged();
                CancelDuplicateAnalysisCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsStaleAnalyzing
    {
        get => _isStaleAnalyzing;
        private set
        {
            if (SetProperty(ref _isStaleAnalyzing, value))
            {
                ApplyStaleFilterCommand.RaiseCanExecuteChanged();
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
                RaiseAllCommandStates();
            }
        }
    }

    public bool IsViewingOfflineSnapshot
    {
        get => _isViewingOfflineSnapshot;
        private set
        {
            if (SetProperty(ref _isViewingOfflineSnapshot, value))
            {
                OnPropertyChanged(nameof(OfflineDeletionBlockedHint));
                RaiseAllCommandStates();
            }
        }
    }

    public string OfflineDeletionBlockedHint =>
        IsViewingOfflineSnapshot
            ? "오프라인 스냅샷 조회 중에는 삭제 기능이 비활성화됩니다."
            : string.Empty;

    public bool AutoSaveSnapshotOnScanComplete
    {
        get => _autoSaveSnapshotOnScanComplete;
        set => SetProperty(ref _autoSaveSnapshotOnScanComplete, value);
    }

    public bool IncludeSubdirectoriesInLargeFiles
    {
        get => _includeSubdirectoriesInLargeFiles;
        set
        {
            if (SetProperty(ref _includeSubdirectoriesInLargeFiles, value))
            {
                _ = RefreshLargeFilesAsync();
            }
        }
    }

    public bool SearchSelectedSnapshotOnly
    {
        get => _searchSelectedSnapshotOnly;
        set => SetProperty(ref _searchSelectedSnapshotOnly, value);
    }

    public string CatalogSearchName
    {
        get => _catalogSearchName;
        set => SetProperty(ref _catalogSearchName, value);
    }

    public string CatalogSearchExtension
    {
        get => _catalogSearchExtension;
        set => SetProperty(ref _catalogSearchExtension, value);
    }

    public string CatalogSearchSummary
    {
        get => _catalogSearchSummary;
        private set => SetProperty(ref _catalogSearchSummary, value);
    }

    public string CatalogStatusSummary
    {
        get => _catalogStatusSummary;
        private set => SetProperty(ref _catalogStatusSummary, value);
    }

    public double DuplicateProgressPercentage
    {
        get => _duplicateProgressPercentage;
        private set => SetProperty(ref _duplicateProgressPercentage, value);
    }

    public bool ExcludeProtectedPathsInDuplicates
    {
        get => _excludeProtectedPathsInDuplicates;
        set => SetProperty(ref _excludeProtectedPathsInDuplicates, value);
    }

    public string DuplicateStatusMessage
    {
        get => _duplicateStatusMessage;
        private set => SetProperty(ref _duplicateStatusMessage, value);
    }

    public string DuplicateTotalWastedText
    {
        get => _duplicateTotalWastedText;
        private set => SetProperty(ref _duplicateTotalWastedText, value);
    }

    public StaleAgePresetOption SelectedStaleAgePreset
    {
        get => _selectedStaleAgePreset;
        set
        {
            if (SetProperty(ref _selectedStaleAgePreset, value))
            {
                OnPropertyChanged(nameof(IsCustomStaleAgeEnabled));
            }
        }
    }

    public bool IsCustomStaleAgeEnabled => SelectedStaleAgePreset.IsCustom;

    public string CustomStaleAgeDaysText
    {
        get => _customStaleAgeDaysText;
        set => SetProperty(ref _customStaleAgeDaysText, value);
    }

    public StaleSizePresetOption SelectedStaleSizePreset
    {
        get => _selectedStaleSizePreset;
        set => SetProperty(ref _selectedStaleSizePreset, value);
    }

    public StaleDateBasisOption SelectedStaleDateBasis
    {
        get => _selectedStaleDateBasis;
        set => SetProperty(ref _selectedStaleDateBasis, value);
    }

    public bool StaleIncludeSubdirectories
    {
        get => _staleIncludeSubdirectories;
        set => SetProperty(ref _staleIncludeSubdirectories, value);
    }

    public string StaleFilesSummary
    {
        get => _staleFilesSummary;
        private set => SetProperty(ref _staleFilesSummary, value);
    }

    public string DeletionLogsSummary
    {
        get => _deletionLogsSummary;
        private set => SetProperty(ref _deletionLogsSummary, value);
    }

    public bool ExtensionStatsIncludeSubdirectories
    {
        get => _extensionStatsIncludeSubdirectories;
        set
        {
            if (SetProperty(ref _extensionStatsIncludeSubdirectories, value))
            {
                _ = RefreshExtensionStatisticsAsync();
                _ = RefreshDrilldownFilesAsync();
            }
        }
    }

    public FileCategory? SelectedCategoryFilter
    {
        get => _selectedCategoryFilter;
        private set
        {
            if (SetProperty(ref _selectedCategoryFilter, value))
            {
                OnPropertyChanged(nameof(HasExtensionCategoryFilter));
                OnPropertyChanged(nameof(HasActiveDrilldownFilter));
                ClearCategoryFilterCommand.RaiseCanExecuteChanged();
                ApplyExtensionCategoryFilter();
            }
        }
    }

    public ExtensionStatItemViewModel? SelectedExtensionStat
    {
        get => _selectedExtensionStat;
        set
        {
            if (SetProperty(ref _selectedExtensionStat, value))
            {
                OnPropertyChanged(nameof(HasExtensionCategoryFilter));
                OnPropertyChanged(nameof(HasActiveDrilldownFilter));
                ClearCategoryFilterCommand.RaiseCanExecuteChanged();
                _ = RefreshDrilldownFilesAsync();
            }
        }
    }

    public int SelectedDrilldownLimit
    {
        get => _selectedDrilldownLimit;
        set
        {
            if (SetProperty(ref _selectedDrilldownLimit, value))
            {
                _ = RefreshDrilldownFilesAsync();
            }
        }
    }

    public bool IsDrilldownLoading
    {
        get => _isDrilldownLoading;
        private set => SetProperty(ref _isDrilldownLoading, value);
    }

    public bool HasExtensionCategoryFilter => SelectedCategoryFilter.HasValue || SelectedExtensionStat is not null;
    public bool HasActiveDrilldownFilter => SelectedCategoryFilter.HasValue || SelectedExtensionStat is not null;

    public string ExtensionStatsSummary
    {
        get => _extensionStatsSummary;
        private set => SetProperty(ref _extensionStatsSummary, value);
    }

    public string DrilldownFilterBadgeText
    {
        get => _drilldownFilterBadgeText;
        private set => SetProperty(ref _drilldownFilterBadgeText, value);
    }

    public int SelectedDrilldownFilesCount => DrilldownFiles.Count(static f => f.IsSelectedForDeletion);
    public long SelectedDrilldownFilesTotalBytes =>
        DrilldownFiles.Where(static f => f.IsSelectedForDeletion).Sum(static f => f.SizeBytes);
    public string SelectedDrilldownFilesSummary =>
        $"선택: {SelectedDrilldownFilesCount:N0}개 ({ByteSizeFormatter.Format(SelectedDrilldownFilesTotalBytes)})";

    public bool ShowAccessDeniedWarnings
    {
        get => _showAccessDeniedWarnings;
        set
        {
            if (SetProperty(ref _showAccessDeniedWarnings, value))
            {
                ApplyWarningsFilter();
            }
        }
    }

    public bool ShowReparsePointWarnings
    {
        get => _showReparsePointWarnings;
        set
        {
            if (SetProperty(ref _showReparsePointWarnings, value))
            {
                HideReparsePointWarningsCommand.RaiseCanExecuteChanged();
                ApplyWarningsFilter();
            }
        }
    }

    public bool ShowPathOrIoWarnings
    {
        get => _showPathOrIoWarnings;
        set
        {
            if (SetProperty(ref _showPathOrIoWarnings, value))
            {
                ApplyWarningsFilter();
            }
        }
    }

    public string WarningSearchText
    {
        get => _warningSearchText;
        set
        {
            if (SetProperty(ref _warningSearchText, value))
            {
                ApplyWarningsFilter();
            }
        }
    }

    public int TotalWarningsCount => _allWarnings.Count;
    public int AccessDeniedWarningsCount => _allWarnings.Count(static w => w.Reason == ScanSkipReason.AccessDenied);
    public int ReparsePointWarningsCount => _allWarnings.Count(static w => w.Reason == ScanSkipReason.ReparsePoint);
    public int PathOrIoWarningsCount => _allWarnings.Count(static w =>
        w.Reason is ScanSkipReason.PathTooLong or ScanSkipReason.IoError or ScanSkipReason.NotFound or ScanSkipReason.Other);

    public string AllWarningsFilterLabel => $"전체 ({TotalWarningsCount:N0})";
    public string AccessDeniedFilterLabel => $"접근 거부 ({AccessDeniedWarningsCount:N0})";
    public string ReparsePointFilterLabel => $"심볼릭링크/정션 ({ReparsePointWarningsCount:N0})";
    public string PathOrIoFilterLabel => $"경로 길이/I/O 오류 ({PathOrIoWarningsCount:N0})";
    public string WarningsFilterSummary => $"표시 중 {Warnings.Count:N0}건 / 전체 {TotalWarningsCount:N0}건";

    public LargeFileItemViewModel? SelectedLargeFile
    {
        get => _selectedLargeFile;
        set
        {
            if (SetProperty(ref _selectedLargeFile, value))
            {
                OpenInExplorerCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public DuplicateFileItemViewModel? SelectedDuplicateFile
    {
        get => _selectedDuplicateFile;
        set
        {
            if (SetProperty(ref _selectedDuplicateFile, value))
            {
                OpenInExplorerCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public StaleFileItemViewModel? SelectedStaleFile
    {
        get => _selectedStaleFile;
        set
        {
            if (SetProperty(ref _selectedStaleFile, value))
            {
                OpenInExplorerCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public CleanupRecommendationItemViewModel? SelectedRecommendation
    {
        get => _selectedRecommendation;
        set
        {
            if (SetProperty(ref _selectedRecommendation, value))
            {
                OpenInExplorerCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsRecommendationsLoading
    {
        get => _isRecommendationsLoading;
        private set
        {
            if (SetProperty(ref _isRecommendationsLoading, value))
            {
                AnalyzeRecommendationsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public CleanupRuleKind? SelectedRecommendationRuleFilter
    {
        get => _selectedRecommendationRuleFilter;
        private set
        {
            if (SetProperty(ref _selectedRecommendationRuleFilter, value))
            {
                OnPropertyChanged(nameof(HasRecommendationRuleFilter));
                ClearRecommendationRuleFilterCommand.RaiseCanExecuteChanged();
                ApplyRecommendationsFilter();
            }
        }
    }

    public bool HasRecommendationRuleFilter => SelectedRecommendationRuleFilter.HasValue;

    public string RecommendationsSummary
    {
        get => _recommendationsSummary;
        private set => SetProperty(ref _recommendationsSummary, value);
    }

    public int RecommendationsPageSize
    {
        get => _recommendationsPageSize;
        set
        {
            int normalized = Math.Max(1, value);
            if (SetProperty(ref _recommendationsPageSize, normalized))
            {
                _recommendationsCurrentPage = 1;
                RefreshRecommendationsPage();
            }
        }
    }

    public int RecommendationsCurrentPage
    {
        get => _recommendationsCurrentPage;
        set
        {
            int clamped = Math.Clamp(value, 1, RecommendationsTotalPages);
            if (SetProperty(ref _recommendationsCurrentPage, clamped))
            {
                RefreshRecommendationsPage();
            }
        }
    }

    public int RecommendationsTotalCount => _filteredRecommendations.Count;
    public int RecommendationsTotalPages => ComputeTotalPages(_filteredRecommendations.Count, _recommendationsPageSize);
    public string RecommendationsPageSummaryText => FormatPageSummary(_recommendationsCurrentPage, RecommendationsTotalPages, _recommendationsPageSize, _filteredRecommendations.Count);

    public bool HasFilteredRecommendations => FilteredRecommendations.Count > 0;
    public int SelectedRecommendationsCount => _filteredRecommendations.Count(static r => r.IsSelectedForDeletion);
    public int CurrentPageSelectedRecommendationsCount => FilteredRecommendations.Count(static r => r.IsSelectedForDeletion);
    public long SelectedRecommendationsTotalBytes =>
        _filteredRecommendations.Where(static r => r.IsSelectedForDeletion).Sum(static r => r.SizeBytes);
    public string SelectedRecommendationsSummary =>
        FormatSelectionSummary(SelectedRecommendationsCount, CurrentPageSelectedRecommendationsCount, _filteredRecommendations.Count, RecommendationsTotalPages, SelectedRecommendationsTotalBytes);

    public bool AreAllRecommendationsSelected
    {
        get => FilteredRecommendations.Count > 0 && CurrentPageSelectedRecommendationsCount == FilteredRecommendations.Count;
        set
        {
            if (IsDeleting || AreAllRecommendationsSelected == value)
            {
                return;
            }

            ToggleCurrentPageRecommendationsSelection(value);
        }
    }

    public int LargeFilesPageSize
    {
        get => _largeFilesPageSize;
        set
        {
            int normalized = Math.Max(1, value);
            if (SetProperty(ref _largeFilesPageSize, normalized))
            {
                _largeFilesCurrentPage = 1;
                RefreshLargeFilesPage();
            }
        }
    }

    public int LargeFilesCurrentPage
    {
        get => _largeFilesCurrentPage;
        set
        {
            int clamped = Math.Clamp(value, 1, LargeFilesTotalPages);
            if (SetProperty(ref _largeFilesCurrentPage, clamped))
            {
                RefreshLargeFilesPage();
            }
        }
    }

    public int LargeFilesTotalCount => _allLargeFiles.Count;
    public int LargeFilesTotalPages => ComputeTotalPages(_allLargeFiles.Count, _largeFilesPageSize);
    public string LargeFilesPageSummaryText => FormatPageSummary(_largeFilesCurrentPage, LargeFilesTotalPages, _largeFilesPageSize, _allLargeFiles.Count);

    public bool HasLargeFiles => LargeFiles.Count > 0;
    public int SelectedLargeFilesCount => _allLargeFiles.Count(static f => f.IsSelectedForDeletion);
    public int CurrentPageSelectedLargeFilesCount => LargeFiles.Count(static f => f.IsSelectedForDeletion);
    public long SelectedLargeFilesTotalBytes =>
        _allLargeFiles.Where(static f => f.IsSelectedForDeletion).Sum(static f => f.SizeBytes);
    public string SelectedLargeFilesSummary =>
        FormatSelectionSummary(SelectedLargeFilesCount, CurrentPageSelectedLargeFilesCount, _allLargeFiles.Count, LargeFilesTotalPages, SelectedLargeFilesTotalBytes);

    public bool AreAllLargeFilesSelected
    {
        get => LargeFiles.Count > 0 && CurrentPageSelectedLargeFilesCount == LargeFiles.Count;
        set
        {
            if (IsDeleting || AreAllLargeFilesSelected == value)
            {
                return;
            }

            ToggleCurrentPageLargeFilesSelection(value);
        }
    }

    public int SelectedDuplicateFilesCount =>
        DuplicateGroups.Sum(static g => g.SelectedFileCount);

    public long SelectedDuplicateFilesTotalBytes =>
        DuplicateGroups.SelectMany(static g => g.Files)
            .Where(static f => f.IsSelectedForDeletion)
            .Sum(static f => f.SizeBytes);

    public string SelectedDuplicateFilesSummary =>
        $"선택: {SelectedDuplicateFilesCount:N0}개 ({ByteSizeFormatter.Format(SelectedDuplicateFilesTotalBytes)})";

    public bool HasAllFilesSelectedInAnyDuplicateGroup =>
        DuplicateGroups.Any(static g => g.AreAllFilesSelected);

    public string DuplicateAllSelectedWarningText =>
        HasAllFilesSelectedInAnyDuplicateGroup
            ? "경고: 한 중복 그룹의 모든 파일(원본 포함)이 삭제 대상으로 선택되었습니다. 최소 1개의 원본 파일을 남겨두세요."
            : string.Empty;

    public int StaleFilesPageSize
    {
        get => _staleFilesPageSize;
        set
        {
            int normalized = Math.Max(1, value);
            if (SetProperty(ref _staleFilesPageSize, normalized))
            {
                _staleFilesCurrentPage = 1;
                RefreshStaleFilesPage();
            }
        }
    }

    public int StaleFilesCurrentPage
    {
        get => _staleFilesCurrentPage;
        set
        {
            int clamped = Math.Clamp(value, 1, StaleFilesTotalPages);
            if (SetProperty(ref _staleFilesCurrentPage, clamped))
            {
                RefreshStaleFilesPage();
            }
        }
    }

    public int StaleFilesTotalCount => _allStaleFiles.Count;
    public int StaleFilesTotalPages => ComputeTotalPages(_allStaleFiles.Count, _staleFilesPageSize);
    public string StaleFilesPageSummaryText => FormatPageSummary(_staleFilesCurrentPage, StaleFilesTotalPages, _staleFilesPageSize, _allStaleFiles.Count);

    public bool HasStaleFiles => StaleFiles.Count > 0;
    public int SelectedStaleFilesCount => _allStaleFiles.Count(static f => f.IsSelectedForDeletion);
    public int CurrentPageSelectedStaleFilesCount => StaleFiles.Count(static f => f.IsSelectedForDeletion);
    public long SelectedStaleFilesTotalBytes =>
        _allStaleFiles.Where(static f => f.IsSelectedForDeletion).Sum(static f => f.SizeBytes);
    public string SelectedStaleFilesSummary =>
        FormatSelectionSummary(SelectedStaleFilesCount, CurrentPageSelectedStaleFilesCount, _allStaleFiles.Count, StaleFilesTotalPages, SelectedStaleFilesTotalBytes);

    public bool AreAllStaleFilesSelected
    {
        get => StaleFiles.Count > 0 && CurrentPageSelectedStaleFilesCount == StaleFiles.Count;
        set
        {
            if (IsDeleting || AreAllStaleFilesSelected == value)
            {
                return;
            }

            ToggleCurrentPageStaleFilesSelection(value);
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string CurrentScanPath
    {
        get => _currentScanPath;
        private set => SetProperty(ref _currentScanPath, value);
    }

    public long ScannedFilesCount
    {
        get => _scannedFilesCount;
        private set => SetProperty(ref _scannedFilesCount, value);
    }

    public long ScannedDirectoriesCount
    {
        get => _scannedDirectoriesCount;
        private set => SetProperty(ref _scannedDirectoriesCount, value);
    }

    public string ScannedSizeText
    {
        get => _scannedSizeText;
        private set => SetProperty(ref _scannedSizeText, value);
    }

    public int SkippedErrorCount
    {
        get => _skippedErrorCount;
        private set => SetProperty(ref _skippedErrorCount, value);
    }

    public int SkippedReparsePointCount
    {
        get => _skippedReparsePointCount;
        private set => SetProperty(ref _skippedReparsePointCount, value);
    }

    public string ElapsedText
    {
        get => _elapsedText;
        private set => SetProperty(ref _elapsedText, value);
    }

    public string SelectedFolderSummary
    {
        get => _selectedFolderSummary;
        private set => SetProperty(ref _selectedFolderSummary, value);
    }

    public string ScannedVolumeSummary
    {
        get => _scannedVolumeSummary;
        private set => SetProperty(ref _scannedVolumeSummary, value);
    }

    public string WarningsTabHeader =>
        _allWarnings.Count == Warnings.Count
            ? $"스킵/경고 로그 ({_allWarnings.Count:N0})"
            : $"스킵/경고 로그 ({Warnings.Count:N0}/{_allWarnings.Count:N0})";
    public string LargeFilesTabHeader => $"대용량 파일 ({_allLargeFiles.Count:N0})";
    public string DuplicatesTabHeader => $"중복 파일 ({DuplicateGroups.Count:N0})";
    public string StaleFilesTabHeader => $"미사용 파일 ({_allStaleFiles.Count:N0})";
    public string OfflineSearchTabHeader => $"오프라인 검색 ({CatalogSearchResults.Count:N0})";
    public string DeletionLogsTabHeader => $"삭제 이력 ({DeletionLogs.Count:N0})";
    public string ExtensionStatsTabHeader => $"확장자 통계 ({FilteredExtensionStats.Count:N0})";
    public string RecommendationsTabHeader => $"정리 추천 ({_filteredRecommendations.Count:N0})";

    public void LoadDrives()
    {
        string? previousRoot = SelectedDrive?.RootPath;
        IReadOnlyList<VolumeInfo> volumes = _scanService.GetConnectedVolumes();

        Drives.Clear();
        foreach (VolumeInfo volume in volumes)
        {
            Drives.Add(new DriveItemViewModel(volume));
        }

        if (Drives.Count == 0)
        {
            SelectedDrive = null;
            StatusMessage = "연결된 드라이브를 찾을 수 없습니다.";
            return;
        }

        DriveItemViewModel? restored = previousRoot is not null
            ? Drives.FirstOrDefault(d => d.RootPath.Equals(previousRoot, StringComparison.OrdinalIgnoreCase))
            : null;

        SelectedDrive = restored ?? Drives[0];
        StatusMessage = $"연결된 드라이브 {Drives.Count}개를 조회했습니다. ({PrivilegeBadgeText})";
    }

    public async Task InitializeCatalogAsync()
    {
        if (_catalogService is not null)
        {
            try
            {
                await _catalogService.InitializeAsync();
                await RefreshCatalogAsync();
            }
            catch (Exception ex)
            {
                CatalogStatusSummary = $"카탈로그 초기화 오류: {ex.Message}";
            }
        }

        if (_cleanupService is not null)
        {
            await RefreshDeletionLogsAsync();
        }
    }

    public void RestartAsAdministrator()
    {
        if (_privilegeService is null || IsAdministrator)
        {
            return;
        }

        bool launched = _privilegeService.TryRestartAsAdministrator();
        if (launched)
        {
            CancelAllOperations();
            _shutdownApplication?.Invoke();
        }
        else
        {
            StatusMessage = "관리자 권한 재실행이 취소되었거나 실행할 수 없습니다. 일반 권한으로 계속 사용합니다.";
        }
    }

    public void CancelScan()
    {
        if (_scanCts is not null && !_scanCts.IsCancellationRequested)
        {
            StatusMessage = "스캔 취소를 요청하는 중...";
            _scanCts.Cancel();
        }
    }

    public void CancelDuplicateAnalysis()
    {
        if (_duplicateCts is not null && !_duplicateCts.IsCancellationRequested)
        {
            DuplicateStatusMessage = "중복 분석 취소를 요청하는 중...";
            _duplicateCts.Cancel();
        }
    }

    public void CancelAllOperations()
    {
        _scanCts?.Cancel();
        _duplicateCts?.Cancel();
        _catalogCts?.Cancel();
        _staleCts?.Cancel();
        _largeFilesCts?.Cancel();
        _deleteCts?.Cancel();
        _extensionStatsCts?.Cancel();
        _drilldownCts?.Cancel();
        _recommendationsCts?.Cancel();
    }

    public async Task StartScanAsync()
    {
        string? targetPath = ActiveTargetPath;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return;
        }

        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        CancellationToken cancellationToken = _scanCts.Token;

        IsScanning = true;
        IsViewingOfflineSnapshot = false;
        ResetProgressState(targetPath);

        var progress = new Progress<ScanProgress>(ApplyProgress);

        try
        {
            ScanResult result = string.IsNullOrWhiteSpace(CustomTargetPath) && SelectedDrive is not null
                ? await _scanService.ScanVolumeAsync(SelectedDrive.Volume, progress, ScanOptions.Default, cancellationToken)
                : await _scanService.ScanPathAsync(targetPath, progress, ScanOptions.Default, cancellationToken);

            ApplyScanResult(result, isOfflineSnapshot: false);

            if (AutoSaveSnapshotOnScanComplete && _catalogService is not null)
            {
                await SaveScanResultToCatalogInternalAsync(result, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "스캔이 사용자에 의해 취소되었습니다.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"스캔 실패: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
            _scanCts?.Dispose();
            _scanCts = null;
        }
    }

    public async Task RefreshCatalogAsync()
    {
        if (_catalogService is null)
        {
            return;
        }

        long? previousSnapshotId = SelectedSnapshot?.SnapshotId;
        IsCatalogBusy = true;
        try
        {
            IReadOnlyList<CatalogVolumeStatus> volumes = await _catalogService.GetCatalogVolumesAsync();
            IReadOnlyList<CatalogSnapshotStatus> snapshots = await _catalogService.GetSnapshotsAsync();

            SavedSnapshots.Clear();
            for (int i = 0; i < snapshots.Count; i++)
            {
                SavedSnapshots.Add(new CatalogSnapshotItemViewModel(snapshots[i]));
            }

            if (SavedSnapshots.Count > 0)
            {
                SelectedSnapshot = previousSnapshotId.HasValue
                    ? SavedSnapshots.FirstOrDefault(s => s.SnapshotId == previousSnapshotId.Value) ?? SavedSnapshots[0]
                    : SavedSnapshots[0];
            }
            else
            {
                SelectedSnapshot = null;
            }

            int onlineCount = volumes.Count(static v => v.IsOnline);
            int offlineCount = volumes.Count - onlineCount;
            CatalogStatusSummary = volumes.Count == 0
                ? "저장된 스냅샷 없음"
                : $"볼륨 {volumes.Count}개 (Online {onlineCount} / Offline {offlineCount}) · 스냅샷 {snapshots.Count}개";
        }
        catch (Exception ex)
        {
            CatalogStatusSummary = $"카탈로그 조회 오류: {ex.Message}";
        }
        finally
        {
            IsCatalogBusy = false;
        }
    }

    public async Task SaveCurrentSnapshotAsync()
    {
        if (_catalogService is null || _currentScanResult is null)
        {
            return;
        }

        _catalogCts?.Dispose();
        _catalogCts = new CancellationTokenSource();

        try
        {
            await SaveScanResultToCatalogInternalAsync(_currentScanResult, _catalogCts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "스냅샷 저장이 취소되었습니다.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"스냅샷 저장 실패: {ex.Message}";
        }
        finally
        {
            _catalogCts?.Dispose();
            _catalogCts = null;
        }
    }

    public async Task LoadSelectedSnapshotAsync()
    {
        if (_catalogService is null || SelectedSnapshot is null)
        {
            return;
        }

        _catalogCts?.Dispose();
        _catalogCts = new CancellationTokenSource();
        CancellationToken ct = _catalogCts.Token;

        CatalogSnapshotItemViewModel targetSnapshot = SelectedSnapshot;
        IsCatalogBusy = true;
        StatusMessage = $"오프라인 스냅샷 #{targetSnapshot.SnapshotId} 불러오는 중...";

        var progress = new Progress<CatalogSaveProgress>(p => StatusMessage = p.Stage);

        try
        {
            ScanResult? loaded = await _catalogService.LoadOfflineSnapshotAsync(targetSnapshot.SnapshotId, progress, ct);
            if (loaded is null)
            {
                StatusMessage = $"스냅샷 #{targetSnapshot.SnapshotId}을(를) 찾을 수 없습니다.";
                return;
            }

            ApplyScanResult(loaded, isOfflineSnapshot: !targetSnapshot.IsVolumeOnline);
            StatusMessage =
                $"스냅샷 #{targetSnapshot.SnapshotId} 로드 완료 ({targetSnapshot.StatusBadgeText}) — 파일 {loaded.TotalFiles:N0}개, 총 {ByteSizeFormatter.Format(loaded.TotalBytes)}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "스냅샷 불러오기가 취소되었습니다.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"스냅샷 로드 실패: {ex.Message}";
        }
        finally
        {
            IsCatalogBusy = false;
            _catalogCts?.Dispose();
            _catalogCts = null;
        }
    }

    public async Task SearchCatalogAsync()
    {
        if (_catalogService is null)
        {
            return;
        }

        IsCatalogBusy = true;
        CatalogSearchSummary = "오프라인 카탈로그 검색 중...";

        try
        {
            long? snapshotFilter = SearchSelectedSnapshotOnly ? SelectedSnapshot?.SnapshotId : null;
            var query = new CatalogSearchQuery(
                SnapshotId: snapshotFilter,
                NameContains: string.IsNullOrWhiteSpace(CatalogSearchName) ? null : CatalogSearchName.Trim(),
                Extension: string.IsNullOrWhiteSpace(CatalogSearchExtension) ? null : CatalogSearchExtension.Trim(),
                IncludeDirectories: false,
                MaxResults: DefaultMaxCatalogSearchResults);

            IReadOnlyList<CatalogFileEntry> entries = await _catalogService.SearchCatalogAsync(query);

            CatalogSearchResults.Clear();
            long totalSize = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                CatalogSearchResults.Add(new CatalogSearchResultItemViewModel(entries[i]));
                totalSize += entries[i].SizeBytes;
            }

            string scopeText = snapshotFilter.HasValue ? $"스냅샷 #{snapshotFilter.Value}" : "전체 스냅샷";
            CatalogSearchSummary = $"{scopeText} 검색 결과: {entries.Count:N0}건 (합계 {ByteSizeFormatter.Format(totalSize)})";
            OnPropertyChanged(nameof(OfflineSearchTabHeader));
        }
        catch (Exception ex)
        {
            CatalogSearchSummary = $"검색 오류: {ex.Message}";
        }
        finally
        {
            IsCatalogBusy = false;
        }
    }

    public async Task StartDuplicateAnalysisAsync()
    {
        if (_duplicateDetectionService is null)
        {
            return;
        }

        FileNode? targetNode = SelectedFolder?.Node ?? _currentScanResult?.RootNode;
        if (targetNode is null)
        {
            return;
        }

        _duplicateCts?.Dispose();
        _duplicateCts = new CancellationTokenSource();
        CancellationToken ct = _duplicateCts.Token;

        IsDuplicateAnalyzing = true;
        DuplicateGroups.Clear();
        SelectedDuplicateGroup = null;
        DuplicateProgressPercentage = 0;
        DuplicateTotalWastedText = "총 낭비 용량: 계산 중...";
        DuplicateStatusMessage = $"중복 파일 분석 시작: {targetNode.FullPath}";
        NotifyDuplicateSelectionChanged();
        OnPropertyChanged(nameof(DuplicatesTabHeader));

        var progress = new Progress<DuplicateAnalysisProgress>(ApplyDuplicateProgress);

        try
        {
            DuplicateAnalysisResult result = await _duplicateDetectionService
                .FindDuplicatesAsync(targetNode, ExcludeProtectedPathsInDuplicates, progress, ct);

            DuplicateGroups.Clear();
            for (int i = 0; i < result.Groups.Count; i++)
            {
                DuplicateGroups.Add(new DuplicateGroupItemViewModel(result.Groups[i], NotifyDuplicateSelectionChanged));
            }

            SelectedDuplicateGroup = DuplicateGroups.Count > 0 ? DuplicateGroups[0] : null;
            DuplicateProgressPercentage = 100;
            UpdateDuplicateTotalsSummary();
            DuplicateStatusMessage =
                $"중복 분석 완료 ({result.Duration.TotalSeconds:0.0}초) — 보호 제외 {result.ExcludedProtectedFileCount:N0}개 · 캐시 적중 {result.CacheHitCount:N0}건 · 1단계 {result.Stage1CandidateCount:N0} → 2단계 {result.Stage2CandidateCount:N0} → 전체 해시 {result.Stage3HashedFileCount:N0} (오류 스킵 {result.SkippedErrorCount:N0}건)";

            if (result.Warnings.Count > 0)
            {
                for (int i = 0; i < result.Warnings.Count; i++)
                {
                    _allWarnings.Add(new ScanWarningItemViewModel(result.Warnings[i]));
                }

                SkippedErrorCount += result.SkippedErrorCount;
                NotifyWarningCountsChanged();
                ApplyWarningsFilter();
            }

            NotifyDuplicateSelectionChanged();
            OnPropertyChanged(nameof(DuplicatesTabHeader));
        }
        catch (OperationCanceledException)
        {
            DuplicateStatusMessage = "중복 파일 분석이 사용자에 의해 취소되었습니다.";
        }
        catch (Exception ex)
        {
            DuplicateStatusMessage = $"중복 파일 분석 실패: {ex.Message}";
        }
        finally
        {
            IsDuplicateAnalyzing = false;
            _duplicateCts?.Dispose();
            _duplicateCts = null;
        }
    }

    public async Task ApplyStaleFilterAsync()
    {
        FileNode? targetNode = SelectedFolder?.Node ?? _currentScanResult?.RootNode;
        if (targetNode is null)
        {
            return;
        }

        int ageDays = SelectedStaleAgePreset.Days;
        if (SelectedStaleAgePreset.IsCustom)
        {
            if (!int.TryParse(CustomStaleAgeDaysText, out ageDays) || ageDays < 0)
            {
                StaleFilesSummary = "사용자 지정 일수는 0 이상의 정수로 입력하세요.";
                return;
            }
        }

        _staleCts?.Cancel();
        _staleCts?.Dispose();
        _staleCts = new CancellationTokenSource();
        CancellationToken ct = _staleCts.Token;

        IsStaleAnalyzing = true;
        StaleFilesSummary = "미사용 파일 필터링 중...";

        var criteria = new StaleFileCriteria(
            MinimumAgeDays: ageDays,
            MinimumSizeBytes: SelectedStaleSizePreset.MinimumBytes,
            DateBasis: SelectedStaleDateBasis.Basis,
            IncludeSubdirectories: StaleIncludeSubdirectories,
            MaxResults: DefaultMaxStaleFiles);

        try
        {
            StaleFilesResult result = await _analysisService.FindStaleFilesAsync(targetNode, criteria, progress: null, ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            _allStaleFiles.Clear();
            for (int i = 0; i < result.Files.Count; i++)
            {
                _allStaleFiles.Add(new StaleFileItemViewModel(result.Files[i], NotifyStaleSelectionChanged));
            }

            _staleFilesCurrentPage = 1;
            RefreshStaleFilesPage();

            string basisLabel = criteria.DateBasis == StaleFileDateBasis.LastAccessTimeUtc ? "접근일" : "수정일";
            StaleFilesSummary =
                $"{targetNode.Name} 기준 ({basisLabel} {ageDays:N0}일 이상 · {ByteSizeFormatter.Format(criteria.MinimumSizeBytes)} 이상): 총 {result.TotalMatchingCount:N0}개 ({ByteSizeFormatter.Format(result.TotalMatchingBytes)})";
            OnPropertyChanged(nameof(StaleFilesTabHeader));
        }
        catch (OperationCanceledException)
        {
            StaleFilesSummary = "미사용 파일 필터가 취소되었습니다.";
        }
        catch (Exception ex)
        {
            StaleFilesSummary = $"미사용 파일 분석 실패: {ex.Message}";
        }
        finally
        {
            IsStaleAnalyzing = false;
        }
    }

    public Task DeleteSelectedLargeFilesAsync()
    {
        List<DeleteTarget> targets = _allLargeFiles
            .Where(static f => f.IsSelectedForDeletion)
            .Select(static f => new DeleteTarget(f.FullPath, f.SizeBytes))
            .ToList();

        int offPageCount = targets.Count - CurrentPageSelectedLargeFilesCount;
        string? warning = BuildCrossPageWarning(offPageCount, targets.Count);

        return ExecuteDeleteTargetsAsync(targets, extraWarningMessage: warning);
    }

    public Task DeleteSelectedDuplicateFilesAsync()
    {
        List<DeleteTarget> targets = DuplicateGroups
            .SelectMany(static g => g.Files)
            .Where(static f => f.IsSelectedForDeletion)
            .Select(static f => new DeleteTarget(f.FullPath, f.SizeBytes))
            .ToList();

        string? warning = HasAllFilesSelectedInAnyDuplicateGroup
            ? "경고: 하나 이상의 중복 그룹에서 원본을 포함한 모든 파일이 선택되었습니다. 이대로 휴지통으로 이동하면 해당 파일의 모든 사본이 이동됩니다."
            : null;

        return ExecuteDeleteTargetsAsync(targets, extraWarningMessage: warning);
    }

    public Task DeleteSelectedStaleFilesAsync()
    {
        List<DeleteTarget> targets = _allStaleFiles
            .Where(static f => f.IsSelectedForDeletion)
            .Select(static f => new DeleteTarget(f.FullPath, f.SizeBytes))
            .ToList();

        int offPageCount = targets.Count - CurrentPageSelectedStaleFilesCount;
        string? warning = BuildCrossPageWarning(offPageCount, targets.Count);

        return ExecuteDeleteTargetsAsync(targets, extraWarningMessage: warning);
    }

    public Task DeleteSelectedDrilldownFilesAsync()
    {
        List<DeleteTarget> targets = DrilldownFiles
            .Where(static f => f.IsSelectedForDeletion)
            .Select(static f => new DeleteTarget(f.FullPath, f.SizeBytes))
            .ToList();

        return ExecuteDeleteTargetsAsync(targets, extraWarningMessage: null);
    }

    public Task DeleteSelectedRecommendationsAsync()
    {
        List<CleanupRecommendationItemViewModel> selected = _filteredRecommendations
            .Where(static r => r.IsSelectedForDeletion)
            .ToList();

        List<DeleteTarget> targets = selected
            .Select(static r => new DeleteTarget(r.FullPath, r.SizeBytes))
            .ToList();

        var warningLines = new List<string>(2);
        int browserLoginCount = selected.Count(static r => r.RuleKind == CleanupRuleKind.BrowserCacheAndLoginData);
        if (browserLoginCount > 0)
        {
            warningLines.Add($"주의: 로그인·브라우저 정보 항목 {browserLoginCount:N0}개가 포함되어 있습니다. 삭제 시 웹사이트 자동 로그인·쿠키·세션 정보가 초기화될 수 있습니다.");
        }

        int offPageCount = targets.Count - CurrentPageSelectedRecommendationsCount;
        string? crossPageWarning = BuildCrossPageWarning(offPageCount, targets.Count);
        if (!string.IsNullOrEmpty(crossPageWarning))
        {
            warningLines.Add(crossPageWarning);
        }

        string? warning = warningLines.Count > 0 ? string.Join(Environment.NewLine, warningLines) : null;
        return ExecuteDeleteTargetsAsync(targets, extraWarningMessage: warning);
    }

    public void OpenPathInExplorer(string fullPath, bool isDirectory)
    {
        if (IsViewingOfflineSnapshot)
        {
            StatusMessage = "오프라인 스냅샷이라 탐색기에서 열 수 없습니다.";
            return;
        }

        if (_explorerService is null || string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        if (!_explorerService.TryOpenInExplorer(fullPath, isDirectory, out string? errorMessage) &&
            !string.IsNullOrWhiteSpace(errorMessage))
        {
            StatusMessage = errorMessage;
        }
    }

    public ExtensionFilesWindowViewModel? OpenCategoryFilesWindow(CategoryStatItemViewModel? categoryItem)
    {
        if (categoryItem is null)
        {
            return null;
        }

        return OpenExtensionFilesWindowCore(categoryItem.Category, extensionFilter: null);
    }

    public ExtensionFilesWindowViewModel? OpenExtensionFilesWindow(ExtensionStatItemViewModel? extensionItem)
    {
        if (extensionItem is null)
        {
            return null;
        }

        return OpenExtensionFilesWindowCore(categoryFilter: null, extensionItem.Extension);
    }

    public async Task RefreshRecommendationsAsync()
    {
        if (_recommendationService is null)
        {
            return;
        }

        FileNode? targetNode = _currentScanResult?.RootNode ?? SelectedFolder?.Node;
        if (targetNode is null)
        {
            RecommendationRuleSummaries.Clear();
            _allRecommendations.Clear();
            _filteredRecommendations.Clear();
            FilteredRecommendations.Clear();
            _recommendationsCurrentPage = 1;
            RecommendationsSummary = "스캔 완료 후 안전한 정리 추천 항목이 표시됩니다.";
            NotifyRecommendationsPaginationChanged();
            NotifyRecommendationsSelectionChanged();
            OnPropertyChanged(nameof(RecommendationsTabHeader));
            return;
        }

        _recommendationsCts?.Cancel();
        _recommendationsCts?.Dispose();
        _recommendationsCts = new CancellationTokenSource();
        CancellationToken ct = _recommendationsCts.Token;

        IsRecommendationsLoading = true;
        RecommendationsSummary = "규칙 기반 정리 추천 항목 분석 중...";

        try
        {
            CleanupRecommendationReport report = await _recommendationService
                .AnalyzeAsync(targetNode, referenceTimeUtc: null, maxItems: DefaultMaxRecommendations, cancellationToken: ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            RecommendationRuleSummaries.Clear();
            for (int i = 0; i < report.RuleSummaries.Count; i++)
            {
                var summaryVm = new CleanupRuleSummaryItemViewModel(report.RuleSummaries[i])
                {
                    IsSelectedFilter = SelectedRecommendationRuleFilter.HasValue &&
                                       report.RuleSummaries[i].RuleKind == SelectedRecommendationRuleFilter.Value
                };
                RecommendationRuleSummaries.Add(summaryVm);
            }

            _allRecommendations.Clear();
            for (int i = 0; i < report.Items.Count; i++)
            {
                _allRecommendations.Add(new CleanupRecommendationItemViewModel(
                    report.Items[i],
                    NotifyRecommendationsSelectionChanged));
            }

            ApplyRecommendationsFilter(resetPage: false);

            RecommendationsSummary = report.TotalRecommendedFiles == 0
                ? $"추천 정리 항목 없음 (보호 경로 {report.ExcludedProtectedFilesCount:N0}개 자동 제외)"
                : $"총 추천 {report.TotalRecommendedFiles:N0}개 · 확보 가능 {ByteSizeFormatter.Format(report.TotalReclaimableBytes)} (보호 경로 {report.ExcludedProtectedFilesCount:N0}개 자동 제외)";
        }
        catch (OperationCanceledException)
        {
            // Superseded
        }
        catch (Exception ex)
        {
            RecommendationsSummary = $"정리 추천 분석 실패: {ex.Message}";
        }
        finally
        {
            IsRecommendationsLoading = false;
        }
    }

    public async Task RefreshDeletionLogsAsync()
    {
        if (_cleanupService is null)
        {
            return;
        }

        try
        {
            IReadOnlyList<DeletionLogEntry> logs = await _cleanupService.GetDeletionLogsAsync(DefaultMaxDeletionLogs);
            DeletionLogs.Clear();

            long totalReclaimed = 0;
            int movedCount = 0;
            int blockedCount = 0;

            for (int i = 0; i < logs.Count; i++)
            {
                DeletionLogEntry entry = logs[i];
                DeletionLogs.Add(new DeletionLogItemViewModel(entry));
                if (entry.Status == DeleteItemStatus.MovedToRecycleBin)
                {
                    movedCount++;
                    totalReclaimed += entry.SizeBytes;
                }
                else if (entry.Status == DeleteItemStatus.BlockedProtectedPath)
                {
                    blockedCount++;
                }
            }

            DeletionLogsSummary = logs.Count == 0
                ? "기록된 삭제 이력이 없습니다."
                : $"최근 이력 {logs.Count:N0}건 — 휴지통 이동 {movedCount:N0}건 ({ByteSizeFormatter.Format(totalReclaimed)}), 보호 경로 차단 {blockedCount:N0}건";
            OnPropertyChanged(nameof(DeletionLogsTabHeader));
        }
        catch (Exception ex)
        {
            DeletionLogsSummary = $"삭제 이력 조회 오류: {ex.Message}";
        }
    }

    private async Task<IReadOnlyList<string>> ExecuteDeleteTargetsAsync(
        IReadOnlyList<DeleteTarget> targets,
        string? extraWarningMessage)
    {
        if (_cleanupService is null || targets.Count == 0)
        {
            return Array.Empty<string>();
        }

        // Offline safety guard: block deletion while inspecting an offline snapshot.
        if (IsViewingOfflineSnapshot)
        {
            StatusMessage = "오프라인 스냅샷을 조회 중일 때는 삭제할 수 없습니다.";
            return Array.Empty<string>();
        }

        DeletePreview preview = _cleanupService.PrepareDeletePreview(targets);
        var confirmationVm = new DeleteConfirmationViewModel(preview, extraWarningMessage);

        // Require explicit user confirmation modal before touching the Recycle Bin.
        if (_confirmDeleteDialog is null)
        {
            return Array.Empty<string>();
        }

        bool confirmed = _confirmDeleteDialog(confirmationVm);
        if (!confirmed || !confirmationVm.CanConfirm)
        {
            StatusMessage = preview.AllowedTargets.Count == 0 && preview.HasProtectedTargets
                ? $"선택한 {preview.BlockedProtectedTargets.Count}개 항목이 모두 보호 경로여서 삭제가 차단되었습니다."
                : "사용자가 휴지통 이동을 취소했습니다.";
            return Array.Empty<string>();
        }

        _deleteCts?.Dispose();
        _deleteCts = new CancellationTokenSource();
        CancellationToken ct = _deleteCts.Token;

        IsDeleting = true;
        StatusMessage = $"휴지통으로 이동 중... (0 / {targets.Count:N0})";

        var progress = new Progress<DeleteProgress>(p =>
        {
            StatusMessage = $"휴지통 이동 중... ({p.ProcessedCount:N0}/{p.TotalCount:N0}) — {p.CurrentPath}";
        });

        try
        {
            string? volumeSerial = _currentScanResult?.Volume?.VolumeSerialNumber;
            DeleteBatchResult batchResult = await _cleanupService.MoveToRecycleBinAsync(
                new DeleteRequest(targets, volumeSerial),
                progress,
                ct);

            if (batchResult.DeletedPaths.Count > 0)
            {
                ApplyDeletedPathsToUi(batchResult.DeletedPaths);
            }

            await RefreshDeletionLogsAsync();

            StatusMessage =
                $"휴지통 이동 완료 — 성공 {batchResult.SucceededCount:N0}건 ({ByteSizeFormatter.Format(batchResult.ReclaimedBytes)} 확보), 보호 차단 {batchResult.BlockedProtectedCount:N0}건, 실패 {batchResult.FailedCount:N0}건";

            return batchResult.DeletedPaths;
        }
        catch (OperationCanceledException)
        {
            await RefreshDeletionLogsAsync();
            StatusMessage = "휴지통 이동 작업이 취소되었습니다.";
            return Array.Empty<string>();
        }
        catch (Exception ex)
        {
            StatusMessage = $"휴지통 이동 실패: {ex.Message}";
            return Array.Empty<string>();
        }
        finally
        {
            IsDeleting = false;
            _deleteCts?.Dispose();
            _deleteCts = null;
        }
    }

    private void ApplyDeletedPathsToUi(IReadOnlyList<string> deletedPaths)
    {
        var deletedSet = new HashSet<string>(deletedPaths, StringComparer.OrdinalIgnoreCase);

        // 1. Update in-memory FileNode tree & refresh Folder TreeView preserving selected folder path
        if (_currentScanResult is not null)
        {
            string? previouslySelectedPath = SelectedFolder?.FullPath;
            FileNode prunedRoot = _analysisService.RemoveDeletedPaths(_currentScanResult.RootNode, deletedSet);

            _currentScanResult = new ScanResult(
                rootNode: prunedRoot,
                targetPath: _currentScanResult.TargetPath,
                volume: _currentScanResult.Volume,
                totalFiles: prunedRoot.FileCount,
                totalDirectories: prunedRoot.DirectoryCount,
                totalBytes: prunedRoot.SizeBytes,
                skippedErrorCount: _currentScanResult.SkippedErrorCount,
                skippedReparsePointCount: _currentScanResult.SkippedReparsePointCount,
                warnings: _currentScanResult.Warnings,
                startedAtUtc: _currentScanResult.StartedAtUtc,
                completedAtUtc: _currentScanResult.CompletedAtUtc);

            ScannedFilesCount = prunedRoot.FileCount;
            ScannedDirectoriesCount = prunedRoot.DirectoryCount;
            ScannedSizeText = ByteSizeFormatter.Format(prunedRoot.SizeBytes);

            string volumeSummary = _currentScanResult.Volume is not null
                ? $"{_currentScanResult.Volume.DisplayLabel} ({_currentScanResult.Volume.DriveLetter}) · {_currentScanResult.Volume.FileSystem} · SN {_currentScanResult.Volume.VolumeSerialNumber}"
                : _currentScanResult.TargetPath;
            ScannedVolumeSummary =
                $"{volumeSummary} | 총 {ByteSizeFormatter.Format(prunedRoot.SizeBytes)} · 파일 {prunedRoot.FileCount:N0}개 · 폴더 {prunedRoot.DirectoryCount:N0}개";

            RootFolders.Clear();
            var newRootItem = new FolderTreeItemViewModel(prunedRoot, prunedRoot.SizeBytes, _analysisService)
            {
                IsExpanded = true
            };
            RootFolders.Add(newRootItem);

            FolderTreeItemViewModel targetSelection = FindFolderTreeItem(newRootItem, previouslySelectedPath) ?? newRootItem;
            targetSelection.IsSelected = true;
            SelectedFolder = targetSelection;
        }

        // 2. Remove deleted items immediately from LargeFiles list (if still present)
        _allLargeFiles.RemoveAll(f => deletedSet.Contains(f.FullPath));
        RefreshLargeFilesPage();
        OnPropertyChanged(nameof(LargeFilesTabHeader));

        // 3. Remove deleted items from DuplicateGroups & drop groups with < 2 files
        for (int i = DuplicateGroups.Count - 1; i >= 0; i--)
        {
            DuplicateGroupItemViewModel group = DuplicateGroups[i];
            group.RemoveDeletedFiles(deletedSet);
            if (group.FileCount < 2)
            {
                if (ReferenceEquals(SelectedDuplicateGroup, group))
                {
                    SelectedDuplicateGroup = null;
                }

                DuplicateGroups.RemoveAt(i);
            }
        }

        if (SelectedDuplicateGroup is null && DuplicateGroups.Count > 0)
        {
            SelectedDuplicateGroup = DuplicateGroups[0];
        }

        UpdateDuplicateTotalsSummary();
        NotifyDuplicateSelectionChanged();
        OnPropertyChanged(nameof(DuplicatesTabHeader));

        // 4. Remove deleted items immediately from StaleFiles list
        _allStaleFiles.RemoveAll(f => deletedSet.Contains(f.FullPath));
        RefreshStaleFilesPage();
        OnPropertyChanged(nameof(StaleFilesTabHeader));

        // 5. Remove deleted items immediately from DrilldownFiles & Recommendations, then recompute stats
        for (int i = DrilldownFiles.Count - 1; i >= 0; i--)
        {
            if (deletedSet.Contains(DrilldownFiles[i].FullPath))
            {
                DrilldownFiles.RemoveAt(i);
            }
        }
        NotifyDrilldownSelectionChanged();

        _allRecommendations.RemoveAll(r => deletedSet.Contains(r.FullPath));
        ApplyRecommendationsFilter(resetPage: false);

        _ = RefreshExtensionStatisticsAsync();
        _ = RefreshDrilldownFilesAsync();
        if (_recommendationService is not null)
        {
            _ = RefreshRecommendationsAsync();
        }
    }

    private static FolderTreeItemViewModel? FindFolderTreeItem(FolderTreeItemViewModel root, string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return root;
        }

        if (root.FullPath.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        if (!targetPath.StartsWith(root.FullPath.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) &&
            !root.FullPath.EndsWith('\\'))
        {
            return null;
        }

        FolderTreeItemViewModel current = root;
        while (true)
        {
            current.EnsureChildrenLoaded();
            FolderTreeItemViewModel? next = null;
            for (int i = 0; i < current.Children.Count; i++)
            {
                FolderTreeItemViewModel child = current.Children[i];
                if (child.FullPath.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    current.IsExpanded = true;
                    return child;
                }

                string prefix = child.FullPath.TrimEnd('\\') + "\\";
                if (targetPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    next = child;
                    break;
                }
            }

            if (next is null)
            {
                return current;
            }

            current.IsExpanded = true;
            current = next;
        }
    }

    private void AutoSelectDuplicateCopies()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            SelectedDuplicateGroup?.SelectCopiesKeepingFirst();
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyDuplicateSelectionChanged();
    }

    private void SelectCurrentPageLargeFiles()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _allLargeFiles.Count; i++)
            {
                _allLargeFiles[i].IsSelectedForDeletion = false;
            }

            for (int i = 0; i < LargeFiles.Count; i++)
            {
                LargeFiles[i].IsSelectedForDeletion = true;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyLargeFilesSelectionChanged();
    }

    private void ToggleCurrentPageLargeFilesSelection(bool isSelected)
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < LargeFiles.Count; i++)
            {
                LargeFiles[i].IsSelectedForDeletion = isSelected;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyLargeFilesSelectionChanged();
    }

    private void SelectAllLargeFiles()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _allLargeFiles.Count; i++)
            {
                _allLargeFiles[i].IsSelectedForDeletion = true;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyLargeFilesSelectionChanged();
    }

    private void ClearLargeFilesSelection()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _allLargeFiles.Count; i++)
            {
                _allLargeFiles[i].IsSelectedForDeletion = false;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyLargeFilesSelectionChanged();
    }

    private void GoToPreviousLargeFilesPage()
    {
        if (LargeFilesCurrentPage > 1)
        {
            LargeFilesCurrentPage--;
        }
    }

    private void GoToNextLargeFilesPage()
    {
        if (LargeFilesCurrentPage < LargeFilesTotalPages)
        {
            LargeFilesCurrentPage++;
        }
    }

    private void RefreshLargeFilesPage()
    {
        int totalPages = LargeFilesTotalPages;
        if (_largeFilesCurrentPage > totalPages)
        {
            _largeFilesCurrentPage = totalPages;
        }
        else if (_largeFilesCurrentPage < 1)
        {
            _largeFilesCurrentPage = 1;
        }

        LargeFiles.Clear();
        int skip = (_largeFilesCurrentPage - 1) * _largeFilesPageSize;
        int end = Math.Min(skip + _largeFilesPageSize, _allLargeFiles.Count);
        for (int i = skip; i < end; i++)
        {
            LargeFiles.Add(_allLargeFiles[i]);
        }

        NotifyLargeFilesPaginationChanged();
        NotifyLargeFilesSelectionChanged();
    }

    private void NotifyLargeFilesPaginationChanged()
    {
        OnPropertyChanged(nameof(LargeFilesCurrentPage));
        OnPropertyChanged(nameof(LargeFilesTotalPages));
        OnPropertyChanged(nameof(LargeFilesTotalCount));
        OnPropertyChanged(nameof(LargeFilesPageSummaryText));
        PreviousLargeFilesPageCommand.RaiseCanExecuteChanged();
        NextLargeFilesPageCommand.RaiseCanExecuteChanged();
    }

    private void ClearDuplicateFilesSelection()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < DuplicateGroups.Count; i++)
            {
                for (int j = 0; j < DuplicateGroups[i].Files.Count; j++)
                {
                    DuplicateGroups[i].Files[j].IsSelectedForDeletion = false;
                }
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyDuplicateSelectionChanged();
    }

    private void SelectCurrentPageStaleFiles()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _allStaleFiles.Count; i++)
            {
                _allStaleFiles[i].IsSelectedForDeletion = false;
            }

            for (int i = 0; i < StaleFiles.Count; i++)
            {
                StaleFiles[i].IsSelectedForDeletion = true;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyStaleSelectionChanged();
    }

    private void ToggleCurrentPageStaleFilesSelection(bool isSelected)
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < StaleFiles.Count; i++)
            {
                StaleFiles[i].IsSelectedForDeletion = isSelected;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyStaleSelectionChanged();
    }

    private void SelectAllStaleFiles()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _allStaleFiles.Count; i++)
            {
                _allStaleFiles[i].IsSelectedForDeletion = true;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyStaleSelectionChanged();
    }

    private void ClearStaleFilesSelection()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _allStaleFiles.Count; i++)
            {
                _allStaleFiles[i].IsSelectedForDeletion = false;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyStaleSelectionChanged();
    }

    private void GoToPreviousStaleFilesPage()
    {
        if (StaleFilesCurrentPage > 1)
        {
            StaleFilesCurrentPage--;
        }
    }

    private void GoToNextStaleFilesPage()
    {
        if (StaleFilesCurrentPage < StaleFilesTotalPages)
        {
            StaleFilesCurrentPage++;
        }
    }

    private void RefreshStaleFilesPage()
    {
        int totalPages = StaleFilesTotalPages;
        if (_staleFilesCurrentPage > totalPages)
        {
            _staleFilesCurrentPage = totalPages;
        }
        else if (_staleFilesCurrentPage < 1)
        {
            _staleFilesCurrentPage = 1;
        }

        StaleFiles.Clear();
        int skip = (_staleFilesCurrentPage - 1) * _staleFilesPageSize;
        int end = Math.Min(skip + _staleFilesPageSize, _allStaleFiles.Count);
        for (int i = skip; i < end; i++)
        {
            StaleFiles.Add(_allStaleFiles[i]);
        }

        NotifyStaleFilesPaginationChanged();
        NotifyStaleSelectionChanged();
    }

    private void NotifyStaleFilesPaginationChanged()
    {
        OnPropertyChanged(nameof(StaleFilesCurrentPage));
        OnPropertyChanged(nameof(StaleFilesTotalPages));
        OnPropertyChanged(nameof(StaleFilesTotalCount));
        OnPropertyChanged(nameof(StaleFilesPageSummaryText));
        PreviousStaleFilesPageCommand.RaiseCanExecuteChanged();
        NextStaleFilesPageCommand.RaiseCanExecuteChanged();
    }

    private void ClearDrilldownSelection()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < DrilldownFiles.Count; i++)
            {
                DrilldownFiles[i].IsSelectedForDeletion = false;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyDrilldownSelectionChanged();
    }

    private void NotifyDrilldownSelectionChanged()
    {
        if (_isBulkUpdatingSelection)
        {
            return;
        }

        OnPropertyChanged(nameof(SelectedDrilldownFilesCount));
        OnPropertyChanged(nameof(SelectedDrilldownFilesTotalBytes));
        OnPropertyChanged(nameof(SelectedDrilldownFilesSummary));
        DeleteSelectedDrilldownFilesCommand.RaiseCanExecuteChanged();
        ClearDrilldownSelectionCommand.RaiseCanExecuteChanged();
    }

    private void NotifyLargeFilesSelectionChanged()
    {
        if (_isBulkUpdatingSelection)
        {
            return;
        }

        OnPropertyChanged(nameof(HasLargeFiles));
        OnPropertyChanged(nameof(SelectedLargeFilesCount));
        OnPropertyChanged(nameof(CurrentPageSelectedLargeFilesCount));
        OnPropertyChanged(nameof(SelectedLargeFilesTotalBytes));
        OnPropertyChanged(nameof(SelectedLargeFilesSummary));
        OnPropertyChanged(nameof(AreAllLargeFilesSelected));
        DeleteSelectedLargeFilesCommand.RaiseCanExecuteChanged();
        SelectCurrentPageLargeFilesCommand.RaiseCanExecuteChanged();
        SelectAllLargeFilesCommand.RaiseCanExecuteChanged();
        ClearLargeFilesSelectionCommand.RaiseCanExecuteChanged();
    }

    private void NotifyDuplicateSelectionChanged()
    {
        if (_isBulkUpdatingSelection)
        {
            return;
        }

        OnPropertyChanged(nameof(SelectedDuplicateFilesCount));
        OnPropertyChanged(nameof(SelectedDuplicateFilesTotalBytes));
        OnPropertyChanged(nameof(SelectedDuplicateFilesSummary));
        OnPropertyChanged(nameof(HasAllFilesSelectedInAnyDuplicateGroup));
        OnPropertyChanged(nameof(DuplicateAllSelectedWarningText));
        DeleteSelectedDuplicateFilesCommand.RaiseCanExecuteChanged();
        ClearDuplicateFilesSelectionCommand.RaiseCanExecuteChanged();
    }

    private void NotifyStaleSelectionChanged()
    {
        if (_isBulkUpdatingSelection)
        {
            return;
        }

        OnPropertyChanged(nameof(HasStaleFiles));
        OnPropertyChanged(nameof(SelectedStaleFilesCount));
        OnPropertyChanged(nameof(CurrentPageSelectedStaleFilesCount));
        OnPropertyChanged(nameof(SelectedStaleFilesTotalBytes));
        OnPropertyChanged(nameof(SelectedStaleFilesSummary));
        OnPropertyChanged(nameof(AreAllStaleFilesSelected));
        DeleteSelectedStaleFilesCommand.RaiseCanExecuteChanged();
        SelectCurrentPageStaleFilesCommand.RaiseCanExecuteChanged();
        SelectAllStaleFilesCommand.RaiseCanExecuteChanged();
        ClearStaleFilesSelectionCommand.RaiseCanExecuteChanged();
    }

    private void UpdateDuplicateTotalsSummary()
    {
        long totalWasted = DuplicateGroups.Sum(static g => g.WastedBytes);
        int totalFiles = DuplicateGroups.Sum(static g => g.FileCount);
        DuplicateTotalWastedText =
            $"총 낭비 용량: {ByteSizeFormatter.Format(totalWasted)} ({DuplicateGroups.Count:N0}개 그룹 · {totalFiles:N0}개 파일)";
    }

    private void RefreshDrivesAndCatalog()
    {
        LoadDrives();
        if (_catalogService is not null)
        {
            _ = RefreshCatalogAsync();
        }
    }

    private void BrowseFolder()
    {
        string? picked = _folderPicker?.Invoke();
        if (!string.IsNullOrWhiteSpace(picked))
        {
            CustomTargetPath = picked;
            StatusMessage = $"사용자 폴더 선택됨: {picked}";
        }
    }

    private bool CanStartScan() => !IsScanning && !IsDeleting && !string.IsNullOrWhiteSpace(ActiveTargetPath);
    private bool CanSaveCurrentSnapshot() => _catalogService is not null && _currentScanResult is not null && !IsScanning && !IsCatalogBusy && !IsDeleting;
    private bool CanLoadSelectedSnapshot() => _catalogService is not null && SelectedSnapshot is not null && !IsScanning && !IsCatalogBusy && !IsDeleting;
    private bool CanStartDuplicateAnalysis() => _duplicateDetectionService is not null && !IsDuplicateAnalyzing && !IsScanning && !IsDeleting && (SelectedFolder?.Node ?? _currentScanResult?.RootNode) is not null;
    private bool CanApplyStaleFilter() => !IsStaleAnalyzing && !IsScanning && !IsDeleting && (SelectedFolder?.Node ?? _currentScanResult?.RootNode) is not null;

    private bool CanDeleteCommon() =>
        _cleanupService is not null && !IsViewingOfflineSnapshot && !IsScanning && !IsDeleting && !IsCatalogBusy;

    private bool CanDeleteSelectedLargeFiles() => CanDeleteCommon() && SelectedLargeFilesCount > 0;
    private bool CanDeleteSelectedDuplicateFiles() => CanDeleteCommon() && SelectedDuplicateFilesCount > 0;
    private bool CanDeleteSelectedStaleFiles() => CanDeleteCommon() && SelectedStaleFilesCount > 0;
    private bool CanDeleteSelectedDrilldownFiles() => CanDeleteCommon() && SelectedDrilldownFilesCount > 0;
    private bool CanDeleteSelectedRecommendations() => CanDeleteCommon() && SelectedRecommendationsCount > 0;
    private bool CanAnalyzeRecommendations() => _recommendationService is not null && !IsRecommendationsLoading && !IsScanning && (_currentScanResult?.RootNode ?? SelectedFolder?.Node) is not null;
    private bool CanOpenExtensionFilesWindow() => (SelectedFolder?.Node ?? _currentScanResult?.RootNode) is not null;

    private bool CanOpenTargetInExplorer(object? parameter)
    {
        if (_explorerService is null)
        {
            return false;
        }

        return TryExtractExplorerTarget(parameter, out _, out _);
    }

    private void OpenTargetInExplorer(object? parameter)
    {
        if (IsViewingOfflineSnapshot)
        {
            StatusMessage = "오프라인 스냅샷이라 탐색기에서 열 수 없습니다.";
            return;
        }

        if (TryExtractExplorerTarget(parameter, out string? fullPath, out bool isDirectory) &&
            !string.IsNullOrWhiteSpace(fullPath))
        {
            OpenPathInExplorer(fullPath, isDirectory);
        }
    }

    private bool TryExtractExplorerTarget(object? parameter, out string? fullPath, out bool isDirectory)
    {
        switch (parameter)
        {
            case FolderTreeItemViewModel folder when folder.Node is not null:
                fullPath = folder.FullPath;
                isDirectory = true;
                return true;
            case LargeFileItemViewModel largeFile:
                fullPath = largeFile.FullPath;
                isDirectory = false;
                return true;
            case DuplicateFileItemViewModel dupFile:
                fullPath = dupFile.FullPath;
                isDirectory = false;
                return true;
            case StaleFileItemViewModel staleFile:
                fullPath = staleFile.FullPath;
                isDirectory = false;
                return true;
            case CleanupRecommendationItemViewModel rec:
                fullPath = rec.FullPath;
                isDirectory = false;
                return true;
            case FilteredFileItemViewModel filtered:
                fullPath = filtered.FullPath;
                isDirectory = false;
                return true;
            case string path when !string.IsNullOrWhiteSpace(path):
                fullPath = path;
                isDirectory = false;
                return true;
            default:
                fullPath = null;
                isDirectory = false;
                return false;
        }
    }

    private void OpenSelectedExtensionOrCategoryWindow()
    {
        if (SelectedExtensionStat is not null)
        {
            OpenExtensionFilesWindowCore(categoryFilter: null, SelectedExtensionStat.Extension);
        }
        else
        {
            OpenExtensionFilesWindowCore(SelectedCategoryFilter, extensionFilter: null);
        }
    }

    private ExtensionFilesWindowViewModel? OpenExtensionFilesWindowCore(
        FileCategory? categoryFilter,
        string? extensionFilter)
    {
        if ((SelectedFolder?.Node ?? _currentScanResult?.RootNode) is null)
        {
            return null;
        }

        var windowVm = new ExtensionFilesWindowViewModel(
            targetRootProvider: () => SelectedFolder?.Node ?? _currentScanResult?.RootNode,
            categoryFilter: categoryFilter,
            extensionFilter: extensionFilter,
            includeSubdirectories: ExtensionStatsIncludeSubdirectories,
            analysisService: _analysisService,
            isOfflineSnapshotProvider: () => IsViewingOfflineSnapshot,
            deleteTargetsAsync: targets => ExecuteDeleteTargetsAsync(targets, extraWarningMessage: null),
            openInExplorer: OpenPathInExplorer,
            deleteTargetsWithWarningAsync: ExecuteDeleteTargetsAsync);

        _ = windowVm.LoadAsync();
        _openExtensionFilesWindow?.Invoke(windowVm);
        return windowVm;
    }

    private void ToggleRecommendationRuleFilter(CleanupRuleSummaryItemViewModel? clickedRule)
    {
        if (clickedRule is null)
        {
            return;
        }

        SelectedRecommendationRuleFilter = SelectedRecommendationRuleFilter == clickedRule.RuleKind
            ? null
            : clickedRule.RuleKind;
    }

    private void ClearRecommendationRuleFilter()
    {
        SelectedRecommendationRuleFilter = null;
    }

    /// <summary>
    /// Selects ONLY the items on the current page of <see cref="FilteredRecommendations"/>
    /// (clearing off-page selections within the active filter) for safe 1-page-at-a-time cleanup.
    /// </summary>
    private void SelectCurrentPageRecommendations()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _filteredRecommendations.Count; i++)
            {
                _filteredRecommendations[i].IsSelectedForDeletion = false;
            }

            for (int i = 0; i < FilteredRecommendations.Count; i++)
            {
                FilteredRecommendations[i].IsSelectedForDeletion = true;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyRecommendationsSelectionChanged();
    }

    private void ToggleCurrentPageRecommendationsSelection(bool isSelected)
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < FilteredRecommendations.Count; i++)
            {
                FilteredRecommendations[i].IsSelectedForDeletion = isSelected;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyRecommendationsSelectionChanged();
    }

    /// <summary>
    /// Selects ALL pages of items matching the current rule filter in <see cref="_filteredRecommendations"/>
    /// (never checking hidden items from other rule categories).
    /// </summary>
    private void SelectAllRecommendations()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _filteredRecommendations.Count; i++)
            {
                _filteredRecommendations[i].IsSelectedForDeletion = true;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyRecommendationsSelectionChanged();
    }

    private void ClearRecommendationsSelection()
    {
        _isBulkUpdatingSelection = true;
        try
        {
            for (int i = 0; i < _filteredRecommendations.Count; i++)
            {
                _filteredRecommendations[i].IsSelectedForDeletion = false;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        NotifyRecommendationsSelectionChanged();
    }

    private void GoToPreviousRecommendationsPage()
    {
        if (RecommendationsCurrentPage > 1)
        {
            RecommendationsCurrentPage--;
        }
    }

    private void GoToNextRecommendationsPage()
    {
        if (RecommendationsCurrentPage < RecommendationsTotalPages)
        {
            RecommendationsCurrentPage++;
        }
    }

    private void ApplyRecommendationsFilter(bool resetPage = true)
    {
        for (int i = 0; i < RecommendationRuleSummaries.Count; i++)
        {
            RecommendationRuleSummaries[i].IsSelectedFilter =
                SelectedRecommendationRuleFilter.HasValue &&
                RecommendationRuleSummaries[i].RuleKind == SelectedRecommendationRuleFilter.Value;
        }

        _filteredRecommendations.Clear();
        for (int i = 0; i < _allRecommendations.Count; i++)
        {
            CleanupRecommendationItemViewModel item = _allRecommendations[i];
            if (!SelectedRecommendationRuleFilter.HasValue || item.RuleKind == SelectedRecommendationRuleFilter.Value)
            {
                _filteredRecommendations.Add(item);
            }
        }

        if (resetPage)
        {
            _recommendationsCurrentPage = 1;
        }

        RefreshRecommendationsPage();
        OnPropertyChanged(nameof(RecommendationsTabHeader));
    }

    private void RefreshRecommendationsPage()
    {
        int totalPages = RecommendationsTotalPages;
        if (_recommendationsCurrentPage > totalPages)
        {
            _recommendationsCurrentPage = totalPages;
        }
        else if (_recommendationsCurrentPage < 1)
        {
            _recommendationsCurrentPage = 1;
        }

        FilteredRecommendations.Clear();
        int skip = (_recommendationsCurrentPage - 1) * _recommendationsPageSize;
        int end = Math.Min(skip + _recommendationsPageSize, _filteredRecommendations.Count);
        for (int i = skip; i < end; i++)
        {
            FilteredRecommendations.Add(_filteredRecommendations[i]);
        }

        NotifyRecommendationsPaginationChanged();
        NotifyRecommendationsSelectionChanged();
    }

    private void NotifyRecommendationsPaginationChanged()
    {
        OnPropertyChanged(nameof(RecommendationsCurrentPage));
        OnPropertyChanged(nameof(RecommendationsTotalPages));
        OnPropertyChanged(nameof(RecommendationsTotalCount));
        OnPropertyChanged(nameof(RecommendationsPageSummaryText));
        PreviousRecommendationsPageCommand.RaiseCanExecuteChanged();
        NextRecommendationsPageCommand.RaiseCanExecuteChanged();
    }

    private void NotifyRecommendationsSelectionChanged()
    {
        if (_isBulkUpdatingSelection)
        {
            return;
        }

        OnPropertyChanged(nameof(HasFilteredRecommendations));
        OnPropertyChanged(nameof(SelectedRecommendationsCount));
        OnPropertyChanged(nameof(CurrentPageSelectedRecommendationsCount));
        OnPropertyChanged(nameof(SelectedRecommendationsTotalBytes));
        OnPropertyChanged(nameof(SelectedRecommendationsSummary));
        OnPropertyChanged(nameof(AreAllRecommendationsSelected));
        DeleteSelectedRecommendationsCommand.RaiseCanExecuteChanged();
        SelectCurrentPageRecommendationsCommand.RaiseCanExecuteChanged();
        SelectAllRecommendationsCommand.RaiseCanExecuteChanged();
        ClearRecommendationsSelectionCommand.RaiseCanExecuteChanged();
    }

    private async Task SaveScanResultToCatalogInternalAsync(ScanResult result, CancellationToken cancellationToken)
    {
        if (_catalogService is null)
        {
            return;
        }

        IsCatalogBusy = true;
        var saveProgress = new Progress<CatalogSaveProgress>(p => StatusMessage = p.Stage);
        try
        {
            SnapshotSummary saved = await _catalogService.SaveScanResultAsync(result, saveProgress, cancellationToken);
            await RefreshCatalogAsync();

            CatalogSnapshotItemViewModel? matching = SavedSnapshots.FirstOrDefault(s => s.SnapshotId == saved.SnapshotId);
            if (matching is not null)
            {
                SelectedSnapshot = matching;
            }

            StatusMessage =
                $"스캔 및 오프라인 카탈로그 저장 완료 (스냅샷 #{saved.SnapshotId}) — 파일 {result.TotalFiles:N0}개, 총 {ByteSizeFormatter.Format(result.TotalBytes)}";
        }
        finally
        {
            IsCatalogBusy = false;
        }
    }

    private void ResetProgressState(string targetPath)
    {
        _currentScanResult = null;
        StatusMessage = $"스캔 중: {targetPath}";
        CurrentScanPath = targetPath;
        ScannedFilesCount = 0;
        ScannedDirectoriesCount = 0;
        ScannedSizeText = "0 B";
        SkippedErrorCount = 0;
        SkippedReparsePointCount = 0;
        ElapsedText = "00:00";

        RootFolders.Clear();
        _allLargeFiles.Clear();
        LargeFiles.Clear();
        _largeFilesCurrentPage = 1;
        _allWarnings.Clear();
        Warnings.Clear();
        DuplicateGroups.Clear();
        SelectedDuplicateGroup = null;
        _allStaleFiles.Clear();
        StaleFiles.Clear();
        _staleFilesCurrentPage = 1;
        ExtensionCategories.Clear();
        _allExtensionStats.Clear();
        FilteredExtensionStats.Clear();
        DrilldownFiles.Clear();
        RecommendationRuleSummaries.Clear();
        _allRecommendations.Clear();
        _filteredRecommendations.Clear();
        FilteredRecommendations.Clear();
        _recommendationsCurrentPage = 1;
        SelectedRecommendationRuleFilter = null;
        SelectedCategoryFilter = null;
        SelectedExtensionStat = null;
        SelectedFolder = null;

        SelectedFolderSummary = "스캔 진행 중...";
        ScannedVolumeSummary = $"대상: {targetPath}";
        ExtensionStatsSummary = "스캔 진행 중...";
        RecommendationsSummary = "스캔 진행 중...";
        DrilldownFilterBadgeText = "스캔 완료 후 카테고리 또는 확장자를 선택하세요.";
        DuplicateTotalWastedText = "총 낭비 용량: 0 B";
        DuplicateStatusMessage = "스캔 완료 후 중복 분석을 실행할 수 있습니다.";
        StaleFilesSummary = "스캔 완료 후 미사용 파일 필터를 실행할 수 있습니다.";

        NotifyLargeFilesPaginationChanged();
        NotifyLargeFilesSelectionChanged();
        NotifyDuplicateSelectionChanged();
        NotifyStaleFilesPaginationChanged();
        NotifyStaleSelectionChanged();
        NotifyDrilldownSelectionChanged();
        NotifyWarningCountsChanged();
        ApplyWarningsFilter();
        OnPropertyChanged(nameof(LargeFilesTabHeader));
        OnPropertyChanged(nameof(DuplicatesTabHeader));
        OnPropertyChanged(nameof(StaleFilesTabHeader));
        OnPropertyChanged(nameof(ExtensionStatsTabHeader));
        OnPropertyChanged(nameof(RecommendationsTabHeader));
        NotifyRecommendationsPaginationChanged();
        NotifyRecommendationsSelectionChanged();
        RaiseAllCommandStates();
    }

    private void ApplyProgress(ScanProgress update)
    {
        ScannedFilesCount = update.ScannedFilesCount;
        ScannedDirectoriesCount = update.ScannedDirectoriesCount;
        ScannedSizeText = ByteSizeFormatter.Format(update.ScannedBytes);
        CurrentScanPath = update.CurrentPath;
        SkippedErrorCount = update.SkippedErrorCount;
        SkippedReparsePointCount = update.SkippedReparsePointCount;
        ElapsedText = FormatElapsed(update.Elapsed);
    }

    private void ApplyDuplicateProgress(DuplicateAnalysisProgress update)
    {
        DuplicateProgressPercentage = update.Percentage;
        string stageLabel = update.Stage switch
        {
            DuplicateDetectionStage.SizeGrouping => "1단계: 파일 크기 그룹화",
            DuplicateDetectionStage.PartialHashing => "2단계: 부분 SHA-256 (앞/뒤 4KB)",
            DuplicateDetectionStage.FullHashing => "3단계: 전체 SHA-256 확정",
            _ => "완료"
        };

        DuplicateStatusMessage =
            $"{stageLabel} ({update.ProcessedCount:N0}/{update.TotalCount:N0}) · 캐시 적중 {update.CacheHitCount:N0}건 · 보호 제외 {update.ExcludedProtectedFileCount:N0}개 · 오류 스킵 {update.SkippedErrorCount:N0}건 — {update.CurrentPath}";
    }

    private void ApplyScanResult(ScanResult result, bool isOfflineSnapshot)
    {
        _currentScanResult = result;
        IsViewingOfflineSnapshot = isOfflineSnapshot;

        ScannedFilesCount = result.TotalFiles;
        ScannedDirectoriesCount = result.TotalDirectories;
        ScannedSizeText = ByteSizeFormatter.Format(result.TotalBytes);
        CurrentScanPath = result.TargetPath;
        SkippedErrorCount = result.SkippedErrorCount;
        SkippedReparsePointCount = result.SkippedReparsePointCount;
        ElapsedText = FormatElapsed(result.Duration);

        string modePrefix = isOfflineSnapshot ? "[오프라인 스냅샷] " : string.Empty;
        string volumeSummary = result.Volume is not null
            ? $"{modePrefix}{result.Volume.DisplayLabel} ({result.Volume.DriveLetter}) · {result.Volume.FileSystem} · SN {result.Volume.VolumeSerialNumber}"
            : $"{modePrefix}{result.TargetPath}";

        ScannedVolumeSummary =
            $"{volumeSummary} | 총 {ByteSizeFormatter.Format(result.TotalBytes)} · 파일 {result.TotalFiles:N0}개 · 폴더 {result.TotalDirectories:N0}개";

        _allWarnings.Clear();
        for (int i = 0; i < result.Warnings.Count; i++)
        {
            _allWarnings.Add(new ScanWarningItemViewModel(result.Warnings[i]));
        }
        NotifyWarningCountsChanged();
        ApplyWarningsFilter();

        DuplicateGroups.Clear();
        SelectedDuplicateGroup = null;
        DuplicateProgressPercentage = 0;
        DuplicateTotalWastedText = "총 낭비 용량: 0 B";
        DuplicateStatusMessage = isOfflineSnapshot
            ? "오프라인 볼륨은 실제 파일 접근이 불가하므로 연결된 상태에서 중복 분석을 실행하세요."
            : "중복 분석 시작 버튼을 눌러 3단계 SHA-256 중복 탐지를 실행하세요.";
        NotifyDuplicateSelectionChanged();
        OnPropertyChanged(nameof(DuplicatesTabHeader));

        _allStaleFiles.Clear();
        StaleFiles.Clear();
        _staleFilesCurrentPage = 1;
        StaleFilesSummary = "필터 적용 버튼을 눌러 미사용 파일을 조회하세요.";
        NotifyStaleFilesPaginationChanged();
        NotifyStaleSelectionChanged();
        OnPropertyChanged(nameof(StaleFilesTabHeader));

        RootFolders.Clear();
        var rootItem = new FolderTreeItemViewModel(result.RootNode, result.RootNode.SizeBytes, _analysisService)
        {
            IsExpanded = true,
            IsSelected = true
        };
        RootFolders.Add(rootItem);
        SelectedFolder = rootItem;

        if (_recommendationService is not null)
        {
            _ = RefreshRecommendationsAsync();
        }

        StatusMessage =
            $"스캔 완료 ({result.Duration.TotalSeconds:0.0}초) — 파일 {result.TotalFiles:N0}개, 오류 스킵 {result.SkippedErrorCount:N0}건, 링크 스킵 {result.SkippedReparsePointCount:N0}건";

        RaiseAllCommandStates();
    }

    private async Task RefreshLargeFilesAsync()
    {
        _largeFilesCts?.Cancel();
        _largeFilesCts?.Dispose();
        _largeFilesCts = new CancellationTokenSource();
        CancellationToken ct = _largeFilesCts.Token;

        FolderTreeItemViewModel? folder = SelectedFolder;
        if (folder is null || folder.Node is null)
        {
            _allLargeFiles.Clear();
            LargeFiles.Clear();
            _largeFilesCurrentPage = 1;
            SelectedFolderSummary = "폴더를 선택하면 대용량 파일 목록이 표시됩니다.";
            NotifyLargeFilesPaginationChanged();
            NotifyLargeFilesSelectionChanged();
            OnPropertyChanged(nameof(LargeFilesTabHeader));
            return;
        }

        bool includeSubdirectories = IncludeSubdirectoriesInLargeFiles;
        FileNode node = folder.Node;

        SelectedFolderSummary =
            $"{node.FullPath} — 누적 {ByteSizeFormatter.Format(node.SizeBytes)} · 파일 {node.FileCount:N0}개 · 하위 폴더 {node.DirectoryCount:N0}개";

        IReadOnlyList<LargeFileEntry> entries;
        if (node.FileCount > 5_000)
        {
            entries = await Task.Run(
                () => _analysisService.GetLargeFiles(node, DefaultMaxLargeFiles, includeSubdirectories),
                ct);
        }
        else
        {
            entries = _analysisService.GetLargeFiles(node, DefaultMaxLargeFiles, includeSubdirectories);
        }

        if (ct.IsCancellationRequested)
        {
            return;
        }

        _allLargeFiles.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            _allLargeFiles.Add(new LargeFileItemViewModel(entries[i], NotifyLargeFilesSelectionChanged));
        }

        _largeFilesCurrentPage = 1;
        RefreshLargeFilesPage();
        OnPropertyChanged(nameof(LargeFilesTabHeader));
    }

    public async Task RefreshExtensionStatisticsAsync()
    {
        _extensionStatsCts?.Cancel();
        _extensionStatsCts?.Dispose();
        _extensionStatsCts = new CancellationTokenSource();
        CancellationToken ct = _extensionStatsCts.Token;

        FolderTreeItemViewModel? folder = SelectedFolder;
        if (folder is null || folder.Node is null)
        {
            ExtensionCategories.Clear();
            _allExtensionStats.Clear();
            FilteredExtensionStats.Clear();
            SelectedCategoryFilter = null;
            ExtensionStatsSummary = "폴더를 선택하면 확장자·카테고리 통계가 표시됩니다.";
            OnPropertyChanged(nameof(ExtensionStatsTabHeader));
            return;
        }

        FileNode node = folder.Node;
        bool includeSubdirectories = ExtensionStatsIncludeSubdirectories;

        try
        {
            ExtensionStatisticsReport report = await _analysisService.AnalyzeExtensionsAsync(
                node,
                includeSubdirectories,
                ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            ExtensionCategories.Clear();
            for (int i = 0; i < report.Categories.Count; i++)
            {
                var catVm = new CategoryStatItemViewModel(report.Categories[i])
                {
                    IsSelectedFilter = SelectedCategoryFilter.HasValue &&
                                       report.Categories[i].Category == SelectedCategoryFilter.Value
                };
                ExtensionCategories.Add(catVm);
            }

            // Clear stale category filter if that category no longer exists after deletion/navigation
            if (SelectedCategoryFilter.HasValue &&
                !ExtensionCategories.Any(c => c.Category == SelectedCategoryFilter.Value))
            {
                _selectedCategoryFilter = null;
                OnPropertyChanged(nameof(SelectedCategoryFilter));
                OnPropertyChanged(nameof(HasExtensionCategoryFilter));
                ClearCategoryFilterCommand.RaiseCanExecuteChanged();
            }

            _allExtensionStats.Clear();
            for (int i = 0; i < report.Extensions.Count; i++)
            {
                _allExtensionStats.Add(new ExtensionStatItemViewModel(report.Extensions[i]));
            }

            if (_selectedExtensionStat is not null)
            {
                string previousExt = _selectedExtensionStat.Extension;
                _selectedExtensionStat = _allExtensionStats.FirstOrDefault(
                    e => e.Extension.Equals(previousExt, StringComparison.OrdinalIgnoreCase));
                OnPropertyChanged(nameof(SelectedExtensionStat));
                OnPropertyChanged(nameof(HasExtensionCategoryFilter));
                OnPropertyChanged(nameof(HasActiveDrilldownFilter));
                ClearCategoryFilterCommand.RaiseCanExecuteChanged();
            }

            ApplyExtensionCategoryFilter();

            string scopeText = includeSubdirectories ? "하위 폴더 포함" : "현재 폴더만";
            string filterText = SelectedCategoryFilter.HasValue
                ? $" · 필터: {FileCategoryVisualMetadata.GetDisplayName(SelectedCategoryFilter.Value)}"
                : " · 전체 카테고리";

            ExtensionStatsSummary =
                $"{node.Name} ({scopeText}) — 파일 {report.TotalFiles:N0}개 · 총 {ByteSizeFormatter.Format(report.TotalBytes)} · 확장자 {report.Extensions.Count:N0}종{filterText}";
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer folder selection or toggle
        }
    }

    private void ToggleCategoryFilter(CategoryStatItemViewModel? clickedCategory)
    {
        if (clickedCategory is null)
        {
            return;
        }

        // Switching category filter clears specific extension selection so drilldown focuses on the category
        _selectedExtensionStat = null;
        OnPropertyChanged(nameof(SelectedExtensionStat));

        FileCategory? nextFilter = SelectedCategoryFilter == clickedCategory.Category
            ? null
            : clickedCategory.Category;

        SelectedCategoryFilter = nextFilter;

        UpdateExtensionStatsSummaryFilterSuffix();
        _ = RefreshDrilldownFilesAsync();

        // Single-clicking a category card immediately opens/updates the standalone filtered file window
        if (nextFilter.HasValue && _openExtensionFilesWindow is not null)
        {
            OpenExtensionFilesWindowCore(nextFilter.Value, extensionFilter: null);
        }
    }

    private void ClearCategoryFilter()
    {
        _selectedExtensionStat = null;
        OnPropertyChanged(nameof(SelectedExtensionStat));
        SelectedCategoryFilter = null;
        UpdateExtensionStatsSummaryFilterSuffix();
        _ = RefreshDrilldownFilesAsync();
    }

    public async Task RefreshDrilldownFilesAsync()
    {
        _drilldownCts?.Cancel();
        _drilldownCts?.Dispose();
        _drilldownCts = new CancellationTokenSource();
        CancellationToken ct = _drilldownCts.Token;

        FolderTreeItemViewModel? folder = SelectedFolder;
        if (folder is null || folder.Node is null)
        {
            DrilldownFiles.Clear();
            DrilldownFilterBadgeText = "폴더를 선택하면 드릴다운 파일 목록을 볼 수 있습니다.";
            NotifyDrilldownSelectionChanged();
            return;
        }

        string? extFilter = SelectedExtensionStat?.Extension;
        FileCategory? categoryFilter = extFilter is null ? SelectedCategoryFilter : null;

        if (!categoryFilter.HasValue && string.IsNullOrWhiteSpace(extFilter))
        {
            DrilldownFiles.Clear();
            DrilldownFilterBadgeText = "카테고리 카드 또는 확장자 행을 클릭하면 해당 파일 목록이 표시됩니다.";
            NotifyDrilldownSelectionChanged();
            return;
        }

        IsDrilldownLoading = true;
        DrilldownFilterBadgeText = "해당 조건의 대용량 파일 목록을 불러오는 중...";

        try
        {
            FilteredFilesResult result = await _analysisService.GetFilesByFilterAsync(
                targetRoot: folder.Node,
                category: categoryFilter,
                extension: extFilter,
                includeSubdirectories: ExtensionStatsIncludeSubdirectories,
                maxCount: SelectedDrilldownLimit,
                cancellationToken: ct);

            if (ct.IsCancellationRequested)
            {
                return;
            }

            DrilldownFiles.Clear();
            for (int i = 0; i < result.Files.Count; i++)
            {
                DrilldownFiles.Add(new FilteredFileItemViewModel(result.Files[i], NotifyDrilldownSelectionChanged));
            }

            string filterLabel = extFilter is not null
                ? $"확장자: {extFilter}"
                : $"카테고리: {FileCategoryVisualMetadata.GetDisplayName(categoryFilter!.Value)}";

            DrilldownFilterBadgeText = result.TotalMatchingCount == 0
                ? $"{filterLabel} — 일치하는 파일 없음"
                : $"{filterLabel} — 전체 {result.TotalMatchingCount:N0}개 중 용량 상위 {result.Files.Count:N0}개 표시 (합계 {ByteSizeFormatter.Format(result.TotalMatchingBytes)})";

            NotifyDrilldownSelectionChanged();
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer selection
        }
        finally
        {
            IsDrilldownLoading = false;
        }
    }

    private void ShowAllWarningTypes()
    {
        _showAccessDeniedWarnings = true;
        _showReparsePointWarnings = true;
        _showPathOrIoWarnings = true;
        OnPropertyChanged(nameof(ShowAccessDeniedWarnings));
        OnPropertyChanged(nameof(ShowReparsePointWarnings));
        OnPropertyChanged(nameof(ShowPathOrIoWarnings));
        HideReparsePointWarningsCommand.RaiseCanExecuteChanged();
        ApplyWarningsFilter();
    }

    private void ShowAccessDeniedOnly()
    {
        _showAccessDeniedWarnings = true;
        _showReparsePointWarnings = false;
        _showPathOrIoWarnings = false;
        OnPropertyChanged(nameof(ShowAccessDeniedWarnings));
        OnPropertyChanged(nameof(ShowReparsePointWarnings));
        OnPropertyChanged(nameof(ShowPathOrIoWarnings));
        HideReparsePointWarningsCommand.RaiseCanExecuteChanged();
        ApplyWarningsFilter();
    }

    private void NotifyWarningCountsChanged()
    {
        OnPropertyChanged(nameof(TotalWarningsCount));
        OnPropertyChanged(nameof(AccessDeniedWarningsCount));
        OnPropertyChanged(nameof(ReparsePointWarningsCount));
        OnPropertyChanged(nameof(PathOrIoWarningsCount));
        OnPropertyChanged(nameof(AllWarningsFilterLabel));
        OnPropertyChanged(nameof(AccessDeniedFilterLabel));
        OnPropertyChanged(nameof(ReparsePointFilterLabel));
        OnPropertyChanged(nameof(PathOrIoFilterLabel));
    }

    private void ApplyWarningsFilter()
    {
        string search = WarningSearchText?.Trim() ?? string.Empty;
        bool hasSearch = search.Length > 0;

        Warnings.Clear();
        for (int i = 0; i < _allWarnings.Count; i++)
        {
            ScanWarningItemViewModel item = _allWarnings[i];
            if (!IsWarningReasonVisible(item.Reason))
            {
                continue;
            }

            if (hasSearch &&
                !item.Path.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !item.Message.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Warnings.Add(item);
        }

        OnPropertyChanged(nameof(WarningsFilterSummary));
        OnPropertyChanged(nameof(WarningsTabHeader));
    }

    private bool IsWarningReasonVisible(ScanSkipReason reason) => reason switch
    {
        ScanSkipReason.AccessDenied => ShowAccessDeniedWarnings,
        ScanSkipReason.ReparsePoint => ShowReparsePointWarnings,
        _ => ShowPathOrIoWarnings
    };

    private void ApplyExtensionCategoryFilter()
    {
        for (int i = 0; i < ExtensionCategories.Count; i++)
        {
            ExtensionCategories[i].IsSelectedFilter =
                SelectedCategoryFilter.HasValue &&
                ExtensionCategories[i].Category == SelectedCategoryFilter.Value;
        }

        FilteredExtensionStats.Clear();
        for (int i = 0; i < _allExtensionStats.Count; i++)
        {
            ExtensionStatItemViewModel item = _allExtensionStats[i];
            if (!SelectedCategoryFilter.HasValue || item.Category == SelectedCategoryFilter.Value)
            {
                FilteredExtensionStats.Add(item);
            }
        }

        OnPropertyChanged(nameof(ExtensionStatsTabHeader));
    }

    private void UpdateExtensionStatsSummaryFilterSuffix()
    {
        if (SelectedFolder?.Node is null)
        {
            return;
        }

        long totalFiles = ExtensionCategories.Sum(static c => c.FileCount);
        long totalBytes = ExtensionCategories.Sum(static c => c.TotalBytes);
        string scopeText = ExtensionStatsIncludeSubdirectories ? "하위 폴더 포함" : "현재 폴더만";
        string filterText = SelectedCategoryFilter.HasValue
            ? $" · 필터: {FileCategoryVisualMetadata.GetDisplayName(SelectedCategoryFilter.Value)} (다시 클릭 시 해제)"
            : " · 전체 카테고리";

        ExtensionStatsSummary =
            $"{SelectedFolder.Node.Name} ({scopeText}) — 파일 {totalFiles:N0}개 · 총 {ByteSizeFormatter.Format(totalBytes)} · 확장자 {_allExtensionStats.Count:N0}종{filterText}";
    }

    private void RaiseAllCommandStates()
    {
        RefreshDrivesCommand.RaiseCanExecuteChanged();
        BrowseFolderCommand.RaiseCanExecuteChanged();
        StartScanCommand.RaiseCanExecuteChanged();
        CancelScanCommand.RaiseCanExecuteChanged();
        RestartAsAdminCommand.RaiseCanExecuteChanged();
        RefreshCatalogCommand.RaiseCanExecuteChanged();
        SaveCurrentSnapshotCommand.RaiseCanExecuteChanged();
        LoadSelectedSnapshotCommand.RaiseCanExecuteChanged();
        SearchCatalogCommand.RaiseCanExecuteChanged();
        StartDuplicateAnalysisCommand.RaiseCanExecuteChanged();
        CancelDuplicateAnalysisCommand.RaiseCanExecuteChanged();
        AutoSelectDuplicateCopiesCommand.RaiseCanExecuteChanged();
        ApplyStaleFilterCommand.RaiseCanExecuteChanged();
        DeleteSelectedLargeFilesCommand.RaiseCanExecuteChanged();
        SelectCurrentPageLargeFilesCommand.RaiseCanExecuteChanged();
        SelectAllLargeFilesCommand.RaiseCanExecuteChanged();
        ClearLargeFilesSelectionCommand.RaiseCanExecuteChanged();
        PreviousLargeFilesPageCommand.RaiseCanExecuteChanged();
        NextLargeFilesPageCommand.RaiseCanExecuteChanged();
        DeleteSelectedDuplicateFilesCommand.RaiseCanExecuteChanged();
        ClearDuplicateFilesSelectionCommand.RaiseCanExecuteChanged();
        DeleteSelectedStaleFilesCommand.RaiseCanExecuteChanged();
        SelectCurrentPageStaleFilesCommand.RaiseCanExecuteChanged();
        SelectAllStaleFilesCommand.RaiseCanExecuteChanged();
        ClearStaleFilesSelectionCommand.RaiseCanExecuteChanged();
        PreviousStaleFilesPageCommand.RaiseCanExecuteChanged();
        NextStaleFilesPageCommand.RaiseCanExecuteChanged();
        DeleteSelectedDrilldownFilesCommand.RaiseCanExecuteChanged();
        ClearDrilldownSelectionCommand.RaiseCanExecuteChanged();
        RefreshDeletionLogsCommand.RaiseCanExecuteChanged();
        OpenInExplorerCommand.RaiseCanExecuteChanged();
        OpenExtensionFilesWindowCommand.RaiseCanExecuteChanged();
        AnalyzeRecommendationsCommand.RaiseCanExecuteChanged();
        DeleteSelectedRecommendationsCommand.RaiseCanExecuteChanged();
        SelectCurrentPageRecommendationsCommand.RaiseCanExecuteChanged();
        SelectAllRecommendationsCommand.RaiseCanExecuteChanged();
        ClearRecommendationsSelectionCommand.RaiseCanExecuteChanged();
        PreviousRecommendationsPageCommand.RaiseCanExecuteChanged();
        NextRecommendationsPageCommand.RaiseCanExecuteChanged();
    }

    private static int ComputeTotalPages(int totalCount, int pageSize) =>
        Math.Max(1, (int)Math.Ceiling((double)totalCount / Math.Max(1, pageSize)));

    private static string FormatPageSummary(int currentPage, int totalPages, int pageSize, int totalCount)
    {
        if (totalCount == 0)
        {
            return "1 / 1 페이지 (0개)";
        }

        int start = ((currentPage - 1) * pageSize) + 1;
        int end = Math.Min(currentPage * pageSize, totalCount);
        return $"{currentPage:N0} / {totalPages:N0} 페이지 ({start:N0}~{end:N0} / 총 {totalCount:N0}개)";
    }

    private static string FormatSelectionSummary(
        int selectedCount,
        int currentPageSelectedCount,
        int totalFilteredCount,
        int totalPages,
        long selectedTotalBytes)
    {
        string baseText = $"선택: {selectedCount:N0}개 ({ByteSizeFormatter.Format(selectedTotalBytes)})";
        if (selectedCount == 0 || totalPages <= 1)
        {
            return baseText;
        }

        if (selectedCount == totalFilteredCount)
        {
            return $"{baseText} · 전체 {totalPages:N0}페이지";
        }

        return selectedCount != currentPageSelectedCount
            ? $"{baseText} · 현재 페이지 {currentPageSelectedCount:N0}개"
            : baseText;
    }

    private static string? BuildCrossPageWarning(int offPageSelectedCount, int totalSelectedCount) =>
        offPageSelectedCount > 0
            ? $"안내: 현재 화면(1페이지) 외 다른 페이지에서 선택된 항목 {offPageSelectedCount:N0}개가 함께 포함되어 총 {totalSelectedCount:N0}개 항목을 한 번에 휴지통으로 이동합니다."
            : null;

    private static string FormatElapsed(TimeSpan elapsed) =>
        elapsed.TotalHours >= 1.0
            ? elapsed.ToString(@"hh\:mm\:ss")
            : elapsed.ToString(@"mm\:ss");
}
