using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using StorageAtlas.Domain.Models;
using StorageAtlas.Infrastructure.Scanning;

namespace StorageAtlas.Tests;

public sealed class FileSystemScannerTests : IDisposable
{
    private readonly string _workspaceRoot;
    private readonly List<string> _junctionPathsToRemove = [];
    private readonly List<(string Path, FileSystemAccessRule Rule)> _aclRulesToRestore = [];

    public FileSystemScannerTests()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            $"StorageAtlas_Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
    }

    [Fact]
    public async Task ScanAsync_CalculatesCumulativeFolderSizesFileCountsAndSortOrderAccurately()
    {
        // Arrange
        string scanRoot = CreateSubDirectory("scan_root");
        WriteFileWithSize(Path.Combine(scanRoot, "root.bin"), 100);

        string smallDir = CreateSubDirectory(Path.Combine("scan_root", "SmallDir"));
        WriteFileWithSize(Path.Combine(smallDir, "s1.txt"), 50);

        string largeDir = CreateSubDirectory(Path.Combine("scan_root", "LargeDir"));
        WriteFileWithSize(Path.Combine(largeDir, "l1.bin"), 1_000);

        string nestedDir = CreateSubDirectory(Path.Combine("scan_root", "LargeDir", "Nested"));
        WriteFileWithSize(Path.Combine(nestedDir, "n1.bin"), 2_500);
        WriteFileWithSize(Path.Combine(nestedDir, "n2.bin"), 500);

        CreateSubDirectory(Path.Combine("scan_root", "EmptyDir"));

        var scanner = new FileSystemScanner();

        // Act
        ScanResult result = await scanner.ScanAsync(scanRoot);

        // Assert
        Assert.Equal(4_150L, result.TotalBytes);
        Assert.Equal(5L, result.TotalFiles);
        Assert.Equal(4L, result.TotalDirectories);
        Assert.Equal(0, result.SkippedErrorCount);
        Assert.Equal(0, result.SkippedReparsePointCount);

        FileNode root = result.RootNode;
        Assert.True(root.IsDirectory);
        Assert.Equal(4_150L, root.SizeBytes);
        Assert.Equal(100L, root.DirectFilesSizeBytes);
        Assert.Equal(5L, root.FileCount);
        Assert.Equal(4L, root.DirectoryCount);

        List<FileNode> childDirs = root.ChildDirectories.ToList();
        Assert.Equal(3, childDirs.Count);
        Assert.Equal("LargeDir", childDirs[0].Name);
        Assert.Equal(4_000L, childDirs[0].SizeBytes);
        Assert.Equal(3L, childDirs[0].FileCount);
        Assert.Equal(1L, childDirs[0].DirectoryCount);

        Assert.Equal("SmallDir", childDirs[1].Name);
        Assert.Equal(50L, childDirs[1].SizeBytes);
        Assert.Equal(1L, childDirs[1].FileCount);

        Assert.Equal("EmptyDir", childDirs[2].Name);
        Assert.Equal(0L, childDirs[2].SizeBytes);
        Assert.Equal(0L, childDirs[2].FileCount);

        FileNode nestedNode = Assert.Single(childDirs[0].ChildDirectories);
        Assert.Equal("Nested", nestedNode.Name);
        Assert.Equal(3_000L, nestedNode.SizeBytes);
        Assert.Equal(2L, nestedNode.FileCount);
        Assert.Equal("n1.bin", nestedNode.Children[0].Name);
        Assert.Equal("n2.bin", nestedNode.Children[1].Name);
    }

    [Fact]
    public async Task ScanAsync_SkipsReparsePointJunctions_PreventsDoubleCountingAndInfiniteLoop()
    {
        // Arrange
        string scanRoot = CreateSubDirectory("junction_scan_root");
        WriteFileWithSize(Path.Combine(scanRoot, "real.bin"), 1_024);

        string externalDir = CreateSubDirectory("external_target");
        WriteFileWithSize(Path.Combine(externalDir, "huge_outside.bin"), 65_536);

        string externalJunction = Path.Combine(scanRoot, "link_to_external");
        string loopJunction = Path.Combine(scanRoot, "link_loop_to_root");

        CreateDirectoryJunction(externalJunction, externalDir);
        CreateDirectoryJunction(loopJunction, scanRoot);

        var scanner = new FileSystemScanner();
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // Act
        ScanResult result = await scanner.ScanAsync(scanRoot, cancellationToken: timeoutCts.Token);

        // Assert
        Assert.Equal(1_024L, result.TotalBytes);
        Assert.Equal(1L, result.TotalFiles);
        Assert.Equal(0L, result.TotalDirectories);
        Assert.Equal(2, result.SkippedReparsePointCount);
        Assert.Equal(0, result.SkippedErrorCount);

        Assert.Contains(
            result.Warnings,
            w => w.Reason == ScanSkipReason.ReparsePoint &&
                 w.Path.Equals(externalJunction, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            result.Warnings,
            w => w.Reason == ScanSkipReason.ReparsePoint &&
                 w.Path.Equals(loopJunction, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ScanAsync_SkipsSymbolicLinks_WithoutFollowingTarget()
    {
        // Arrange
        string scanRoot = CreateSubDirectory("symlink_scan_root");
        WriteFileWithSize(Path.Combine(scanRoot, "real.bin"), 512);

        string outsideDir = CreateSubDirectory("symlink_outside_dir");
        string outsideFile = Path.Combine(outsideDir, "outside.bin");
        WriteFileWithSize(outsideFile, 32_768);

        string dirLinkPath = Path.Combine(scanRoot, "dir_symlink");
        string fileLinkPath = Path.Combine(scanRoot, "file_symlink.bin");

        int expectedSkippedReparsePoints = 0;

        if (TryCreateDirectorySymbolicLink(dirLinkPath, outsideDir))
        {
            expectedSkippedReparsePoints++;
        }
        else
        {
            // Fallback to NTFS junction on non-elevated Windows without Developer Mode enabled.
            CreateDirectoryJunction(dirLinkPath, outsideDir);
            expectedSkippedReparsePoints++;
        }

        if (TryCreateFileSymbolicLink(fileLinkPath, outsideFile))
        {
            expectedSkippedReparsePoints++;
        }

        var scanner = new FileSystemScanner();

        // Act
        ScanResult result = await scanner.ScanAsync(scanRoot);

        // Assert
        Assert.Equal(512L, result.TotalBytes);
        Assert.Equal(1L, result.TotalFiles);
        Assert.Equal(expectedSkippedReparsePoints, result.SkippedReparsePointCount);
        Assert.All(
            result.Warnings.Where(w => w.Reason == ScanSkipReason.ReparsePoint),
            w => Assert.Contains("ReparsePoint", w.Message, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ScanAsync_WhenPreCancelled_ThrowsOperationCanceledException()
    {
        string scanRoot = CreateSubDirectory("pre_cancel_root");
        WriteFileWithSize(Path.Combine(scanRoot, "a.bin"), 64);

        var scanner = new FileSystemScanner();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => scanner.ScanAsync(scanRoot, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task ScanAsync_WhenCancelledMidScan_StopsEarlyAndThrowsOperationCanceledException()
    {
        // Arrange: create multiple directories & files so progress reports fire deterministically.
        string scanRoot = CreateSubDirectory("mid_cancel_root");
        for (int dirIndex = 0; dirIndex < 30; dirIndex++)
        {
            string subDir = CreateSubDirectory(Path.Combine("mid_cancel_root", $"folder_{dirIndex:D2}"));
            for (int fileIndex = 0; fileIndex < 10; fileIndex++)
            {
                WriteFileWithSize(Path.Combine(subDir, $"file_{fileIndex:D2}.dat"), 128);
            }
        }

        var scanner = new FileSystemScanner();
        using var cts = new CancellationTokenSource();
        int reportCount = 0;
        long filesSeenAtCancel = 0;

        var progress = new SynchronousProgress<ScanProgress>(update =>
        {
            reportCount++;
            if (reportCount >= 3 && !cts.IsCancellationRequested)
            {
                filesSeenAtCancel = update.ScannedFilesCount;
                cts.Cancel();
            }
        });

        var options = new ScanOptions { ProgressReportInterval = TimeSpan.Zero };

        // Act & Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => scanner.ScanAsync(scanRoot, progress, options, cts.Token));

        Assert.True(reportCount >= 3);
        Assert.True(filesSeenAtCancel < 300, $"Expected cancellation before scanning all 300 files, saw {filesSeenAtCancel}.");
    }

    [Fact]
    public async Task ScanAsync_ReportsProgressMatchingFinalResult()
    {
        string scanRoot = CreateSubDirectory("progress_root");
        string subDir = CreateSubDirectory(Path.Combine("progress_root", "Sub"));
        WriteFileWithSize(Path.Combine(scanRoot, "f1.bin"), 300);
        WriteFileWithSize(Path.Combine(subDir, "f2.bin"), 700);

        var scanner = new FileSystemScanner();
        var reports = new List<ScanProgress>();
        var progress = new SynchronousProgress<ScanProgress>(reports.Add);
        var options = new ScanOptions { ProgressReportInterval = TimeSpan.Zero };

        ScanResult result = await scanner.ScanAsync(scanRoot, progress, options);

        Assert.NotEmpty(reports);
        ScanProgress last = reports[^1];
        Assert.Equal(result.TotalFiles, last.ScannedFilesCount);
        Assert.Equal(result.TotalBytes, last.ScannedBytes);
        Assert.False(string.IsNullOrWhiteSpace(last.CurrentPath));
    }

    [Fact]
    public async Task ScanAsync_SkipsInaccessibleDirectoryWithoutStopping_AndRecordsErrorWarning()
    {
        // Arrange
        string scanRoot = CreateSubDirectory("acl_scan_root");
        string accessibleDir = CreateSubDirectory(Path.Combine("acl_scan_root", "Accessible"));
        WriteFileWithSize(Path.Combine(accessibleDir, "ok.bin"), 256);

        string lockedDir = CreateSubDirectory(Path.Combine("acl_scan_root", "Locked"));
        WriteFileWithSize(Path.Combine(lockedDir, "secret.bin"), 4_096);

        DenyDirectoryReadForCurrentUser(lockedDir);

        var scanner = new FileSystemScanner();

        // Act
        ScanResult result = await scanner.ScanAsync(scanRoot);

        // Assert
        Assert.Equal(256L, result.TotalBytes);
        Assert.Equal(1L, result.TotalFiles);
        Assert.Equal(1, result.SkippedErrorCount);
        Assert.Contains(
            result.Warnings,
            w => w.Reason == ScanSkipReason.AccessDenied &&
                 w.Path.Equals(lockedDir, StringComparison.OrdinalIgnoreCase));
    }

    private string CreateSubDirectory(string relativePath)
    {
        string fullPath = Path.Combine(_workspaceRoot, relativePath);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    private static void WriteFileWithSize(string path, int byteCount)
    {
        byte[] data = new byte[byteCount];
        File.WriteAllBytes(path, data);
    }

    private void CreateDirectoryJunction(string junctionPath, string targetPath)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });

        Assert.NotNull(process);
        process.WaitForExit(5_000);
        Assert.Equal(0, process.ExitCode);
        _junctionPathsToRemove.Add(junctionPath);
    }

    private bool TryCreateDirectorySymbolicLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            _junctionPathsToRemove.Add(linkPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool TryCreateFileSymbolicLink(string linkPath, string targetPath)
    {
        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void DenyDirectoryReadForCurrentUser(string directoryPath)
    {
        SecurityIdentifier? currentUser = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(currentUser);

        var dirInfo = new DirectoryInfo(directoryPath);
        DirectorySecurity security = dirInfo.GetAccessControl();
        var denyRule = new FileSystemAccessRule(
            currentUser,
            FileSystemRights.ListDirectory | FileSystemRights.ReadData,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Deny);

        security.AddAccessRule(denyRule);
        dirInfo.SetAccessControl(security);
        _aclRulesToRestore.Add((directoryPath, denyRule));
    }

    public void Dispose()
    {
        foreach ((string path, FileSystemAccessRule rule) in _aclRulesToRestore)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    var dirInfo = new DirectoryInfo(path);
                    DirectorySecurity security = dirInfo.GetAccessControl();
                    security.RemoveAccessRule(rule);
                    dirInfo.SetAccessControl(security);
                }
            }
            catch
            {
                // Best-effort ACL restoration during test teardown.
            }
        }

        // Remove junctions/symlinks safely before recursive temp folder cleanup.
        foreach (string junctionPath in _junctionPathsToRemove)
        {
            try
            {
                if (Directory.Exists(junctionPath))
                {
                    Directory.Delete(junctionPath, recursive: false);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }

        try
        {
            if (Directory.Exists(_workspaceRoot))
            {
                Directory.Delete(_workspaceRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp folder cleanup.
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
