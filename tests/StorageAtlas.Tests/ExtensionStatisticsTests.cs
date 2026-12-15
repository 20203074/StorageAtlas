using System.IO;
using Microsoft.Data.Sqlite;
using StorageAtlas.Application.Services;
using StorageAtlas.Desktop.ViewModels;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;
using StorageAtlas.Infrastructure.Catalog;

namespace StorageAtlas.Tests;

public sealed class ExtensionStatisticsTests : IDisposable
{
    private readonly string _workspaceRoot;
    private readonly string _dbPath;
    private readonly StorageAnalysisService _analysisService = new();

    public ExtensionStatisticsTests()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            $"StorageAtlas_ExtStatsTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
        _dbPath = Path.Combine(_workspaceRoot, "catalog.db");
    }

    [Fact]
    public async Task AnalyzeExtensionsAsync_AggregatesTotalsNormalizesCaseSumsTo100PercentAndSortsDescending()
    {
        // Arrange: mixed-case extensions, extensionless file, nested folders
        var movie1 = CreateFile("movie1.MP4", @"D:\Root\Media\movie1.MP4", 5_000, ".MP4");
        var movie2 = CreateFile("movie2.mp4", @"D:\Root\Media\movie2.mp4", 3_000, ".mp4");
        var photo = CreateFile("photo.JPG", @"D:\Root\Media\photo.JPG", 1_000, ".JPG");
        var doc = CreateFile("spec.pdf", @"D:\Root\Docs\spec.pdf", 600, ".pdf");
        var readme = CreateFile("README", @"D:\Root\README", 400, null);

        var mediaDir = CreateDir("Media", @"D:\Root\Media", [movie1, movie2, photo]);
        var docsDir = CreateDir("Docs", @"D:\Root\Docs", [doc]);
        var root = CreateDir("Root", @"D:\Root", [mediaDir, docsDir, readme]);

        // Act
        ExtensionStatisticsReport report = await _analysisService.AnalyzeExtensionsAsync(root, includeSubdirectories: true);

        // Assert overall totals
        Assert.Equal(5L, report.TotalFiles);
        Assert.Equal(10_000L, report.TotalBytes);
        Assert.True(report.IncludedSubdirectories);

        // Assert categories sorted descending by TotalBytes and percentages sum to 100%
        Assert.Equal(4, report.Categories.Count);
        Assert.Equal(FileCategory.Video, report.Categories[0].Category);
        Assert.Equal(8_000L, report.Categories[0].TotalBytes);
        Assert.Equal(2L, report.Categories[0].FileCount);
        Assert.Equal(80.0, report.Categories[0].Percentage, precision: 6);

        Assert.Equal(FileCategory.Image, report.Categories[1].Category);
        Assert.Equal(1_000L, report.Categories[1].TotalBytes);

        Assert.Equal(FileCategory.Document, report.Categories[2].Category);
        Assert.Equal(600L, report.Categories[2].TotalBytes);

        Assert.Equal(FileCategory.Other, report.Categories[3].Category);
        Assert.Equal(400L, report.Categories[3].TotalBytes);

        Assert.Equal(100.0, report.Categories.Sum(c => c.Percentage), precision: 6);

        // Assert extensions normalized (.MP4 + .mp4 -> .mp4), extensionless -> "(없음)", sorted descending, sum 100%
        Assert.Equal(4, report.Extensions.Count);
        Assert.Equal(".mp4", report.Extensions[0].Extension);
        Assert.Equal(2L, report.Extensions[0].FileCount);
        Assert.Equal(8_000L, report.Extensions[0].TotalBytes);
        Assert.Equal(".jpg", report.Extensions[1].Extension);
        Assert.Equal(".pdf", report.Extensions[2].Extension);
        Assert.Equal("(없음)", report.Extensions[3].Extension);
        Assert.Equal(FileCategory.Other, report.Extensions[3].Category);
        Assert.Equal(100.0, report.Extensions.Sum(e => e.Percentage), precision: 6);
    }

    [Fact]
    public async Task AnalyzeExtensionsAsync_RespectsIncludeSubdirectoriesToggle()
    {
        var rootFile = CreateFile("root.txt", @"D:\Root\root.txt", 1_000, ".txt");
        var subVideo = CreateFile("clip.mkv", @"D:\Root\Sub\clip.mkv", 9_000, ".mkv");
        var subDir = CreateDir("Sub", @"D:\Root\Sub", [subVideo]);
        var root = CreateDir("Root", @"D:\Root", [subDir, rootFile]);

        ExtensionStatisticsReport recursive = await _analysisService.AnalyzeExtensionsAsync(root, includeSubdirectories: true);
        Assert.Equal(2L, recursive.TotalFiles);
        Assert.Equal(10_000L, recursive.TotalBytes);
        Assert.Equal(FileCategory.Video, recursive.Categories[0].Category);

        ExtensionStatisticsReport directOnly = await _analysisService.AnalyzeExtensionsAsync(root, includeSubdirectories: false);
        Assert.Equal(1L, directOnly.TotalFiles);
        Assert.Equal(1_000L, directOnly.TotalBytes);
        CategoryStatEntry onlyCat = Assert.Single(directOnly.Categories);
        Assert.Equal(FileCategory.Document, onlyCat.Category);
        Assert.Equal(100.0, onlyCat.Percentage, precision: 6);
    }

    [Fact]
    public async Task AnalyzeExtensionsAsync_AfterRemoveDeletedPaths_UpdatesStatisticsImmediately()
    {
        var video = CreateFile("big.mp4", @"D:\Root\big.mp4", 8_000, ".mp4");
        var code = CreateFile("app.cs", @"D:\Root\app.cs", 2_000, ".cs");
        var root = CreateDir("Root", @"D:\Root", [video, code]);

        ExtensionStatisticsReport before = await _analysisService.AnalyzeExtensionsAsync(root);
        Assert.Equal(2, before.Categories.Count);
        Assert.Equal(80.0, before.Categories[0].Percentage, precision: 6);

        FileNode pruned = _analysisService.RemoveDeletedPaths(
            root,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { video.FullPath });

        ExtensionStatisticsReport after = await _analysisService.AnalyzeExtensionsAsync(pruned);
        Assert.Equal(1L, after.TotalFiles);
        Assert.Equal(2_000L, after.TotalBytes);

        CategoryStatEntry remainingCat = Assert.Single(after.Categories);
        Assert.Equal(FileCategory.Code, remainingCat.Category);
        Assert.Equal(100.0, remainingCat.Percentage, precision: 6);

        ExtensionStatEntry remainingExt = Assert.Single(after.Extensions);
        Assert.Equal(".cs", remainingExt.Extension);
    }

    [Fact]
    public async Task AnalyzeExtensionsAsync_WorksIdenticallyOnOfflineSnapshotReloadedFromSqlite()
    {
        var video = CreateFile("film.mkv", @"E:\Archive\film.mkv", 6_000, ".mkv");
        var archive = CreateFile("backup.7z", @"E:\Archive\backup.7z", 4_000, ".7z");
        var root = CreateDir(@"E:\Archive", @"E:\Archive", [video, archive]);

        var volume = new VolumeInfo
        {
            RootPath = @"E:\",
            DriveLetter = "E:",
            VolumeLabel = "OfflineArchive",
            VolumeSerialNumber = "STAT-2026",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Removable,
            TotalSizeBytes = 100_000,
            AvailableFreeSpaceBytes = 50_000,
            IsReady = true
        };

        var scanResult = new ScanResult(root, @"E:\Archive", volume, 2, 0, 10_000, 0, 0, Array.Empty<ScanWarning>(), DateTime.UtcNow.AddSeconds(-1), DateTime.UtcNow);
        var repo = new SqliteCatalogRepository(new SqliteCatalogOptions { DatabasePath = _dbPath, UseConnectionPooling = false });

        SnapshotSummary saved = await repo.SaveScanResultAsync(scanResult);
        ScanResult? offlineLoaded = await repo.LoadSnapshotTreeAsync(saved.SnapshotId);

        Assert.NotNull(offlineLoaded);
        ExtensionStatisticsReport offlineStats = await _analysisService.AnalyzeExtensionsAsync(offlineLoaded.RootNode);

        Assert.Equal(2, offlineStats.Categories.Count);
        Assert.Equal(FileCategory.Video, offlineStats.Categories[0].Category);
        Assert.Equal(60.0, offlineStats.Categories[0].Percentage, precision: 6);
        Assert.Equal(FileCategory.Archive, offlineStats.Categories[1].Category);
        Assert.Equal(40.0, offlineStats.Categories[1].Percentage, precision: 6);
        Assert.Equal(100.0, offlineStats.Categories.Sum(c => c.Percentage), precision: 6);
    }

    [Fact]
    public async Task MainViewModel_CategoryFilterTogglesAndRefreshesStatsAfterDeletion()
    {
        var video = CreateFile("clip.mp4", @"Z:\Data\clip.mp4", 7_000, ".mp4");
        var image = CreateFile("pic.png", @"Z:\Data\pic.png", 3_000, ".png");
        var root = CreateDir(@"Z:\Data", @"Z:\Data", [video, image]);

        var volume = new VolumeInfo
        {
            RootPath = @"Z:\",
            DriveLetter = "Z:",
            VolumeLabel = "StatsDrive",
            VolumeSerialNumber = "STAT-9999",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Fixed,
            TotalSizeBytes = 100_000,
            AvailableFreeSpaceBytes = 90_000,
            IsReady = true
        };

        var scanResult = new ScanResult(root, @"Z:\Data", volume, 2, 0, 10_000, 0, 0, Array.Empty<ScanWarning>(), DateTime.UtcNow.AddSeconds(-1), DateTime.UtcNow);
        var logRepo = new SqliteDeletionLogRepository(new SqliteCatalogOptions { DatabasePath = _dbPath, UseConnectionPooling = false });
        var cleanupService = new StorageCleanupService(new FakeFileDeleter(), new ProtectedPathPolicy(), logRepo);

        var viewModel = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: _analysisService,
            cleanupService: cleanupService,
            confirmDeleteDialog: _ => true);

        viewModel.LoadDrives();
        await viewModel.StartScanAsync();
        await viewModel.RefreshExtensionStatisticsAsync();

        Assert.Equal(2, viewModel.ExtensionCategories.Count);
        Assert.Equal(2, viewModel.FilteredExtensionStats.Count);

        // Click Video category -> filters extension table to Video only
        CategoryStatItemViewModel videoCategory = viewModel.ExtensionCategories[0];
        Assert.Equal(FileCategory.Video, videoCategory.Category);
        viewModel.ToggleCategoryFilterCommand.Execute(videoCategory);

        Assert.True(viewModel.HasExtensionCategoryFilter);
        Assert.True(videoCategory.IsSelectedFilter);
        ExtensionStatItemViewModel filteredOnly = Assert.Single(viewModel.FilteredExtensionStats);
        Assert.Equal(".mp4", filteredOnly.Extension);

        // Click Video category again -> clears filter back to all extensions
        viewModel.ToggleCategoryFilterCommand.Execute(videoCategory);
        Assert.False(viewModel.HasExtensionCategoryFilter);
        Assert.Equal(2, viewModel.FilteredExtensionStats.Count);

        // Delete clip.mp4 -> extension statistics immediately update to 100% Image (.png)
        LargeFileItemViewModel videoRow = Assert.Single(viewModel.LargeFiles, f => f.Name == "clip.mp4");
        videoRow.IsSelectedForDeletion = true;
        await viewModel.DeleteSelectedLargeFilesAsync();
        await viewModel.RefreshExtensionStatisticsAsync();

        CategoryStatItemViewModel remainingCat = Assert.Single(viewModel.ExtensionCategories);
        Assert.Equal(FileCategory.Image, remainingCat.Category);
        Assert.Equal(100.0, remainingCat.Percentage, precision: 6);
        ExtensionStatItemViewModel remainingExt = Assert.Single(viewModel.FilteredExtensionStats);
        Assert.Equal(".png", remainingExt.Extension);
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

    private sealed class FakeFileDeleter : IFileDeleter
    {
        public Task<DeleteItemResult> MoveToRecycleBinAsync(
            string fullPath,
            long knownSizeBytes = 0,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeleteItemResult(fullPath, knownSizeBytes, DeleteItemStatus.MovedToRecycleBin, "휴지통 이동"));
    }

    private sealed class FakeScanService(VolumeInfo volume, ScanResult result) : IStorageScanService
    {
        public IReadOnlyList<VolumeInfo> GetConnectedVolumes() => [volume];
        public Task<ScanResult> ScanVolumeAsync(VolumeInfo targetVolume, IProgress<ScanProgress>? progress = null, ScanOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(result);
        public Task<ScanResult> ScanPathAsync(string targetPath, IProgress<ScanProgress>? progress = null, ScanOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(result);
    }
}
