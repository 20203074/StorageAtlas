using System.IO;
using Microsoft.Data.Sqlite;
using StorageAtlas.Application.Models;
using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Infrastructure.Catalog;
using StorageAtlas.Infrastructure.Scanning;

namespace StorageAtlas.Tests;

public sealed class SqliteCatalogRepositoryTests : IDisposable
{
    private readonly string _workspaceRoot;
    private readonly string _dbPath;

    public SqliteCatalogRepositoryTests()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            $"StorageAtlas_CatalogTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
        _dbPath = Path.Combine(_workspaceRoot, "catalog.db");
    }

    [Fact]
    public async Task SaveAndLoadOfflineSnapshot_ReconstructsTreeAfterSourceFolderRemoved_AndUsesWalMode()
    {
        // Arrange: create a real temporary folder tree and scan it
        string scanRoot = Path.Combine(_workspaceRoot, "external_drive_sim");
        string mediaDir = Path.Combine(scanRoot, "Media");
        string docsDir = Path.Combine(scanRoot, "Docs");
        Directory.CreateDirectory(mediaDir);
        Directory.CreateDirectory(docsDir);

        string videoPath = Path.Combine(mediaDir, "clip.mp4");
        string docPath = Path.Combine(docsDir, "report.pdf");
        string rootPathFile = Path.Combine(scanRoot, "readme.txt");

        File.WriteAllBytes(videoPath, new byte[4_096]);
        File.WriteAllBytes(docPath, new byte[1_024]);
        File.WriteAllBytes(rootPathFile, new byte[256]);

        DateTime expectedWriteUtc = new(2025, 05, 10, 12, 30, 0, DateTimeKind.Utc);
        DateTime expectedAccessUtc = new(2025, 08, 15, 09, 00, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(videoPath, expectedWriteUtc);
        File.SetLastAccessTimeUtc(videoPath, expectedAccessUtc);

        var scanner = new FileSystemScanner();
        ScanResult scanned = await scanner.ScanAsync(scanRoot);

        var externalVolume = new VolumeInfo
        {
            RootPath = @"E:\",
            DriveLetter = "E:",
            VolumeLabel = "ExternalBackup",
            VolumeSerialNumber = "EXT1-9988",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Removable,
            TotalSizeBytes = 1_000_000_000,
            AvailableFreeSpaceBytes = 400_000_000,
            IsReady = true
        };

        var resultToSave = new ScanResult(
            rootNode: scanned.RootNode,
            targetPath: scanned.TargetPath,
            volume: externalVolume,
            totalFiles: scanned.TotalFiles,
            totalDirectories: scanned.TotalDirectories,
            totalBytes: scanned.TotalBytes,
            skippedErrorCount: scanned.SkippedErrorCount,
            skippedReparsePointCount: scanned.SkippedReparsePointCount,
            warnings: scanned.Warnings,
            startedAtUtc: scanned.StartedAtUtc,
            completedAtUtc: scanned.CompletedAtUtc);

        var repository = CreateRepository();
        var progressReports = new List<CatalogSaveProgress>();
        var saveProgress = new SynchronousProgress<CatalogSaveProgress>(progressReports.Add);

        // Act: persist snapshot, verify WAL mode, then delete source folder to prove offline reload works
        SnapshotSummary saved = await repository.SaveScanResultAsync(resultToSave, saveProgress);

        string journalMode = await QueryJournalModeAsync(_dbPath);
        Assert.Equal("wal", journalMode, ignoreCase: true);
        Assert.NotEmpty(progressReports);

        // Simulate external drive disconnection by deleting the scanned source directory completely
        Directory.Delete(scanRoot, recursive: true);
        Assert.False(Directory.Exists(scanRoot));

        ScanResult? offlineLoaded = await repository.LoadSnapshotTreeAsync(saved.SnapshotId);

        // Assert
        Assert.NotNull(offlineLoaded);
        Assert.Equal(5_376L, offlineLoaded.TotalBytes);
        Assert.Equal(3L, offlineLoaded.TotalFiles);
        Assert.Equal(2L, offlineLoaded.TotalDirectories);
        Assert.Equal("EXT1-9988", offlineLoaded.Volume?.VolumeSerialNumber);
        Assert.Equal("ExternalBackup", offlineLoaded.Volume?.VolumeLabel);

        List<FileNode> childDirs = offlineLoaded.RootNode.ChildDirectories.ToList();
        Assert.Equal(2, childDirs.Count);
        Assert.Equal("Media", childDirs[0].Name);
        Assert.Equal(4_096L, childDirs[0].SizeBytes);
        Assert.Equal("Docs", childDirs[1].Name);
        Assert.Equal(1_024L, childDirs[1].SizeBytes);

        FileNode loadedClip = Assert.Single(childDirs[0].ChildFiles);
        Assert.Equal("clip.mp4", loadedClip.Name);
        Assert.Equal(".mp4", loadedClip.Extension);
        Assert.Equal(expectedWriteUtc, loadedClip.LastModifiedUtc);
        Assert.Equal(expectedAccessUtc, loadedClip.LastAccessedUtc);
    }

    [Fact]
    public async Task SearchEntriesAsync_SupportsOfflineFilenameAndExtensionQueries()
    {
        var repository = CreateRepository();

        var mp4A = CreateFile("Holiday_2025.MP4", @"E:\Videos\Holiday_2025.MP4", 50_000, ".mp4");
        var mp4B = CreateFile("demo_clip.mp4", @"E:\Videos\demo_clip.mp4", 10_000, ".mp4");
        var pdf = CreateFile("Holiday_Receipt.pdf", @"E:\Docs\Holiday_Receipt.pdf", 3_000, ".pdf");
        var videosDir = CreateDir("Videos", @"E:\Videos", [mp4A, mp4B]);
        var docsDir = CreateDir("Docs", @"E:\Docs", [pdf]);
        var root = CreateDir(@"E:\", @"E:\", [videosDir, docsDir]);

        var volume = new VolumeInfo
        {
            RootPath = @"E:\",
            DriveLetter = "E:",
            VolumeLabel = "ArchiveDisk",
            VolumeSerialNumber = "ABCD-4321",
            FileSystem = "exFAT",
            DriveType = VolumeDriveType.Removable,
            TotalSizeBytes = 2_000_000,
            AvailableFreeSpaceBytes = 1_000_000,
            IsReady = true
        };

        var scanResult = new ScanResult(
            rootNode: root,
            targetPath: @"E:\",
            volume: volume,
            totalFiles: 3,
            totalDirectories: 2,
            totalBytes: 63_000,
            skippedErrorCount: 0,
            skippedReparsePointCount: 0,
            warnings: Array.Empty<ScanWarning>(),
            startedAtUtc: DateTime.UtcNow.AddSeconds(-2),
            completedAtUtc: DateTime.UtcNow);

        SnapshotSummary saved = await repository.SaveScanResultAsync(scanResult);

        // Search by extension without leading dot and uppercase
        IReadOnlyList<CatalogFileEntry> byExtension = await repository.SearchEntriesAsync(
            new CatalogSearchQuery(SnapshotId: saved.SnapshotId, Extension: "MP4"));
        Assert.Equal(2, byExtension.Count);
        Assert.Equal("Holiday_2025.MP4", byExtension[0].Name);
        Assert.Equal("demo_clip.mp4", byExtension[1].Name);

        // Search by filename substring (case-insensitive)
        IReadOnlyList<CatalogFileEntry> byName = await repository.SearchEntriesAsync(
            new CatalogSearchQuery(SnapshotId: saved.SnapshotId, NameContains: "holiday"));
        Assert.Equal(2, byName.Count);
        Assert.Equal("Holiday_2025.MP4", byName[0].Name);
        Assert.Equal("Holiday_Receipt.pdf", byName[1].Name);

        // Combined filename + extension
        IReadOnlyList<CatalogFileEntry> combined = await repository.SearchEntriesAsync(
            new CatalogSearchQuery(SnapshotId: saved.SnapshotId, NameContains: "holiday", Extension: "*.pdf"));
        CatalogFileEntry match = Assert.Single(combined);
        Assert.Equal("Holiday_Receipt.pdf", match.Name);
        Assert.Equal(3_000L, match.SizeBytes);
    }

    [Fact]
    public async Task StorageCatalogService_DetectsOnlineAndOfflineVolumesByVolumeSerialNumber()
    {
        var repository = CreateRepository();

        var volOnline = new VolumeInfo
        {
            RootPath = @"E:\",
            DriveLetter = "E:",
            VolumeLabel = "TravelSSD",
            VolumeSerialNumber = "1111-AAAA",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Fixed,
            TotalSizeBytes = 500_000,
            AvailableFreeSpaceBytes = 200_000,
            IsReady = true
        };

        var volOffline = new VolumeInfo
        {
            RootPath = @"F:\",
            DriveLetter = "F:",
            VolumeLabel = "ColdArchiveHDD",
            VolumeSerialNumber = "2222-BBBB",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Removable,
            TotalSizeBytes = 1_000_000,
            AvailableFreeSpaceBytes = 500_000,
            IsReady = true
        };

        await repository.SaveScanResultAsync(BuildSimpleScanResult(volOnline, @"E:\", "a.dat", 100));
        await repository.SaveScanResultAsync(BuildSimpleScanResult(volOffline, @"F:\", "b.dat", 200));

        // Simulate TravelSSD reconnected under a DIFFERENT drive letter G:, while ColdArchiveHDD is unplugged.
        var reconnectedOnline = volOnline with { RootPath = @"G:\", DriveLetter = "G:" };
        var catalogService = new StorageCatalogService(repository, new FakeDriveProvider([reconnectedOnline]));

        IReadOnlyList<CatalogVolumeStatus> volumeStatuses = await catalogService.GetCatalogVolumesAsync();
        IReadOnlyList<CatalogSnapshotStatus> snapshotStatuses = await catalogService.GetSnapshotsAsync();

        Assert.Equal(2, volumeStatuses.Count);

        CatalogVolumeStatus onlineStatus = Assert.Single(volumeStatuses, v => v.Volume.VolumeSerialNumber == "1111-AAAA");
        Assert.True(onlineStatus.IsOnline);
        Assert.Equal("G:", onlineStatus.CurrentDriveLetter);

        CatalogVolumeStatus offlineStatus = Assert.Single(volumeStatuses, v => v.Volume.VolumeSerialNumber == "2222-BBBB");
        Assert.False(offlineStatus.IsOnline);
        Assert.Null(offlineStatus.CurrentDriveLetter);

        CatalogSnapshotStatus offlineSnapshot = Assert.Single(snapshotStatuses, s => s.Snapshot.VolumeSerialNumber == "2222-BBBB");
        Assert.False(offlineSnapshot.IsVolumeOnline);
    }

    [Fact]
    public async Task SaveScanResultAsync_WhenCancelled_DoesNotLeavePartialSnapshots()
    {
        var repository = CreateRepository();
        var vol = new VolumeInfo
        {
            RootPath = @"H:\",
            DriveLetter = "H:",
            VolumeLabel = "CancelTest",
            VolumeSerialNumber = "CANC-0001",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Fixed,
            TotalSizeBytes = 10_000,
            AvailableFreeSpaceBytes = 5_000,
            IsReady = true
        };

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => repository.SaveScanResultAsync(BuildSimpleScanResult(vol, @"H:\", "x.bin", 50), cancellationToken: cts.Token));

        IReadOnlyList<SnapshotSummary> snapshots = await repository.GetSnapshotsAsync();
        Assert.Empty(snapshots);
    }

    private SqliteCatalogRepository CreateRepository() =>
        new(new SqliteCatalogOptions { DatabasePath = _dbPath, UseConnectionPooling = false });

    private static async Task<string> QueryJournalModeAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();
        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        object? result = await cmd.ExecuteScalarAsync();
        return Convert.ToString(result) ?? string.Empty;
    }

    private static ScanResult BuildSimpleScanResult(VolumeInfo volume, string rootPath, string fileName, long size)
    {
        var file = CreateFile(fileName, Path.Combine(rootPath, fileName), size, Path.GetExtension(fileName));
        var root = CreateDir(rootPath, rootPath, [file]);
        return new ScanResult(
            rootNode: root,
            targetPath: rootPath,
            volume: volume,
            totalFiles: 1,
            totalDirectories: 0,
            totalBytes: size,
            skippedErrorCount: 0,
            skippedReparsePointCount: 0,
            warnings: Array.Empty<ScanWarning>(),
            startedAtUtc: DateTime.UtcNow.AddSeconds(-1),
            completedAtUtc: DateTime.UtcNow);
    }

    private static FileNode CreateFile(string name, string fullPath, long size, string? ext) =>
        new(name, fullPath, false, size, size, 1, 0, DateTime.UtcNow, ext, false);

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

    private sealed class FakeDriveProvider(IReadOnlyList<VolumeInfo> volumes) : IDriveInfoProvider
    {
        public IReadOnlyList<VolumeInfo> GetAvailableVolumes() => volumes;
        public VolumeInfo? GetVolumeForPath(string path) => volumes.FirstOrDefault();
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
