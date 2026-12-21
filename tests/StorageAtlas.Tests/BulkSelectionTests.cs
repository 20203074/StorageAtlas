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

    [Fact]
    public async Task MainViewModel_LargeFiles_PaginatedDeletion_SupportsCurrentPageOnlyAndAllPagesModes()
    {
        const long mb = 1024L * 1024L;
        var volume = CreateVolume(@"Z:\", "Z:", "PAGE-1001");
        var files = new[]
        {
            CreateFile("f1.bin", @"Z:\Root\f1.bin", 50 * mb, ".bin", DateTime.UtcNow),
            CreateFile("f2.bin", @"Z:\Root\f2.bin", 40 * mb, ".bin", DateTime.UtcNow),
            CreateFile("f3.bin", @"Z:\Root\f3.bin", 30 * mb, ".bin", DateTime.UtcNow),
            CreateFile("f4.bin", @"Z:\Root\f4.bin", 20 * mb, ".bin", DateTime.UtcNow),
            CreateFile("f5.bin", @"Z:\Root\f5.bin", 10 * mb, ".bin", DateTime.UtcNow)
        };
        var rootNode = CreateDir(@"Z:\Root", @"Z:\Root", files);
        var scanResult = CreateScanResult(rootNode, volume);

        var deleter = new RecordingFileDeleter();
        var cleanupService = new StorageCleanupService(deleter, new ProtectedPathPolicy(), new InMemoryDeletionLogRepository());
        var confirmWarnings = new List<string?>();

        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            cleanupService: cleanupService,
            confirmDeleteDialog: vm =>
            {
                confirmWarnings.Add(vm.ExtraWarningMessage);
                return true;
            });

        mainVm.LargeFilesPageSize = 2;
        mainVm.LoadDrives();
        await mainVm.StartScanAsync();

        Assert.Equal(5, mainVm.LargeFilesTotalCount);
        Assert.Equal(3, mainVm.LargeFilesTotalPages);
        Assert.Equal(1, mainVm.LargeFilesCurrentPage);
        Assert.Equal(2, mainVm.LargeFiles.Count);
        Assert.Equal("f1.bin", mainVm.LargeFiles[0].Name);
        Assert.Equal("f2.bin", mainVm.LargeFiles[1].Name);

        // Mode 1: Select current page only (1 page = 2 items) and delete
        mainVm.SelectCurrentPageLargeFilesCommand.Execute(null);
        Assert.Equal(2, mainVm.SelectedLargeFilesCount);
        Assert.Equal(90 * mb, mainVm.SelectedLargeFilesTotalBytes);
        Assert.Equal("선택: 2개 (90 MB)", mainVm.SelectedLargeFilesSummary);

        await mainVm.DeleteSelectedLargeFilesAsync();

        Assert.Equal(2, deleter.DeletedPaths.Count);
        Assert.Contains(@"Z:\Root\f1.bin", deleter.DeletedPaths);
        Assert.Contains(@"Z:\Root\f2.bin", deleter.DeletedPaths);
        Assert.True(string.IsNullOrEmpty(confirmWarnings[0])); // Single-page deletion has no cross-page warning

        // Remaining 3 files slide into 2 pages (2 + 1)
        Assert.Equal(3, mainVm.LargeFilesTotalCount);
        Assert.Equal(2, mainVm.LargeFilesTotalPages);
        Assert.Equal(2, mainVm.LargeFiles.Count);
        Assert.Equal("f3.bin", mainVm.LargeFiles[0].Name);
        Assert.Equal("f4.bin", mainVm.LargeFiles[1].Name);

        // Mode 2: Select ALL pages (3 items across 2 pages) and delete at once
        mainVm.SelectAllLargeFilesCommand.Execute(null);
        Assert.Equal(3, mainVm.SelectedLargeFilesCount);
        Assert.Equal(2, mainVm.CurrentPageSelectedLargeFilesCount);
        Assert.Equal(60 * mb, mainVm.SelectedLargeFilesTotalBytes);
        Assert.Contains("전체 2페이지", mainVm.SelectedLargeFilesSummary);

        await mainVm.DeleteSelectedLargeFilesAsync();

        Assert.Equal(5, deleter.DeletedPaths.Count);
        Assert.Contains(@"Z:\Root\f5.bin", deleter.DeletedPaths);
        Assert.False(string.IsNullOrEmpty(confirmWarnings[1])); // Cross-page warning included in confirmation modal
        Assert.Contains("다른 페이지", confirmWarnings[1]);
        Assert.Equal(0, mainVm.LargeFilesTotalCount);
        Assert.Empty(mainVm.LargeFiles);
    }

    [Fact]
    public async Task MainViewModel_StaleFiles_PaginatedDualModes_DeletesOnePageOrAllPages()
    {
        const long mb = 1024L * 1024L;
        var volume = CreateVolume(@"Z:\", "Z:", "PAGE-2002");
        DateTime oldTime = DateTime.UtcNow.AddDays(-400);
        var files = new[]
        {
            CreateFile("s1.dat", @"Z:\Old\s1.dat", 50 * mb, ".dat", oldTime),
            CreateFile("s2.dat", @"Z:\Old\s2.dat", 40 * mb, ".dat", oldTime),
            CreateFile("s3.dat", @"Z:\Old\s3.dat", 30 * mb, ".dat", oldTime),
            CreateFile("s4.dat", @"Z:\Old\s4.dat", 20 * mb, ".dat", oldTime),
            CreateFile("s5.dat", @"Z:\Old\s5.dat", 15 * mb, ".dat", oldTime)
        };
        var rootNode = CreateDir(@"Z:\Old", @"Z:\Old", files);
        var scanResult = CreateScanResult(rootNode, volume);

        var deleter = new RecordingFileDeleter();
        var cleanupService = new StorageCleanupService(deleter, new ProtectedPathPolicy(), new InMemoryDeletionLogRepository());

        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            cleanupService: cleanupService,
            confirmDeleteDialog: _ => true);

        mainVm.StaleFilesPageSize = 2;
        mainVm.LoadDrives();
        await mainVm.StartScanAsync();
        await mainVm.ApplyStaleFilterAsync();

        Assert.Equal(5, mainVm.StaleFilesTotalCount);
        Assert.Equal(3, mainVm.StaleFilesTotalPages);
        Assert.Equal(2, mainVm.StaleFiles.Count);

        // Select ALL pages first, then switch mind to current page only -> must clear off-page selections!
        mainVm.SelectAllStaleFilesCommand.Execute(null);
        Assert.Equal(5, mainVm.SelectedStaleFilesCount);

        mainVm.SelectCurrentPageStaleFilesCommand.Execute(null);
        Assert.Equal(2, mainVm.SelectedStaleFilesCount);
        Assert.Equal(90 * mb, mainVm.SelectedStaleFilesTotalBytes);

        // Delete Page 1 (2 items)
        await mainVm.DeleteSelectedStaleFilesAsync();
        Assert.Equal(2, deleter.DeletedPaths.Count);
        Assert.Equal(3, mainVm.StaleFilesTotalCount);
        Assert.Equal(2, mainVm.StaleFilesTotalPages);

        // Delete all remaining pages (3 items across 2 pages)
        mainVm.SelectAllStaleFilesCommand.Execute(null);
        Assert.Equal(3, mainVm.SelectedStaleFilesCount);
        await mainVm.DeleteSelectedStaleFilesAsync();

        Assert.Equal(5, deleter.DeletedPaths.Count);
        Assert.Equal(0, mainVm.StaleFilesTotalCount);
    }

    [Fact]
    public async Task MainViewModel_Recommendations_PaginatedDualModes_RespectsRuleFilterAndWarnsOnBrowserLoginData()
    {
        const long mb = 1024L * 1024L;
        var volume = CreateVolume(@"Z:\", "Z:", "PAGE-3003");
        DateTime now = DateTime.UtcNow;

        var temp1 = CreateFile("t1.tmp", @"Z:\Work\t1.tmp", 40 * mb, ".tmp", now);
        var temp2 = CreateFile("t2.tmp", @"Z:\Work\t2.tmp", 30 * mb, ".tmp", now);
        var temp3 = CreateFile("t3.tmp", @"Z:\Work\t3.tmp", 20 * mb, ".tmp", now);
        var temp4 = CreateFile("t4.tmp", @"Z:\Work\t4.tmp", 10 * mb, ".tmp", now);
        var chromeCookies = CreateFile("Cookies", @"Z:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Network\Cookies", 12 * mb, "", now);
        var chromeCache = CreateFile("data_1", @"Z:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\data_1", 18 * mb, "", now);

        var rootNode = CreateDir(@"Z:\", @"Z:\", [temp1, temp2, temp3, temp4, chromeCookies, chromeCache]);
        var scanResult = CreateScanResult(rootNode, volume);

        var deleter = new RecordingFileDeleter();
        var cleanupService = new StorageCleanupService(deleter, new ProtectedPathPolicy(), new InMemoryDeletionLogRepository());
        var confirmWarnings = new List<string?>();

        var mainVm = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            cleanupService: cleanupService,
            confirmDeleteDialog: vm =>
            {
                confirmWarnings.Add(vm.ExtraWarningMessage);
                return true;
            },
            recommendationService: new CleanupRecommendationService(new ProtectedPathPolicy()));

        mainVm.RecommendationsPageSize = 2;
        mainVm.LoadDrives();
        await mainVm.StartScanAsync();
        await mainVm.RefreshRecommendationsAsync();

        // Filter to Safe TemporaryOrCache only (4 items across 2 pages; browser items hidden)
        CleanupRuleSummaryItemViewModel tempCard = Assert.Single(
            mainVm.RecommendationRuleSummaries,
            r => r.RuleKind == CleanupRuleKind.TemporaryOrCache);
        mainVm.ToggleRecommendationRuleFilterCommand.Execute(tempCard);

        Assert.Equal(4, mainVm.RecommendationsTotalCount);
        Assert.Equal(2, mainVm.RecommendationsTotalPages);
        Assert.Equal(2, mainVm.FilteredRecommendations.Count);

        // Select ALL pages within TemporaryOrCache filter -> selects all 4 temp files, NEVER browser files!
        mainVm.SelectAllRecommendationsCommand.Execute(null);
        Assert.Equal(4, mainVm.SelectedRecommendationsCount);
        Assert.Equal(100 * mb, mainVm.SelectedRecommendationsTotalBytes);
        Assert.Contains("전체 2페이지", mainVm.SelectedRecommendationsSummary);

        // Switch to 1-page selection -> selects ONLY Page 1 (t1.tmp, t2.tmp)
        mainVm.SelectCurrentPageRecommendationsCommand.Execute(null);
        Assert.Equal(2, mainVm.SelectedRecommendationsCount);
        await mainVm.DeleteSelectedRecommendationsAsync();
        await mainVm.RefreshRecommendationsAsync();

        Assert.Equal(2, deleter.DeletedPaths.Count);
        Assert.Contains(@"Z:\Work\t1.tmp", deleter.DeletedPaths);
        Assert.Contains(@"Z:\Work\t2.tmp", deleter.DeletedPaths);
        Assert.DoesNotContain(chromeCookies.FullPath, deleter.DeletedPaths);

        // Now filter to BrowserCacheAndLoginData card -> deleting MUST show browser login warning in modal
        CleanupRuleSummaryItemViewModel browserCard = Assert.Single(
            mainVm.RecommendationRuleSummaries,
            r => r.RuleKind == CleanupRuleKind.BrowserCacheAndLoginData);
        mainVm.ToggleRecommendationRuleFilterCommand.Execute(browserCard);

        Assert.Equal(2, mainVm.RecommendationsTotalCount);
        mainVm.SelectAllRecommendationsCommand.Execute(null);
        await mainVm.DeleteSelectedRecommendationsAsync();

        Assert.NotNull(confirmWarnings[^1]);
        Assert.Contains("로그인·브라우저 정보", confirmWarnings[^1]);
    }

    [Fact]
    public async Task ExtensionFilesWindowViewModel_PaginatedDualModes_CurrentPageOnlyVsAllPagesWithinSearchFilter()
    {
        const long mb = 1024L * 1024L;
        var clip1 = CreateFile("clip_01.mp4", @"Z:\Media\clip_01.mp4", 40 * mb, ".mp4", DateTime.UtcNow);
        var clip2 = CreateFile("clip_02.mp4", @"Z:\Media\clip_02.mp4", 30 * mb, ".mp4", DateTime.UtcNow);
        var clip3 = CreateFile("clip_03.mp4", @"Z:\Media\clip_03.mp4", 20 * mb, ".mp4", DateTime.UtcNow);
        var clip4 = CreateFile("clip_04.mp4", @"Z:\Media\clip_04.mp4", 10 * mb, ".mp4", DateTime.UtcNow);
        var other = CreateFile("other.mp4", @"Z:\Media\other.mp4", 50 * mb, ".mp4", DateTime.UtcNow);

        FileNode currentRoot = CreateDir(@"Z:\Media", @"Z:\Media", [clip1, clip2, clip3, clip4, other]);
        var analysisService = new StorageAnalysisService();
        var recordedBatches = new List<(IReadOnlyList<DeleteTarget> Targets, string? Warning)>();

        var windowVm = new ExtensionFilesWindowViewModel(
            targetRootProvider: () => currentRoot,
            categoryFilter: FileCategory.Video,
            extensionFilter: null,
            includeSubdirectories: true,
            analysisService: analysisService,
            isOfflineSnapshotProvider: () => false,
            deleteTargetsAsync: _ => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()),
            openInExplorer: (_, _) => { },
            deleteTargetsWithWarningAsync: (targets, warning) =>
            {
                recordedBatches.Add((targets, warning));
                var deletedPaths = targets.Select(t => t.FullPath).ToList();
                currentRoot = analysisService.RemoveDeletedPaths(
                    currentRoot,
                    new HashSet<string>(deletedPaths, StringComparer.OrdinalIgnoreCase));
                return Task.FromResult<IReadOnlyList<string>>(deletedPaths);
            });

        windowVm.PageSize = 2;
        await windowVm.LoadAsync();

        // Filter by SearchText = "clip" -> 4 matching files across 2 pages (other.mp4 is excluded!)
        windowVm.SearchText = "clip";
        Assert.Equal(4, windowVm.FilteredFilesCount);
        Assert.Equal(2, windowVm.TotalPages);
        Assert.Equal(2, windowVm.DisplayedFiles.Count);

        // Navigate to Page 2 and select current page only (clip_03, clip_04)
        windowVm.NextPageCommand.Execute(null);
        Assert.Equal(2, windowVm.CurrentPage);
        windowVm.SelectCurrentPageCommand.Execute(null);

        Assert.Equal(2, windowVm.SelectedFilesCount);
        Assert.Equal(30 * mb, windowVm.SelectedFilesTotalBytes);

        await windowVm.DeleteSelectedFilesAsync();

        Assert.Single(recordedBatches);
        Assert.Equal(2, recordedBatches[0].Targets.Count);
        Assert.Null(recordedBatches[0].Warning); // Single page deletion
        Assert.Equal(1, windowVm.CurrentPage); // Clamped back to Page 1 automatically
        Assert.Equal(2, windowVm.FilteredFilesCount);

        // Now lower PageSize to 1 (2 remaining clip files across 2 pages) and test SelectAll (all pages within SearchText)
        windowVm.PageSize = 1;
        Assert.Equal(2, windowVm.TotalPages);

        windowVm.SelectAllCommand.Execute(null);
        Assert.Equal(2, windowVm.SelectedFilesCount);
        Assert.Equal(70 * mb, windowVm.SelectedFilesTotalBytes);
        Assert.Contains("전체 2페이지", windowVm.SelectedFilesSummary);

        await windowVm.DeleteSelectedFilesAsync();

        Assert.Equal(2, recordedBatches.Count);
        Assert.Equal(2, recordedBatches[1].Targets.Count);
        Assert.NotNull(recordedBatches[1].Warning); // Cross-page warning delivered
        Assert.Equal(0, windowVm.FilteredFilesCount);

        // Verify hidden other.mp4 was NEVER deleted!
        windowVm.SearchText = string.Empty;
        FilteredFileItemViewModel remaining = Assert.Single(windowVm.DisplayedFiles);
        Assert.Equal("other.mp4", remaining.Name);
    }

    private sealed class RecordingFileDeleter : IFileDeleter
    {
        public List<string> DeletedPaths { get; } = [];

        public Task<DeleteItemResult> MoveToRecycleBinAsync(
            string fullPath,
            long knownSizeBytes = 0,
            CancellationToken cancellationToken = default)
        {
            DeletedPaths.Add(fullPath);
            return Task.FromResult(new DeleteItemResult(fullPath, knownSizeBytes, DeleteItemStatus.MovedToRecycleBin, "휴지통 이동"));
        }
    }

    private sealed class InMemoryDeletionLogRepository : IDeletionLogRepository
    {
        private readonly List<DeletionLogEntry> _entries = [];

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task AppendLogsAsync(IReadOnlyList<DeletionLogEntry> entries, CancellationToken cancellationToken = default)
        {
            _entries.AddRange(entries);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<DeletionLogEntry>> GetRecentLogsAsync(int maxCount = 500, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DeletionLogEntry>>(_entries.Take(maxCount).ToList());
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
