using System.IO;
using StorageAtlas.Application.Models;
using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Tests;

public sealed class StorageAnalysisServiceTests
{
    private readonly StorageAnalysisService _service = new();

    [Fact]
    public void GetLargeFiles_ReturnsDescendingTopFiles_AndSupportsDirectVsRecursiveScope()
    {
        var fileA = CreateFile("a.bin", @"D:\Root\a.bin", 500);
        var fileB = CreateFile("b.mp4", @"D:\Root\Sub\b.mp4", 5_000);
        var fileC = CreateFile("c.iso", @"D:\Root\Sub\Deep\c.iso", 2_000);
        var fileD = CreateFile("d.txt", @"D:\Root\d.txt", 100);

        var deep = new FileNode("Deep", @"D:\Root\Sub\Deep", true, 2_000, 2_000, 1, 0, DateTime.UtcNow, null, false, [fileC]);
        var sub = new FileNode("Sub", @"D:\Root\Sub", true, 7_000, 5_000, 2, 1, DateTime.UtcNow, null, false, [fileB, deep]);
        var root = new FileNode("Root", @"D:\Root", true, 7_600, 600, 4, 2, DateTime.UtcNow, null, false, [sub, fileA, fileD]);

        // Recursive top 2
        IReadOnlyList<LargeFileEntry> top2Recursive = _service.GetLargeFiles(root, maxCount: 2, includeSubdirectories: true);
        Assert.Equal(2, top2Recursive.Count);
        Assert.Equal("b.mp4", top2Recursive[0].File.Name);
        Assert.Equal("Sub", top2Recursive[0].RelativeFolder);
        Assert.Equal("c.iso", top2Recursive[1].File.Name);
        Assert.Equal(@"Sub\Deep", top2Recursive[1].RelativeFolder);

        // Direct only
        IReadOnlyList<LargeFileEntry> directOnly = _service.GetLargeFiles(root, maxCount: 10, includeSubdirectories: false);
        Assert.Equal(2, directOnly.Count);
        Assert.Equal("a.bin", directOnly[0].File.Name);
        Assert.Equal("(현재 폴더)", directOnly[0].RelativeFolder);
        Assert.Equal("d.txt", directOnly[1].File.Name);
    }

    private static FileNode CreateFile(string name, string fullPath, long sizeBytes) =>
        new(
            name: name,
            fullPath: fullPath,
            isDirectory: false,
            sizeBytes: sizeBytes,
            directFilesSizeBytes: sizeBytes,
            fileCount: 1,
            directoryCount: 0,
            lastModifiedUtc: DateTime.UtcNow,
            extension: Path.GetExtension(name),
            isProtected: false);
}
