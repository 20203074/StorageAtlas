using System.IO;
using Microsoft.Data.Sqlite;
using StorageAtlas.Application.Models;
using StorageAtlas.Application.Services;
using StorageAtlas.Desktop.ViewModels;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;
using StorageAtlas.Infrastructure.Catalog;
using StorageAtlas.Infrastructure.Deletion;

namespace StorageAtlas.Tests;

public sealed class StorageCleanupServiceTests : IDisposable
{
    private readonly string _workspaceRoot;
    private readonly string _dbPath;

    public StorageCleanupServiceTests()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            $"StorageAtlas_CleanupTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
        _dbPath = Path.Combine(_workspaceRoot, "catalog.db");
    }

    [Fact]
    public async Task MoveToRecycleBinAsync_BlocksProtectedPaths_NeverCallsDeleter_AndLogsBlockedAuditEntries()
    {
        var deleter = new FakeFileDeleter();
        var logRepo = CreateLogRepository();
        var service = new StorageCleanupService(deleter, new ProtectedPathPolicy(), logRepo);

        var targets = new List<DeleteTarget>
        {
            new(@"C:\Windows\System32\notepad.exe", 50_000),
            new(@"C:\Program Files\MyApp\app.exe", 100_000),
            new(@"D:\$Recycle.Bin\S-1-5-21\item.tmp", 20_000),
            new(@"E:\System Volume Information\data", 30_000),
            new(@"C:\", 0),
            new(@"C:\Users\Test\..\..\Windows\win.ini", 1_024)
        };

        DeleteBatchResult result = await service.MoveToRecycleBinAsync(
            new DeleteRequest(targets, VolumeSerialNumber: "TEST-0001"));

        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(6, result.BlockedProtectedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(0L, result.ReclaimedBytes);
        Assert.Empty(deleter.InvokedPaths);

        IReadOnlyList<DeletionLogEntry> logs = await logRepo.GetRecentLogsAsync();
        Assert.Equal(6, logs.Count);
        Assert.All(logs, log =>
        {
            Assert.Equal(DeleteItemStatus.BlockedProtectedPath, log.Status);
            Assert.Equal("TEST-0001", log.VolumeSerialNumber);
        });
    }

    [Fact]
    public async Task MoveToRecycleBinAsync_ProcessesMixedBatchAndRecordsAllLogsInSqlite()
    {
        string okPath1 = @"D:\Data\old_video.mp4";
        string okPath2 = @"D:\Data\backup.zip";
        string protectedPath = @"C:\Program Files (x86)\Vendor\lib.dll";
        string lockedPath = @"D:\Data\locked.db";
        string missingPath = @"D:\Data\missing.tmp";

        var deleter = new FakeFileDeleter(path =>
        {
            if (path.Equals(lockedPath, StringComparison.OrdinalIgnoreCase))
            {
                return new DeleteItemResult(path, 5_000, DeleteItemStatus.IoError, "다른 프로세스가 파일을 사용 중입니다.");
            }

            if (path.Equals(missingPath, StringComparison.OrdinalIgnoreCase))
            {
                return new DeleteItemResult(path, 1_000, DeleteItemStatus.NotFound, "대상 파일이 존재하지 않습니다.");
            }

            return new DeleteItemResult(path, path.Equals(okPath1, StringComparison.OrdinalIgnoreCase) ? 40_000 : 10_000, DeleteItemStatus.MovedToRecycleBin, "Windows 휴지통으로 이동되었습니다.");
        });

        var logRepo = CreateLogRepository();
        var service = new StorageCleanupService(deleter, new ProtectedPathPolicy(), logRepo);

        var targets = new List<DeleteTarget>
        {
            new(okPath1, 40_000),
            new(protectedPath, 20_000),
            new(lockedPath, 5_000),
            new(missingPath, 1_000),
            new(okPath2, 10_000)
        };

        var progressReports = new List<DeleteProgress>();
        var progress = new SynchronousProgress<DeleteProgress>(progressReports.Add);

        DeleteBatchResult result = await service.MoveToRecycleBinAsync(
            new DeleteRequest(targets, VolumeSerialNumber: "ABCD-9999"),
            progress);

        Assert.Equal(2, result.SucceededCount);
        Assert.Equal(1, result.BlockedProtectedCount);
        Assert.Equal(2, result.FailedCount);
        Assert.Equal(50_000L, result.ReclaimedBytes);
        Assert.Equal(2, result.DeletedPaths.Count);
        Assert.Contains(okPath1, result.DeletedPaths);
        Assert.Contains(okPath2, result.DeletedPaths);
        Assert.DoesNotContain(protectedPath, deleter.InvokedPaths);
        Assert.Equal(5, progressReports.Count);

        IReadOnlyList<DeletionLogEntry> persistedLogs = await logRepo.GetRecentLogsAsync();
        Assert.Equal(5, persistedLogs.Count);
        Assert.Equal(2, persistedLogs.Count(l => l.Status == DeleteItemStatus.MovedToRecycleBin));
        Assert.Equal(1, persistedLogs.Count(l => l.Status == DeleteItemStatus.BlockedProtectedPath));
        Assert.Equal(1, persistedLogs.Count(l => l.Status == DeleteItemStatus.IoError));
        Assert.Equal(1, persistedLogs.Count(l => l.Status == DeleteItemStatus.NotFound));
    }

    [Fact]
    public void PrepareDeletePreview_DeduplicatesAndSeparatesProtectedPaths()
    {
        var service = new StorageCleanupService(
            new FakeFileDeleter(),
            new ProtectedPathPolicy(),
            CreateLogRepository());

        DeletePreview preview = service.PrepareDeletePreview(
        [
            new DeleteTarget(@"D:\Work\a.bin", 1_000),
            new DeleteTarget(@"d:\work\a.bin", 1_000),
            new DeleteTarget(@"D:\Work\b.bin", 2_500),
            new DeleteTarget(@"C:\Windows\explorer.exe", 5_000)
        ]);

        Assert.Equal(2, preview.AllowedTargets.Count);
        Assert.Single(preview.BlockedProtectedTargets);
        Assert.True(preview.HasProtectedTargets);
        Assert.Equal(3_500L, preview.TotalReclaimableBytes);
    }

    [Fact]
    public async Task WindowsRecycleBinDeleter_BlocksProtectedPathAndHandlesNonExistentPathSafely()
    {
        var deleter = new WindowsRecycleBinDeleter(new ProtectedPathPolicy());

        DeleteItemResult blocked = await deleter.MoveToRecycleBinAsync(@"C:\Windows\System32\cmd.exe", 1234);
        Assert.Equal(DeleteItemStatus.BlockedProtectedPath, blocked.Status);

        string nonExistent = Path.Combine(_workspaceRoot, $"does_not_exist_{Guid.NewGuid():N}.tmp");
        DeleteItemResult missing = await deleter.MoveToRecycleBinAsync(nonExistent, 500);
        Assert.Equal(DeleteItemStatus.NotFound, missing.Status);
    }

    [Fact]
    public void RemoveDeletedPaths_RecalculatesCumulativeFolderSizesFileCountsAndSortOrder()
    {
        var bigA = new FileNode("big.bin", @"D:\Root\DirA\big.bin", false, 9_000, 9_000, 1, 0, DateTime.UtcNow, ".bin", false);
        var keepA = new FileNode("keep.txt", @"D:\Root\DirA\keep.txt", false, 500, 500, 1, 0, DateTime.UtcNow, ".txt", false);
        var dirA = new FileNode("DirA", @"D:\Root\DirA", true, 9_500, 9_500, 2, 0, DateTime.UtcNow, null, false, [bigA, keepA]);

        var fileB = new FileNode("med.bin", @"D:\Root\DirB\med.bin", false, 3_000, 3_000, 1, 0, DateTime.UtcNow, ".bin", false);
        var dirB = new FileNode("DirB", @"D:\Root\DirB", true, 3_000, 3_000, 1, 0, DateTime.UtcNow, null, false, [fileB]);

        var root = new FileNode("Root", @"D:\Root", true, 12_500, 0, 3, 2, DateTime.UtcNow, null, false, [dirA, dirB]);

        var analysisService = new StorageAnalysisService();
        FileNode pruned = analysisService.RemoveDeletedPaths(root, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { bigA.FullPath });

        Assert.Equal(3_500L, pruned.SizeBytes);
        Assert.Equal(2L, pruned.FileCount);

        // DirB (3,000) should now sort before DirA (500)
        List<FileNode> sortedDirs = pruned.ChildDirectories.ToList();
        Assert.Equal("DirB", sortedDirs[0].Name);
        Assert.Equal(3_000L, sortedDirs[0].SizeBytes);
        Assert.Equal("DirA", sortedDirs[1].Name);
        Assert.Equal(500L, sortedDirs[1].SizeBytes);
        Assert.Equal(1L, sortedDirs[1].FileCount);
    }

    [Fact]
    public async Task MainViewModel_EnforcesOfflineBlock_DuplicateAllSelectedWarning_AndTreeSyncOnDelete()
    {
        var volume = new VolumeInfo
        {
            RootPath = @"Z:\",
            DriveLetter = "Z:",
            VolumeLabel = "WorkDisk",
            VolumeSerialNumber = "WORK-7777",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Fixed,
            TotalSizeBytes = 100_000,
            AvailableFreeSpaceBytes = 50_000,
            IsReady = true
        };

        var dup1 = new FileNode("dup1.bin", @"Z:\Media\dup1.bin", false, 20_000, 20_000, 1, 0, DateTime.UtcNow.AddDays(-120), ".bin", false);
        var dup2 = new FileNode("dup2.bin", @"Z:\Media\dup2.bin", false, 20_000, 20_000, 1, 0, DateTime.UtcNow.AddDays(-120), ".bin", false);
        var mediaDir = new FileNode("Media", @"Z:\Media", true, 40_000, 40_000, 2, 0, DateTime.UtcNow, null, false, [dup1, dup2]);
        var rootNode = new FileNode(@"Z:\", @"Z:\", true, 40_000, 0, 2, 1, DateTime.UtcNow, null, true, [mediaDir]);

        var scanResult = new ScanResult(rootNode, @"Z:\", volume, 2, 1, 40_000, 0, 0, Array.Empty<ScanWarning>(), DateTime.UtcNow.AddSeconds(-1), DateTime.UtcNow);
        var dupGroup = new DuplicateGroup("AABBCCDD11223344", 20_000, [dup1, dup2]);
        var dupResult = new DuplicateAnalysisResult([dupGroup], 2, 2, 2, 2, 0, Array.Empty<ScanWarning>(), TimeSpan.FromMilliseconds(10));

        var logRepo = CreateLogRepository();
        var cleanupService = new StorageCleanupService(new FakeFileDeleter(), new ProtectedPathPolicy(), logRepo);
        var privilegeService = new FakePrivilegeService(isAdmin: false, restartResult: false);
        bool shutdownCalled = false;
        DeleteConfirmationViewModel? capturedModalVm = null;

        var viewModel = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: new StorageAnalysisService(),
            folderPicker: null,
            catalogService: new FakeCatalogService(scanResult, isOnline: false),
            duplicateDetectionService: new FakeDuplicateDetectionService(dupResult),
            cleanupService: cleanupService,
            privilegeService: privilegeService,
            confirmDeleteDialog: vm =>
            {
                capturedModalVm = vm;
                return true;
            },
            shutdownApplication: () => shutdownCalled = true);

        // 1. Privilege badge & UAC cancel safety
        Assert.False(viewModel.IsAdministrator);
        Assert.True(viewModel.ShowRestartAsAdminButton);
        viewModel.RestartAsAdministrator();
        Assert.False(shutdownCalled);

        // 2. Scan live & run duplicate analysis
        viewModel.LoadDrives();
        await viewModel.StartScanAsync();
        await viewModel.StartDuplicateAnalysisAsync();

        Assert.Single(viewModel.DuplicateGroups);
        DuplicateGroupItemViewModel groupVm = viewModel.DuplicateGroups[0];

        // Selecting ALL files in duplicate group triggers warning
        groupVm.Files[0].IsSelectedForDeletion = true;
        groupVm.Files[1].IsSelectedForDeletion = true;
        Assert.True(viewModel.HasAllFilesSelectedInAnyDuplicateGroup);

        // Auto-select copies keeps first file unchecked
        viewModel.AutoSelectDuplicateCopiesCommand.Execute(null);
        Assert.False(groupVm.Files[0].IsSelectedForDeletion);
        Assert.True(groupVm.Files[1].IsSelectedForDeletion);
        Assert.False(viewModel.HasAllFilesSelectedInAnyDuplicateGroup);

        // Delete selected duplicate copy -> updates Tree, LargeFiles, DuplicateGroups, and DeletionLogs immediately
        await viewModel.DeleteSelectedDuplicateFilesAsync();
        Assert.NotNull(capturedModalVm);
        Assert.Equal(1, capturedModalVm.AllowedCount);
        Assert.Equal(1L, viewModel.ScannedFilesCount);
        Assert.Empty(viewModel.DuplicateGroups);
        Assert.Single(viewModel.LargeFiles);
        Assert.Single(viewModel.DeletionLogs);

        // 3. Loading an Offline snapshot disables delete commands
        await viewModel.RefreshCatalogAsync();
        await viewModel.LoadSelectedSnapshotAsync();
        Assert.True(viewModel.IsViewingOfflineSnapshot);
        viewModel.LargeFiles[0].IsSelectedForDeletion = true;
        Assert.False(viewModel.DeleteSelectedLargeFilesCommand.CanExecute(null));
    }

    private SqliteDeletionLogRepository CreateLogRepository() =>
        new(new SqliteCatalogOptions { DatabasePath = _dbPath, UseConnectionPooling = false });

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

    private sealed class FakeFileDeleter(Func<string, DeleteItemResult>? handler = null) : IFileDeleter
    {
        public List<string> InvokedPaths { get; } = [];

        public Task<DeleteItemResult> MoveToRecycleBinAsync(
            string fullPath,
            long knownSizeBytes = 0,
            CancellationToken cancellationToken = default)
        {
            InvokedPaths.Add(fullPath);
            DeleteItemResult result = handler is not null
                ? handler(fullPath)
                : new DeleteItemResult(fullPath, knownSizeBytes, DeleteItemStatus.MovedToRecycleBin, "Windows 휴지통으로 이동되었습니다.");
            return Task.FromResult(result);
        }
    }

    private sealed class FakePrivilegeService(bool isAdmin, bool restartResult) : IPrivilegeService
    {
        public bool IsAdministrator() => isAdmin;
        public bool TryRestartAsAdministrator() => restartResult;
    }

    private sealed class FakeScanService(VolumeInfo volume, ScanResult result) : IStorageScanService
    {
        public IReadOnlyList<VolumeInfo> GetConnectedVolumes() => [volume];
        public Task<ScanResult> ScanVolumeAsync(VolumeInfo targetVolume, IProgress<ScanProgress>? progress = null, ScanOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(result);
        public Task<ScanResult> ScanPathAsync(string targetPath, IProgress<ScanProgress>? progress = null, ScanOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    private sealed class FakeDuplicateDetectionService(DuplicateAnalysisResult result) : IDuplicateDetectionService
    {
        public Task<DuplicateAnalysisResult> FindDuplicatesAsync(FileNode rootNode, IProgress<DuplicateAnalysisProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    private sealed class FakeCatalogService(ScanResult offlineResult, bool isOnline) : IStorageCatalogService
    {
        private readonly SnapshotSummary _summary = new(1, "OFFL-0001", offlineResult.TargetPath, DateTime.UtcNow, offlineResult.TotalBytes, offlineResult.TotalFiles, offlineResult.TotalDirectories, 0, "OfflineDisk", "E:", "NTFS");

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<SnapshotSummary> SaveScanResultAsync(ScanResult scanResult, IProgress<CatalogSaveProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(_summary);
        public Task<IReadOnlyList<CatalogVolumeStatus>> GetCatalogVolumesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CatalogVolumeStatus>>([new CatalogVolumeStatus(new CatalogVolumeSummary("OFFL-0001", "E:", "OfflineDisk", "NTFS", 100_000, DateTime.UtcNow, 1), isOnline, isOnline ? "E:" : null)]);
        public Task<IReadOnlyList<CatalogSnapshotStatus>> GetSnapshotsAsync(string? volumeSerialNumber = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CatalogSnapshotStatus>>([new CatalogSnapshotStatus(_summary, isOnline, isOnline ? "E:" : null)]);
        public Task<ScanResult?> LoadOfflineSnapshotAsync(long snapshotId, IProgress<CatalogSaveProgress>? progress = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<ScanResult?>(offlineResult);
        public Task<IReadOnlyList<CatalogFileEntry>> SearchCatalogAsync(CatalogSearchQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CatalogFileEntry>>(Array.Empty<CatalogFileEntry>());
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
