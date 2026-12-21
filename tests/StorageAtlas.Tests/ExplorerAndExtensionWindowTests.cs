using System.IO;
using Microsoft.Data.Sqlite;
using StorageAtlas.Application.Models;
using StorageAtlas.Application.Services;
using StorageAtlas.Desktop.ViewModels;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;
using StorageAtlas.Infrastructure.Catalog;
using StorageAtlas.Infrastructure.Shell;

namespace StorageAtlas.Tests;

public sealed class ExplorerAndExtensionWindowTests : IDisposable
{
    private readonly string _workspaceRoot;
    private readonly string _dbPath;

    public ExplorerAndExtensionWindowTests()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            $"StorageAtlas_Phase5Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
        _dbPath = Path.Combine(_workspaceRoot, "catalog.db");
    }

    [Fact]
    public async Task MainViewModel_OpenInExplorerCommand_OpensFilesAndFolders_AndBlocksOfflineSnapshot()
    {
        var volume = CreateVolume(@"Z:\", "Z:", "EXPL-1111");
        var videoFile = CreateFile("movie.mp4", @"Z:\Media\movie.mp4", 50_000, ".mp4", DateTime.UtcNow);
        var mediaDir = CreateDir("Media", @"Z:\Media", [videoFile]);
        var rootNode = CreateDir(@"Z:\", @"Z:\", [mediaDir]);
        var scanResult = CreateScanResult(rootNode, volume);

        var fakeExplorer = new FakeExplorerService();
        var viewModel = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            catalogService: new FakeCatalogService(scanResult, isOnline: false),
            explorerService: fakeExplorer);

        viewModel.LoadDrives();
        await viewModel.StartScanAsync();

        // 1. Open folder from TreeView
        Assert.True(viewModel.OpenInExplorerCommand.CanExecute(viewModel.SelectedFolder));
        viewModel.OpenInExplorerCommand.Execute(viewModel.SelectedFolder);
        Assert.Single(fakeExplorer.Calls);
        Assert.Equal((@"Z:\", true), fakeExplorer.Calls[0]);

        // 2. Open file from LargeFiles tab
        LargeFileItemViewModel fileItem = Assert.Single(viewModel.LargeFiles);
        viewModel.OpenInExplorerCommand.Execute(fileItem);
        Assert.Equal(2, fakeExplorer.Calls.Count);
        Assert.Equal((@"Z:\Media\movie.mp4", false), fakeExplorer.Calls[1]);

        // 3. Offline snapshot blocks explorer launch and reports status message
        await viewModel.RefreshCatalogAsync();
        await viewModel.LoadSelectedSnapshotAsync();
        Assert.True(viewModel.IsViewingOfflineSnapshot);

        viewModel.OpenInExplorerCommand.Execute(fileItem);
        Assert.Equal(2, fakeExplorer.Calls.Count); // Not invoked again
        Assert.Contains("오프라인 스냅샷", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ExtensionFilesWindowViewModel_LoadsSearchesOpensExplorerAndSyncsMainWindowAfterDelete()
    {
        var volume = CreateVolume(@"Z:\", "Z:", "WIN5-2026");
        var bigMp4 = CreateFile("alpha_big.mp4", @"Z:\Clips\alpha_big.mp4", 20_000, ".mp4", DateTime.UtcNow);
        var smallMp4 = CreateFile("beta_small.mp4", @"Z:\Clips\beta_small.mp4", 5_000, ".mp4", DateTime.UtcNow);
        var docFile = CreateFile("notes.pdf", @"Z:\Docs\notes.pdf", 2_000, ".pdf", DateTime.UtcNow);
        var clipsDir = CreateDir("Clips", @"Z:\Clips", [bigMp4, smallMp4]);
        var docsDir = CreateDir("Docs", @"Z:\Docs", [docFile]);
        var rootNode = CreateDir(@"Z:\", @"Z:\", [clipsDir, docsDir]);
        var scanResult = CreateScanResult(rootNode, volume);

        var logRepo = new SqliteDeletionLogRepository(new SqliteCatalogOptions { DatabasePath = _dbPath, UseConnectionPooling = false });
        var cleanupService = new StorageCleanupService(new FakeFileDeleter(), new ProtectedPathPolicy(), logRepo);
        var fakeExplorer = new FakeExplorerService();
        ExtensionFilesWindowViewModel? openedWindowVm = null;

        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            cleanupService: cleanupService,
            confirmDeleteDialog: _ => true,
            explorerService: fakeExplorer,
            recommendationService: new CleanupRecommendationService(new ProtectedPathPolicy()),
            openExtensionFilesWindow: vm => openedWindowVm = vm);

        mainVm.LoadDrives();
        await mainVm.StartScanAsync();
        await mainVm.RefreshExtensionStatisticsAsync();

        // Open standalone window for Video category
        CategoryStatItemViewModel videoCategory = Assert.Single(mainVm.ExtensionCategories, c => c.Category == FileCategory.Video);
        mainVm.OpenCategoryFilesWindow(videoCategory);

        Assert.NotNull(openedWindowVm);
        await openedWindowVm.LoadAsync();

        Assert.Equal(2, openedWindowVm.DisplayedFiles.Count);
        Assert.Equal("alpha_big.mp4", openedWindowVm.DisplayedFiles[0].Name);

        // In-window search box filters instantaneously
        openedWindowVm.SearchText = "alpha";
        FilteredFileItemViewModel onlyAlpha = Assert.Single(openedWindowVm.DisplayedFiles);
        Assert.Equal("alpha_big.mp4", onlyAlpha.Name);

        // Open in Explorer from standalone window
        openedWindowVm.SelectedFile = onlyAlpha;
        openedWindowVm.OpenSelectedInExplorerCommand.Execute(onlyAlpha);
        Assert.Single(fakeExplorer.Calls);
        Assert.Equal((@"Z:\Clips\alpha_big.mp4", false), fakeExplorer.Calls[0]);

        // Delete alpha_big.mp4 from standalone window -> updates BOTH window AND main window Tree + ExtensionStats!
        onlyAlpha.IsSelectedForDeletion = true;
        await openedWindowVm.DeleteSelectedFilesAsync();
        await mainVm.RefreshExtensionStatisticsAsync();

        // Main window tree & extension stats immediately reflect deletion (27,000 - 20,000 = 7,000 bytes, 2 files left)
        Assert.Equal(2L, mainVm.ScannedFilesCount);
        Assert.Single(mainVm.DeletionLogs);
        CategoryStatItemViewModel updatedVideoCat = Assert.Single(mainVm.ExtensionCategories, c => c.Category == FileCategory.Video);
        Assert.Equal(5_000L, updatedVideoCat.TotalBytes);

        // Clear search in standalone window -> only beta_small.mp4 remains
        openedWindowVm.SearchText = string.Empty;
        FilteredFileItemViewModel remainingInWindow = Assert.Single(openedWindowVm.DisplayedFiles);
        Assert.Equal("beta_small.mp4", remainingInWindow.Name);
    }

    [Fact]
    public async Task MainViewModel_RecommendationsTab_FiltersByRuleAndUpdatesAfterDelete()
    {
        const long MB = 1024L * 1024L;
        var volume = CreateVolume(@"Z:\", "Z:", "REC5-3030");
        var tempFile = CreateFile("crash.dmp", @"Z:\Temp\crash.dmp", 15 * MB, ".dmp", DateTime.UtcNow.AddDays(-1));
        var installerFile = CreateFile("installer.msi", @"Z:\Downloads\installer.msi", 50 * MB, ".msi", DateTime.UtcNow.AddDays(-5));
        var rootNode = CreateDir(@"Z:\", @"Z:\", [CreateDir("Temp", @"Z:\Temp", [tempFile]), CreateDir("Downloads", @"Z:\Downloads", [installerFile])]);
        var scanResult = CreateScanResult(rootNode, volume);

        var logRepo = new SqliteDeletionLogRepository(new SqliteCatalogOptions { DatabasePath = _dbPath, UseConnectionPooling = false });
        var cleanupService = new StorageCleanupService(new FakeFileDeleter(), new ProtectedPathPolicy(), logRepo);

        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            cleanupService: cleanupService,
            confirmDeleteDialog: _ => true,
            recommendationService: new CleanupRecommendationService(new ProtectedPathPolicy()));

        mainVm.LoadDrives();
        await mainVm.StartScanAsync();
        await mainVm.RefreshRecommendationsAsync();

        Assert.Equal(2, mainVm.FilteredRecommendations.Count);
        Assert.Equal(5, mainVm.RecommendationRuleSummaries.Count);

        // Filter by TemporaryOrCache rule card
        CleanupRuleSummaryItemViewModel tempCard = Assert.Single(mainVm.RecommendationRuleSummaries, r => r.RuleKind == CleanupRuleKind.TemporaryOrCache);
        mainVm.ToggleRecommendationRuleFilterCommand.Execute(tempCard);

        CleanupRecommendationItemViewModel onlyTemp = Assert.Single(mainVm.FilteredRecommendations);
        Assert.Equal("crash.dmp", onlyTemp.Name);

        // Delete crash.dmp -> immediately removed from recommendations & tree
        onlyTemp.IsSelectedForDeletion = true;
        await mainVm.DeleteSelectedRecommendationsAsync();
        await mainVm.RefreshRecommendationsAsync();

        Assert.Empty(mainVm.FilteredRecommendations);
        mainVm.ClearRecommendationRuleFilterCommand.Execute(null);
        CleanupRecommendationItemViewModel remainingRec = Assert.Single(mainVm.FilteredRecommendations);
        Assert.Equal("installer.msi", remainingRec.Name);
    }

    [Fact]
    public async Task MainViewModel_SingleClickOtherCategoryCard_FiltersOnlyOtherFilesAndReClickRestoresAll()
    {
        var volume = CreateVolume(@"Z:\", "Z:", "OTHR-5050");
        var videoFile = CreateFile("movie.mp4", @"Z:\Root\movie.mp4", 40_000, ".mp4", DateTime.UtcNow);
        var exeFile = CreateFile("tool.exe", @"Z:\Root\tool.exe", 30_000, ".exe", DateTime.UtcNow);
        var otherCustom = CreateFile("archive.customdat", @"Z:\Root\archive.customdat", 18_000, ".customdat", DateTime.UtcNow);
        var otherNoExt = CreateFile("README", @"Z:\Root\README", 6_000, null, DateTime.UtcNow);
        var docFile = CreateFile("manual.pdf", @"Z:\Root\manual.pdf", 4_000, ".pdf", DateTime.UtcNow);
        var rootNode = CreateDir(@"Z:\Root", @"Z:\Root", [videoFile, exeFile, otherCustom, otherNoExt, docFile]);
        var scanResult = CreateScanResult(rootNode, volume);

        var openedWindows = new List<ExtensionFilesWindowViewModel>();
        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            openExtensionFilesWindow: openedWindows.Add);

        mainVm.LoadDrives();
        await mainVm.StartScanAsync();
        await mainVm.RefreshExtensionStatisticsAsync();

        CategoryStatItemViewModel otherCard = Assert.Single(mainVm.ExtensionCategories, c => c.Category == FileCategory.Other);
        CategoryStatItemViewModel exeCard = Assert.Single(mainVm.ExtensionCategories, c => c.Category == FileCategory.Executable);

        // 1. Single-click "기타 (FileCategory.Other)" -> immediately selects card, filters extensions, and opens Other file list
        mainVm.ToggleCategoryFilterCommand.Execute(otherCard);

        Assert.Equal(FileCategory.Other, mainVm.SelectedCategoryFilter);
        Assert.True(otherCard.IsSelectedFilter);
        Assert.False(exeCard.IsSelectedFilter);
        Assert.Equal(2, mainVm.FilteredExtensionStats.Count);
        Assert.All(mainVm.FilteredExtensionStats, ext => Assert.Equal(FileCategory.Other, ext.Category));

        ExtensionFilesWindowViewModel otherWindow = Assert.Single(openedWindows);
        Assert.Equal(FileCategory.Other, otherWindow.CategoryFilter);
        await otherWindow.LoadAsync();

        Assert.Equal(2, otherWindow.DisplayedFiles.Count);
        Assert.Equal("archive.customdat", otherWindow.DisplayedFiles[0].Name);
        Assert.Equal("README", otherWindow.DisplayedFiles[1].Name);
        Assert.All(otherWindow.DisplayedFiles, f => Assert.Equal(FileCategory.Other, f.Category));

        // 2. Single-click "실행/바이너리 (FileCategory.Executable)" -> switches highlight and opens Executable file list
        mainVm.ToggleCategoryFilterCommand.Execute(exeCard);

        Assert.Equal(FileCategory.Executable, mainVm.SelectedCategoryFilter);
        Assert.False(otherCard.IsSelectedFilter);
        Assert.True(exeCard.IsSelectedFilter);
        Assert.Equal(2, openedWindows.Count);

        ExtensionFilesWindowViewModel exeWindow = openedWindows[1];
        await exeWindow.LoadAsync();
        FilteredFileItemViewModel onlyExe = Assert.Single(exeWindow.DisplayedFiles);
        Assert.Equal("tool.exe", onlyExe.Name);

        // 3. Re-click same card -> clears filter back to all extensions without opening another window
        mainVm.ToggleCategoryFilterCommand.Execute(exeCard);

        Assert.Null(mainVm.SelectedCategoryFilter);
        Assert.False(mainVm.HasExtensionCategoryFilter);
        Assert.False(exeCard.IsSelectedFilter);
        Assert.False(otherCard.IsSelectedFilter);
        Assert.Equal(5, mainVm.FilteredExtensionStats.Count);
        Assert.Equal(2, openedWindows.Count);

        // 4. Select Other again and clear via ClearCategoryFilterCommand ("필터 해제")
        mainVm.ToggleCategoryFilterCommand.Execute(otherCard);
        Assert.Equal(FileCategory.Other, mainVm.SelectedCategoryFilter);
        Assert.True(mainVm.HasExtensionCategoryFilter);
        Assert.True(otherCard.IsSelectedFilter);

        mainVm.ClearCategoryFilterCommand.Execute(null);
        Assert.Null(mainVm.SelectedCategoryFilter);
        Assert.False(mainVm.HasExtensionCategoryFilter);
        Assert.False(otherCard.IsSelectedFilter);
        Assert.Equal(5, mainVm.FilteredExtensionStats.Count);
    }

    [Fact]
    public void WindowsExplorerService_ReturnsFalseWithFriendlyMessage_WhenPathMissing()
    {
        var service = new WindowsExplorerService();
        string nonExistent = Path.Combine(_workspaceRoot, $"missing_{Guid.NewGuid():N}.txt");

        bool opened = service.TryOpenInExplorer(nonExistent, isDirectory: false, out string? errorMessage);

        Assert.False(opened);
        Assert.False(string.IsNullOrWhiteSpace(errorMessage));
    }

    private static VolumeInfo CreateVolume(string root, string letter, string serial) => new()
    {
        RootPath = root,
        DriveLetter = letter,
        VolumeLabel = "TestDisk",
        VolumeSerialNumber = serial,
        FileSystem = "NTFS",
        DriveType = VolumeDriveType.Fixed,
        TotalSizeBytes = 1_000_000_000,
        AvailableFreeSpaceBytes = 500_000_000,
        IsReady = true
    };

    private static ScanResult CreateScanResult(FileNode rootNode, VolumeInfo volume) =>
        new(rootNode, rootNode.FullPath, volume, rootNode.FileCount, rootNode.DirectoryCount, rootNode.SizeBytes, 0, 0, Array.Empty<ScanWarning>(), DateTime.UtcNow.AddSeconds(-1), DateTime.UtcNow);

    private static FileNode CreateFile(string name, string fullPath, long size, string? ext, DateTime lastWriteUtc) =>
        new(name, fullPath, false, size, size, 1, 0, lastWriteUtc, ext, false);

    private static FileNode CreateDir(string name, string fullPath, IReadOnlyList<FileNode> children)
    {
        long totalBytes = children.Sum(c => c.SizeBytes);
        long directBytes = children.Where(c => !c.IsDirectory).Sum(c => c.SizeBytes);
        long totalFiles = children.Sum(c => c.FileCount);
        long totalDirs = children.Count(c => c.IsDirectory) + children.Where(c => c.IsDirectory).Sum(c => c.DirectoryCount);
        return new FileNode(name, fullPath, true, totalBytes, directBytes, totalFiles, totalDirs, DateTime.UtcNow, null, false, children);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_workspaceRoot))
            {
                Directory.Delete(_workspaceRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    private sealed class FakeExplorerService : IExplorerService
    {
        public List<(string Path, bool IsDirectory)> Calls { get; } = [];

        public bool TryOpenInExplorer(string fullPath, bool isDirectory, out string? errorMessage)
        {
            Calls.Add((fullPath, isDirectory));
            errorMessage = null;
            return true;
        }
    }

    private sealed class FakeFileDeleter : IFileDeleter
    {
        public Task<DeleteItemResult> MoveToRecycleBinAsync(string fullPath, long knownSizeBytes = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeleteItemResult(fullPath, knownSizeBytes, DeleteItemStatus.MovedToRecycleBin, "휴지통 이동"));
    }

    private sealed class FakeScanService(VolumeInfo volume, ScanResult result) : IStorageScanService
    {
        public IReadOnlyList<VolumeInfo> GetConnectedVolumes() => [volume];
        public Task<ScanResult> ScanVolumeAsync(VolumeInfo targetVolume, IProgress<ScanProgress>? progress = null, ScanOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(result);
        public Task<ScanResult> ScanPathAsync(string targetPath, IProgress<ScanProgress>? progress = null, ScanOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    private sealed class FakeCatalogService(ScanResult offlineResult, bool isOnline) : IStorageCatalogService
    {
        private readonly SnapshotSummary _summary = new(1, "OFFL-5555", offlineResult.TargetPath, DateTime.UtcNow, offlineResult.TotalBytes, offlineResult.TotalFiles, offlineResult.TotalDirectories, 0, "OfflineDisk", "E:", "NTFS");

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<SnapshotSummary> SaveScanResultAsync(ScanResult scanResult, IProgress<CatalogSaveProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(_summary);
        public Task<IReadOnlyList<CatalogVolumeStatus>> GetCatalogVolumesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CatalogVolumeStatus>>([new CatalogVolumeStatus(new CatalogVolumeSummary("OFFL-5555", "E:", "OfflineDisk", "NTFS", 100_000, DateTime.UtcNow, 1), isOnline, isOnline ? "E:" : null)]);
        public Task<IReadOnlyList<CatalogSnapshotStatus>> GetSnapshotsAsync(string? volumeSerialNumber = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CatalogSnapshotStatus>>([new CatalogSnapshotStatus(_summary, isOnline, isOnline ? "E:" : null)]);
        public Task<ScanResult?> LoadOfflineSnapshotAsync(long snapshotId, IProgress<CatalogSaveProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<ScanResult?>(offlineResult);
        public Task<IReadOnlyList<CatalogFileEntry>> SearchCatalogAsync(CatalogSearchQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CatalogFileEntry>>(Array.Empty<CatalogFileEntry>());
    }
}
