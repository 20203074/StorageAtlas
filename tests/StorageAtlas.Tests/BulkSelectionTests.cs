using System.IO;
using StorageAtlas.Application.Services;
using StorageAtlas.Desktop.ViewModels;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;
using StorageAtlas.Infrastructure.Hashing;

namespace StorageAtlas.Tests;

public sealed class BulkSelectionTests : IDisposable
{
    private readonly string _workspaceRoot;

    public BulkSelectionTests()
    {
        _workspaceRoot = Path.Combine(Path.GetTempPath(), $"StorageAtlas_BulkSel_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
    }

    [Fact]
    public async Task MainViewModel_LargeFiles_SelectAllClearAndHeaderCheckbox_UpdatesCountAndTotalBytes()
    {
        const long mb = 1024L * 1024L;
        var volume = CreateVolume(@"Z:\", "Z:", "BULK-1001");
        var fileA = CreateFile("video.mp4", @"Z:\Root\video.mp4", 10 * mb, ".mp4", DateTime.UtcNow);
        var fileB = CreateFile("archive.zip", @"Z:\Root\archive.zip", 5 * mb, ".zip", DateTime.UtcNow);
        var fileC = CreateFile("data.bin", @"Z:\Root\data.bin", (long)(2.5 * mb), ".bin", DateTime.UtcNow);
        var rootNode = CreateDir(@"Z:\Root", @"Z:\Root", [fileA, fileB, fileC]);
        var scanResult = CreateScanResult(rootNode, volume);

        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService());

        mainVm.LoadDrives();
        await mainVm.StartScanAsync();

        Assert.Equal(3, mainVm.LargeFiles.Count);
        Assert.Equal(0, mainVm.SelectedLargeFilesCount);
        Assert.Equal(0L, mainVm.SelectedLargeFilesTotalBytes);
        Assert.Equal("선택: 0개 (0 B)", mainVm.SelectedLargeFilesSummary);
        Assert.False(mainVm.AreAllLargeFilesSelected);

        // Select all via command
        Assert.True(mainVm.SelectAllLargeFilesCommand.CanExecute(null));
        mainVm.SelectAllLargeFilesCommand.Execute(null);

        Assert.Equal(3, mainVm.SelectedLargeFilesCount);
        Assert.Equal((long)(17.5 * mb), mainVm.SelectedLargeFilesTotalBytes);
        Assert.Equal("선택: 3개 (17.5 MB)", mainVm.SelectedLargeFilesSummary);
        Assert.True(mainVm.AreAllLargeFilesSelected);

        // Uncheck one item manually -> header checkbox flips to false, remaining size recalculated
        mainVm.LargeFiles[2].IsSelectedForDeletion = false;
        Assert.Equal(2, mainVm.SelectedLargeFilesCount);
        Assert.Equal(15 * mb, mainVm.SelectedLargeFilesTotalBytes);
        Assert.Equal("선택: 2개 (15 MB)", mainVm.SelectedLargeFilesSummary);
        Assert.False(mainVm.AreAllLargeFilesSelected);

        // Header checkbox re-selects all
        mainVm.AreAllLargeFilesSelected = true;
        Assert.Equal(3, mainVm.SelectedLargeFilesCount);
        Assert.Equal((long)(17.5 * mb), mainVm.SelectedLargeFilesTotalBytes);
        Assert.True(mainVm.AreAllLargeFilesSelected);

        // Clear selection via command
        mainVm.ClearLargeFilesSelectionCommand.Execute(null);
        Assert.Equal(0, mainVm.SelectedLargeFilesCount);
        Assert.Equal(0L, mainVm.SelectedLargeFilesTotalBytes);
        Assert.Equal("선택: 0개 (0 B)", mainVm.SelectedLargeFilesSummary);
        Assert.False(mainVm.AreAllLargeFilesSelected);
    }

    [Fact]
    public async Task MainViewModel_StaleFiles_SelectAllAndClear_UpdatesCountAndTotalBytes()
    {
        const long mb = 1024L * 1024L;
        var volume = CreateVolume(@"Z:\", "Z:", "BULK-2002");
        DateTime oldTime = DateTime.UtcNow.AddDays(-400);
        DateTime recentTime = DateTime.UtcNow.AddDays(-1);

        var staleA = CreateFile("old_backup.tar", @"Z:\Root\old_backup.tar", 30 * mb, ".tar", oldTime);
        var staleB = CreateFile("old_video.mkv", @"Z:\Root\old_video.mkv", 20 * mb, ".mkv", oldTime);
        var fresh = CreateFile("fresh_clip.mp4", @"Z:\Root\fresh_clip.mp4", 50 * mb, ".mp4", recentTime);
        var rootNode = CreateDir(@"Z:\Root", @"Z:\Root", [staleA, staleB, fresh]);
        var scanResult = CreateScanResult(rootNode, volume);

        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService());

        mainVm.LoadDrives();
        await mainVm.StartScanAsync();
        await mainVm.ApplyStaleFilterAsync();

        Assert.Equal(2, mainVm.StaleFiles.Count);
        Assert.Equal("선택: 0개 (0 B)", mainVm.SelectedStaleFilesSummary);

        mainVm.SelectAllStaleFilesCommand.Execute(null);

        Assert.Equal(2, mainVm.SelectedStaleFilesCount);
        Assert.Equal(50 * mb, mainVm.SelectedStaleFilesTotalBytes);
        Assert.Equal("선택: 2개 (50 MB)", mainVm.SelectedStaleFilesSummary);
        Assert.True(mainVm.AreAllStaleFilesSelected);

        mainVm.ClearStaleFilesSelectionCommand.Execute(null);

        Assert.Equal(0, mainVm.SelectedStaleFilesCount);
        Assert.Equal(0L, mainVm.SelectedStaleFilesTotalBytes);
        Assert.Equal("선택: 0개 (0 B)", mainVm.SelectedStaleFilesSummary);
        Assert.False(mainVm.AreAllStaleFilesSelected);
    }

    [Fact]
    public async Task MainViewModel_Recommendations_SelectAllWithActiveRuleFilter_SelectsOnlyVisibleItems()
    {
        const long mb = 1024L * 1024L;
        var volume = CreateVolume(@"Z:\", "Z:", "BULK-3003");
        DateTime now = DateTime.UtcNow;

        var tempA = CreateFile("cache.tmp", @"Z:\Data\cache.tmp", 2 * mb, ".tmp", now);
        var tempB = CreateFile("app.log", @"Z:\Data\app.log", 3 * mb, ".log", now);
        var installer = CreateFile("setup.msi", @"Z:\Data\setup.msi", 25 * mb, ".msi", now.AddDays(-60));
        var oldArchive = CreateFile("backup.zip", @"Z:\Data\backup.zip", 150 * mb, ".zip", now.AddDays(-120));
        var rootNode = CreateDir(@"Z:\Data", @"Z:\Data", [tempA, tempB, installer, oldArchive]);
        var scanResult = CreateScanResult(rootNode, volume);

        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            recommendationService: new CleanupRecommendationService(new ProtectedPathPolicy()));

        mainVm.LoadDrives();
        await mainVm.StartScanAsync();
        await mainVm.RefreshRecommendationsAsync();

        Assert.Equal(4, mainVm.FilteredRecommendations.Count);

        // Filter to TemporaryOrCache only (2 visible items)
        CleanupRuleSummaryItemViewModel tempRuleCard = Assert.Single(
            mainVm.RecommendationRuleSummaries,
            r => r.RuleKind == CleanupRuleKind.TemporaryOrCache);
        mainVm.ToggleRecommendationRuleFilterCommand.Execute(tempRuleCard);

        Assert.Equal(2, mainVm.FilteredRecommendations.Count);

        // Select All while filtered -> MUST select only visible TempAndCache items
        mainVm.SelectAllRecommendationsCommand.Execute(null);

        Assert.Equal(2, mainVm.SelectedRecommendationsCount);
        Assert.Equal(5 * mb, mainVm.SelectedRecommendationsTotalBytes);
        Assert.Equal("선택: 2개 (5 MB)", mainVm.SelectedRecommendationsSummary);
        Assert.True(mainVm.AreAllRecommendationsSelected);

        // Clear filter -> hidden items (setup.msi, backup.zip) MUST remain unchecked
        mainVm.ClearRecommendationRuleFilterCommand.Execute(null);

        Assert.Equal(4, mainVm.FilteredRecommendations.Count);
        Assert.Equal(2, mainVm.SelectedRecommendationsCount);
        Assert.Equal(5 * mb, mainVm.SelectedRecommendationsTotalBytes);
        Assert.False(mainVm.AreAllRecommendationsSelected);

        Assert.False(mainVm.FilteredRecommendations.Single(r => r.Name == "setup.msi").IsSelectedForDeletion);
        Assert.False(mainVm.FilteredRecommendations.Single(r => r.Name == "backup.zip").IsSelectedForDeletion);
        Assert.True(mainVm.FilteredRecommendations.Single(r => r.Name == "cache.tmp").IsSelectedForDeletion);
        Assert.True(mainVm.FilteredRecommendations.Single(r => r.Name == "app.log").IsSelectedForDeletion);

        // Clear selection unchecks all visible items
        mainVm.ClearRecommendationsSelectionCommand.Execute(null);
        Assert.Equal(0, mainVm.SelectedRecommendationsCount);
        Assert.Equal(0L, mainVm.SelectedRecommendationsTotalBytes);
        Assert.Equal("선택: 0개 (0 B)", mainVm.SelectedRecommendationsSummary);
    }

    [Fact]
    public async Task ExtensionFilesWindowViewModel_SelectAllWithSearchFilter_SelectsOnlyVisibleFilesAndAggregatesSize()
    {
        const long mb = 1024L * 1024L;
        var vac1 = CreateFile("vacation_01.mp4", @"Z:\Media\vacation_01.mp4", 4 * mb, ".mp4", DateTime.UtcNow);
        var vac2 = CreateFile("vacation_02.mp4", @"Z:\Media\vacation_02.mp4", 6 * mb, ".mp4", DateTime.UtcNow);
        var lecture = CreateFile("lecture.mp4", @"Z:\Media\lecture.mp4", 100 * mb, ".mp4", DateTime.UtcNow);
        var rootNode = CreateDir(@"Z:\Media", @"Z:\Media", [vac1, vac2, lecture]);

        var windowVm = new ExtensionFilesWindowViewModel(
            targetRootProvider: () => rootNode,
            categoryFilter: FileCategory.Video,
            extensionFilter: null,
            includeSubdirectories: true,
            analysisService: new StorageAnalysisService(),
            isOfflineSnapshotProvider: () => false,
            deleteTargetsAsync: _ => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()),
            openInExplorer: (_, _) => { });

        await windowVm.LoadAsync();
        Assert.Equal(3, windowVm.DisplayedFiles.Count);
        Assert.Equal("선택: 0개 (0 B)", windowVm.SelectedFilesSummary);

        // Apply search filter -> only 2 matching files displayed
        windowVm.SearchText = "vacation";
        Assert.Equal(2, windowVm.DisplayedFiles.Count);

        // Select All while filtered -> MUST check ONLY the 2 displayed files
        windowVm.SelectAllCommand.Execute(null);

        Assert.Equal(2, windowVm.SelectedFilesCount);
        Assert.Equal(10 * mb, windowVm.SelectedFilesTotalBytes);
        Assert.Equal("선택: 2개 (10 MB)", windowVm.SelectedFilesSummary);
        Assert.True(windowVm.AreAllDisplayedFilesSelected);

        // Clear search filter -> previously hidden lecture.mp4 MUST remain unchecked
        windowVm.SearchText = string.Empty;

        Assert.Equal(3, windowVm.DisplayedFiles.Count);
        Assert.Equal(2, windowVm.SelectedFilesCount);
        Assert.Equal(10 * mb, windowVm.SelectedFilesTotalBytes);
        Assert.False(windowVm.AreAllDisplayedFilesSelected);
        Assert.False(windowVm.DisplayedFiles.Single(f => f.Name == "lecture.mp4").IsSelectedForDeletion);
        Assert.True(windowVm.DisplayedFiles.Single(f => f.Name == "vacation_01.mp4").IsSelectedForDeletion);
        Assert.True(windowVm.DisplayedFiles.Single(f => f.Name == "vacation_02.mp4").IsSelectedForDeletion);

        // Clear selection via command
        windowVm.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, windowVm.SelectedFilesCount);
        Assert.Equal(0L, windowVm.SelectedFilesTotalBytes);
        Assert.Equal("선택: 0개 (0 B)", windowVm.SelectedFilesSummary);
        Assert.False(windowVm.AreAllDisplayedFilesSelected);
    }

    [Fact]
    public async Task MainViewModel_Duplicates_AutoSelectCopiesAndClearSelection_PreservesOriginalAndAggregatesSize()
    {
        byte[] content = Enumerable.Range(0, 4096).Select(i => (byte)(i % 251)).ToArray();
        string copy1 = Path.Combine(_workspaceRoot, "dup_original.dat");
        string copy2 = Path.Combine(_workspaceRoot, "dup_copy1.dat");
        string copy3 = Path.Combine(_workspaceRoot, "dup_copy2.dat");
        await File.WriteAllBytesAsync(copy1, content);
        await File.WriteAllBytesAsync(copy2, content);
        await File.WriteAllBytesAsync(copy3, content);

        var volume = CreateVolume(_workspaceRoot, "C:", "BULK-4004");
        var rootNode = CreateDir(
            Path.GetFileName(_workspaceRoot),
            _workspaceRoot,
            [
                CreateFile("dup_original.dat", copy1, content.Length, ".dat", File.GetLastWriteTimeUtc(copy1)),
                CreateFile("dup_copy1.dat", copy2, content.Length, ".dat", File.GetLastWriteTimeUtc(copy2)),
                CreateFile("dup_copy2.dat", copy3, content.Length, ".dat", File.GetLastWriteTimeUtc(copy3))
            ]);
        var scanResult = CreateScanResult(rootNode, volume);

        var duplicateService = new DuplicateDetectionService(
            new Sha256FileHashProvider(),
            new ProtectedPathPolicy());

        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            duplicateDetectionService: duplicateService);

        mainVm.LoadDrives();
        await mainVm.StartScanAsync();
        await mainVm.StartDuplicateAnalysisAsync();

        DuplicateGroupItemViewModel group = Assert.Single(mainVm.DuplicateGroups);
        mainVm.SelectedDuplicateGroup = group;

        // Auto-select copies keeping 1 original
        mainVm.AutoSelectDuplicateCopiesCommand.Execute(null);

        Assert.Equal(2, mainVm.SelectedDuplicateFilesCount);
        Assert.Equal(content.Length * 2L, mainVm.SelectedDuplicateFilesTotalBytes);
        Assert.Equal("선택: 2개 (8 KB)", mainVm.SelectedDuplicateFilesSummary);
        Assert.False(mainVm.HasAllFilesSelectedInAnyDuplicateGroup);

        // Clear all duplicate selections at once
        mainVm.ClearDuplicateFilesSelectionCommand.Execute(null);

        Assert.Equal(0, mainVm.SelectedDuplicateFilesCount);
        Assert.Equal(0L, mainVm.SelectedDuplicateFilesTotalBytes);
        Assert.Equal("선택: 0개 (0 B)", mainVm.SelectedDuplicateFilesSummary);
    }

    private static VolumeInfo CreateVolume(string root, string letter, string serial) => new()
    {
        RootPath = root,
        DriveLetter = letter,
        VolumeLabel = "BulkTestDisk",
        VolumeSerialNumber = serial,
        FileSystem = "NTFS",
        DriveType = VolumeDriveType.Fixed,
        TotalSizeBytes = 10_000_000_000,
        AvailableFreeSpaceBytes = 5_000_000_000,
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

    private sealed class FakeScanService(VolumeInfo volume, ScanResult scanResult) : IStorageScanService
    {
        public IReadOnlyList<VolumeInfo> GetConnectedVolumes() => [volume];

        public Task<ScanResult> ScanPathAsync(string targetPath, IProgress<ScanProgress>? progress = null, ScanOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(scanResult);

        public Task<ScanResult> ScanVolumeAsync(VolumeInfo targetVolume, IProgress<ScanProgress>? progress = null, ScanOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(scanResult);
    }
}
