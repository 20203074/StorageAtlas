using System.IO;
using Microsoft.Data.Sqlite;
using StorageAtlas.Application.Models;
using StorageAtlas.Application.Services;
using StorageAtlas.Desktop.ViewModels;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;
using StorageAtlas.Infrastructure.Catalog;

namespace StorageAtlas.Tests;

public sealed class ExtensionDrilldownAndWarningFilterTests : IDisposable
{
    private readonly string _workspaceRoot;
    private readonly string _dbPath;
    private readonly StorageAnalysisService _analysisService = new();

    public ExtensionDrilldownAndWarningFilterTests()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            $"StorageAtlas_DrilldownTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
        _dbPath = Path.Combine(_workspaceRoot, "catalog.db");
    }

    [Fact]
    public async Task GetFilesByFilterAsync_FiltersByCategoryOther_AndReturnsTopNOrderedBySizeDescending()
    {
        // Arrange: 10 "Other" files across root & subdirs + Video/Code decoys
        var subChildren = new List<FileNode>();
        long expectedOtherTotalBytes = 0;

        for (int i = 1; i <= 8; i++)
        {
            long size = i * 1_000L;
            expectedOtherTotalBytes += size;
            subChildren.Add(CreateFile($"blob_{i:D2}.custombin", $@"D:\Root\Sub\blob_{i:D2}.custombin", size, ".custombin"));
        }

        var noExtLarge = CreateFile("DATAFILE", @"D:\Root\Sub\DATAFILE", 25_000, null);
        var noExtSmall = CreateFile("LICENSE", @"D:\Root\LICENSE", 500, null);
        expectedOtherTotalBytes += 25_000 + 500;

        subChildren.Add(noExtLarge);
        subChildren.Add(CreateFile("movie.mp4", @"D:\Root\Sub\movie.mp4", 999_999, ".mp4"));

        var subDir = CreateDir("Sub", @"D:\Root\Sub", subChildren);
        var codeFile = CreateFile("Program.cs", @"D:\Root\Program.cs", 50_000, ".cs");
        var root = CreateDir("Root", @"D:\Root", [subDir, codeFile, noExtSmall]);

        // Act: request top 3 largest files in FileCategory.Other
        FilteredFilesResult result = await _analysisService.GetFilesByFilterAsync(
            root,
            category: FileCategory.Other,
            extension: null,
            includeSubdirectories: true,
            maxCount: 3);

        // Assert
        Assert.Equal(10L, result.TotalMatchingCount);
        Assert.Equal(expectedOtherTotalBytes, result.TotalMatchingBytes);
        Assert.Equal(3, result.Files.Count);

        Assert.Equal("DATAFILE", result.Files[0].File.Name);
        Assert.Equal(25_000L, result.Files[0].File.SizeBytes);
        Assert.Equal("(없음)", result.Files[0].NormalizedExtension);
        Assert.Equal(FileCategory.Other, result.Files[0].Category);

        Assert.Equal("blob_08.custombin", result.Files[1].File.Name);
        Assert.Equal(8_000L, result.Files[1].File.SizeBytes);

        Assert.Equal("blob_07.custombin", result.Files[2].File.Name);
        Assert.Equal(7_000L, result.Files[2].File.SizeBytes);
    }

    [Fact]
    public async Task GetFilesByFilterAsync_FiltersBySpecificExtensionIncludingNoExtensionAndCaseInsensitive()
    {
        var noExt1 = CreateFile("README", @"D:\Root\README", 300, null);
        var noExt2 = CreateFile("Makefile", @"D:\Root\Sub\Makefile", 1_200, null);
        var mp4Upper = CreateFile("A.MP4", @"D:\Root\Sub\A.MP4", 4_000, ".MP4");
        var mp4Lower = CreateFile("b.mp4", @"D:\Root\b.mp4", 9_000, ".mp4");
        var mkv = CreateFile("c.mkv", @"D:\Root\c.mkv", 20_000, ".mkv");

        var sub = CreateDir("Sub", @"D:\Root\Sub", [noExt2, mp4Upper]);
        var root = CreateDir("Root", @"D:\Root", [sub, mkv, mp4Lower, noExt1]);

        // Filter "(없음)"
        FilteredFilesResult noExtResult = await _analysisService.GetFilesByFilterAsync(
            root,
            category: null,
            extension: "(없음)",
            includeSubdirectories: true,
            maxCount: 50);

        Assert.Equal(2L, noExtResult.TotalMatchingCount);
        Assert.Equal(1_500L, noExtResult.TotalMatchingBytes);
        Assert.Equal("Makefile", noExtResult.Files[0].File.Name);
        Assert.Equal("README", noExtResult.Files[1].File.Name);

        // Filter ".MP4" case-insensitively
        FilteredFilesResult mp4Result = await _analysisService.GetFilesByFilterAsync(
            root,
            category: null,
            extension: "MP4",
            includeSubdirectories: true,
            maxCount: 50);

        Assert.Equal(2L, mp4Result.TotalMatchingCount);
        Assert.Equal(13_000L, mp4Result.TotalMatchingBytes);
        Assert.Equal("b.mp4", mp4Result.Files[0].File.Name);
        Assert.Equal("A.MP4", mp4Result.Files[1].File.Name);

        // Direct-only scope excludes Sub\A.MP4
        FilteredFilesResult mp4DirectOnly = await _analysisService.GetFilesByFilterAsync(
            root,
            category: null,
            extension: ".mp4",
            includeSubdirectories: false,
            maxCount: 50);

        FilteredFileEntry single = Assert.Single(mp4DirectOnly.Files);
        Assert.Equal("b.mp4", single.File.Name);
    }

    [Fact]
    public async Task GetFilesByFilterAsync_WhenCancelled_ThrowsOperationCanceledException()
    {
        var root = CreateDir("Root", @"D:\Root", [CreateFile("a.bin", @"D:\Root\a.bin", 100, ".bin")]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _analysisService.GetFilesByFilterAsync(root, FileCategory.Other, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task MainViewModel_DrilldownByCategoryAndExtension_AndRefreshesAfterRecycleBinDelete()
    {
        var mp4 = CreateFile("clip.mp4", @"Z:\Work\clip.mp4", 12_000, ".mp4");
        var mkv = CreateFile("movie.mkv", @"Z:\Work\movie.mkv", 8_000, ".mkv");
        var other1 = CreateFile("dump.xyz", @"Z:\Work\dump.xyz", 5_000, ".xyz");
        var other2 = CreateFile("NOEXT", @"Z:\Work\NOEXT", 2_000, null);
        var root = CreateDir(@"Z:\Work", @"Z:\Work", [mp4, mkv, other1, other2]);

        var volume = new VolumeInfo
        {
            RootPath = @"Z:\",
            DriveLetter = "Z:",
            VolumeLabel = "DrillDisk",
            VolumeSerialNumber = "DRIL-1010",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Fixed,
            TotalSizeBytes = 100_000,
            AvailableFreeSpaceBytes = 70_000,
            IsReady = true
        };

        var scanResult = new ScanResult(root, @"Z:\Work", volume, 4, 0, 27_000, 0, 0, Array.Empty<ScanWarning>(), DateTime.UtcNow.AddSeconds(-1), DateTime.UtcNow);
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

        // 1. Click "Other" category card -> drills down to dump.xyz & NOEXT
        CategoryStatItemViewModel otherCategory = Assert.Single(viewModel.ExtensionCategories, c => c.Category == FileCategory.Other);
        viewModel.ToggleCategoryFilterCommand.Execute(otherCategory);
        await viewModel.RefreshDrilldownFilesAsync();

        Assert.Equal(2, viewModel.DrilldownFiles.Count);
        Assert.Equal("dump.xyz", viewModel.DrilldownFiles[0].Name);
        Assert.Equal("NOEXT", viewModel.DrilldownFiles[1].Name);
        Assert.Contains("기타", viewModel.DrilldownFilterBadgeText);

        // 2. Click specific extension row "(없음)" -> drills down to NOEXT only
        ExtensionStatItemViewModel noExtRow = Assert.Single(viewModel.FilteredExtensionStats, e => e.Extension == "(없음)");
        viewModel.SelectedExtensionStat = noExtRow;
        await viewModel.RefreshDrilldownFilesAsync();

        FilteredFileItemViewModel noExtItem = Assert.Single(viewModel.DrilldownFiles);
        Assert.Equal("NOEXT", noExtItem.Name);
        Assert.Contains("(없음)", viewModel.DrilldownFilterBadgeText);

        // 3. Check NOEXT in drilldown list and delete via Recycle Bin flow -> list & stats immediately update
        noExtItem.IsSelectedForDeletion = true;
        Assert.True(viewModel.DeleteSelectedDrilldownFilesCommand.CanExecute(null));

        await viewModel.DeleteSelectedDrilldownFilesAsync();
        await viewModel.RefreshExtensionStatisticsAsync();
        await viewModel.RefreshDrilldownFilesAsync();

        Assert.Equal(3L, viewModel.ScannedFilesCount);
        Assert.DoesNotContain(viewModel.FilteredExtensionStats, e => e.Extension == "(없음)");
        Assert.DoesNotContain(viewModel.DrilldownFiles, f => f.Name == "NOEXT");
        Assert.Single(viewModel.DeletionLogs);
    }

    [Fact]
    public async Task MainViewModel_WarningsFilter_FiltersByReasonTypesAndSearchKeyword()
    {
        var root = CreateDir(@"Z:\", @"Z:\", [CreateFile("a.txt", @"Z:\a.txt", 100, ".txt")]);
        var volume = new VolumeInfo
        {
            RootPath = @"Z:\",
            DriveLetter = "Z:",
            VolumeLabel = "WarnDisk",
            VolumeSerialNumber = "WARN-2026",
            FileSystem = "NTFS",
            DriveType = VolumeDriveType.Fixed,
            TotalSizeBytes = 10_000,
            AvailableFreeSpaceBytes = 9_000,
            IsReady = true
        };

        DateTime now = DateTime.UtcNow;
        var warnings = new List<ScanWarning>
        {
            new(@"C:\System Volume Information", ScanSkipReason.AccessDenied, "Access to the path is denied.", now),
            new(@"C:\Users\All Users", ScanSkipReason.ReparsePoint, "ReparsePoint(디렉터리 심볼릭 링크/정션)를 스킵했습니다.", now),
            new(@"C:\Documents and Settings", ScanSkipReason.ReparsePoint, "ReparsePoint(디렉터리 심볼릭 링크/정션)를 스킵했습니다.", now),
            new(@"D:\VeryLongPath\deep\file.dat", ScanSkipReason.PathTooLong, "The specified path is too long.", now),
            new(@"E:\Unplugged\video.mp4", ScanSkipReason.IoError, "The device is not ready.", now)
        };

        var scanResult = new ScanResult(root, @"Z:\", volume, 1, 0, 100, 3, 2, warnings, now.AddSeconds(-1), now);
        var viewModel = new MainViewModel(
            scanService: new FakeScanService(volume, scanResult),
            analysisService: _analysisService);

        viewModel.LoadDrives();
        await viewModel.StartScanAsync();

        // Counts
        Assert.Equal(5, viewModel.TotalWarningsCount);
        Assert.Equal(1, viewModel.AccessDeniedWarningsCount);
        Assert.Equal(2, viewModel.ReparsePointWarningsCount);
        Assert.Equal(2, viewModel.PathOrIoWarningsCount);
        Assert.Equal(5, viewModel.Warnings.Count);

        // Hide symlink/junction warnings
        viewModel.HideReparsePointWarningsCommand.Execute(null);
        Assert.False(viewModel.ShowReparsePointWarnings);
        Assert.Equal(3, viewModel.Warnings.Count);
        Assert.DoesNotContain(viewModel.Warnings, w => w.Reason == ScanSkipReason.ReparsePoint);

        // Show AccessDenied only
        viewModel.ShowAccessDeniedOnlyCommand.Execute(null);
        ScanWarningItemViewModel onlyAccessDenied = Assert.Single(viewModel.Warnings);
        Assert.Equal(ScanSkipReason.AccessDenied, onlyAccessDenied.Reason);

        // Reset to all types and filter by search text (path match)
        viewModel.ShowAllWarningTypesCommand.Execute(null);
        Assert.Equal(5, viewModel.Warnings.Count);

        viewModel.WarningSearchText = "system volume";
        ScanWarningItemViewModel pathMatch = Assert.Single(viewModel.Warnings);
        Assert.Contains("System Volume Information", pathMatch.Path);

        // Filter by message text (case-insensitive)
        viewModel.WarningSearchText = "device is not ready";
        ScanWarningItemViewModel messageMatch = Assert.Single(viewModel.Warnings);
        Assert.Equal(ScanSkipReason.IoError, messageMatch.Reason);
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
            // Best-effort cleanup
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
