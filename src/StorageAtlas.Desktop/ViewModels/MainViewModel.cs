using System.Collections.ObjectModel;
using StorageAtlas.Application.Models;
using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

/// <summary>
/// Main read-only MVVM ViewModel coordinating drive selection, asynchronous scanning,
/// size-ordered folder tree inspection, and large-file analysis.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private const int DefaultMaxLargeFiles = 250;

    private readonly IStorageScanService _scanService;
    private readonly IStorageAnalysisService _analysisService;
    private readonly Func<string?>? _folderPicker;

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _largeFilesCts;

    private DriveItemViewModel? _selectedDrive;
    private string? _customTargetPath;
    private FolderTreeItemViewModel? _selectedFolder;
    private bool _isScanning;
    private bool _includeSubdirectoriesInLargeFiles = true;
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

    public MainViewModel(
        IStorageScanService scanService,
        IStorageAnalysisService analysisService,
        Func<string?>? folderPicker = null)
    {
        _scanService = scanService ?? throw new ArgumentNullException(nameof(scanService));
        _analysisService = analysisService ?? throw new ArgumentNullException(nameof(analysisService));
        _folderPicker = folderPicker;

        Drives = [];
        RootFolders = [];
        LargeFiles = [];
        Warnings = [];

        RefreshDrivesCommand = new RelayCommand(LoadDrives, () => !IsScanning);
        BrowseFolderCommand = new RelayCommand(BrowseFolder, () => !IsScanning && _folderPicker is not null);
        StartScanCommand = new AsyncRelayCommand(StartScanAsync, CanStartScan);
        CancelScanCommand = new RelayCommand(CancelScan, () => IsScanning);
    }

    public ObservableCollection<DriveItemViewModel> Drives { get; }
    public ObservableCollection<FolderTreeItemViewModel> RootFolders { get; }
    public ObservableCollection<LargeFileItemViewModel> LargeFiles { get; }
    public ObservableCollection<ScanWarningItemViewModel> Warnings { get; }

    public RelayCommand RefreshDrivesCommand { get; }
    public RelayCommand BrowseFolderCommand { get; }
    public AsyncRelayCommand StartScanCommand { get; }
    public RelayCommand CancelScanCommand { get; }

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
                RefreshDrivesCommand.RaiseCanExecuteChanged();
                BrowseFolderCommand.RaiseCanExecuteChanged();
                StartScanCommand.RaiseCanExecuteChanged();
                CancelScanCommand.RaiseCanExecuteChanged();
            }
        }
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

    public string WarningsTabHeader => $"스킵/경고 로그 ({Warnings.Count:N0})";
    public string LargeFilesTabHeader => $"대용량 파일 ({LargeFiles.Count:N0})";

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
        StatusMessage = $"연결된 드라이브 {Drives.Count}개를 조회했습니다. (읽기 전용 모드)";
    }

    public void CancelScan()
    {
        if (_scanCts is not null && !_scanCts.IsCancellationRequested)
        {
            StatusMessage = "스캔 취소를 요청하는 중...";
            _scanCts.Cancel();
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

    private bool CanStartScan() => !IsScanning && !string.IsNullOrWhiteSpace(ActiveTargetPath);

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
        ResetProgressState(targetPath);

        var progress = new Progress<ScanProgress>(ApplyProgress);

        try
        {
            ScanResult result = string.IsNullOrWhiteSpace(CustomTargetPath) && SelectedDrive is not null
                ? await _scanService.ScanVolumeAsync(SelectedDrive.Volume, progress, ScanOptions.Default, cancellationToken)
                : await _scanService.ScanPathAsync(targetPath, progress, ScanOptions.Default, cancellationToken);

            ApplyScanResult(result);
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

    private void ResetProgressState(string targetPath)
    {
        StatusMessage = $"스캔 중: {targetPath}";
        CurrentScanPath = targetPath;
        ScannedFilesCount = 0;
        ScannedDirectoriesCount = 0;
        ScannedSizeText = "0 B";
        SkippedErrorCount = 0;
        SkippedReparsePointCount = 0;
        ElapsedText = "00:00";

        RootFolders.Clear();
        LargeFiles.Clear();
        Warnings.Clear();
        SelectedFolder = null;
        SelectedFolderSummary = "스캔 진행 중...";
        ScannedVolumeSummary = $"대상: {targetPath}";
        OnPropertyChanged(nameof(WarningsTabHeader));
        OnPropertyChanged(nameof(LargeFilesTabHeader));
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

    private void ApplyScanResult(ScanResult result)
    {
        ScannedFilesCount = result.TotalFiles;
        ScannedDirectoriesCount = result.TotalDirectories;
        ScannedSizeText = ByteSizeFormatter.Format(result.TotalBytes);
        CurrentScanPath = result.TargetPath;
        SkippedErrorCount = result.SkippedErrorCount;
        SkippedReparsePointCount = result.SkippedReparsePointCount;
        ElapsedText = FormatElapsed(result.Duration);

        string volumeSummary = result.Volume is not null
            ? $"{result.Volume.DisplayLabel} ({result.Volume.DriveLetter}) · {result.Volume.FileSystem} · SN {result.Volume.VolumeSerialNumber}"
            : result.TargetPath;

        ScannedVolumeSummary =
            $"{volumeSummary} | 총 {ByteSizeFormatter.Format(result.TotalBytes)} · 파일 {result.TotalFiles:N0}개 · 폴더 {result.TotalDirectories:N0}개";

        Warnings.Clear();
        for (int i = 0; i < result.Warnings.Count; i++)
        {
            Warnings.Add(new ScanWarningItemViewModel(result.Warnings[i]));
        }
        OnPropertyChanged(nameof(WarningsTabHeader));

        RootFolders.Clear();
        var rootItem = new FolderTreeItemViewModel(result.RootNode, result.RootNode.SizeBytes, _analysisService)
        {
            IsExpanded = true,
            IsSelected = true
        };
        RootFolders.Add(rootItem);
        SelectedFolder = rootItem;

        StatusMessage =
            $"스캔 완료 ({result.Duration.TotalSeconds:0.0}초) — 파일 {result.TotalFiles:N0}개, 오류 스킵 {result.SkippedErrorCount:N0}건, 링크 스킵 {result.SkippedReparsePointCount:N0}건";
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
            LargeFiles.Clear();
            SelectedFolderSummary = "폴더를 선택하면 대용량 파일 목록이 표시됩니다.";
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

        LargeFiles.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            LargeFiles.Add(new LargeFileItemViewModel(entries[i]));
        }

        OnPropertyChanged(nameof(LargeFilesTabHeader));
    }

    private static string FormatElapsed(TimeSpan elapsed) =>
        elapsed.TotalHours >= 1.0
            ? elapsed.ToString(@"hh\:mm\:ss")
            : elapsed.ToString(@"mm\:ss");
}
