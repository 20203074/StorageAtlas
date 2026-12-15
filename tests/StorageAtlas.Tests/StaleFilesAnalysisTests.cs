using StorageAtlas.Application.Models;
using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Tests;

public sealed class StaleFilesAnalysisTests
{
    private readonly StorageAnalysisService _service = new();
    private static readonly DateTime ReferenceUtc = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
    private const long TenMegabytes = 10L * 1024 * 1024;

    [Fact]
    public async Task FindStaleFilesAsync_EnforcesExactAgeAndSizeBoundaries()
    {
        // Exactly 90 days old & exactly 10 MB -> INCLUDED
        var exactBoundary = CreateFile(
            "exact_90d_10mb.bin",
            @"D:\Root\exact_90d_10mb.bin",
            TenMegabytes,
            lastWriteUtc: ReferenceUtc.AddDays(-90),
            lastAccessUtc: ReferenceUtc.AddDays(-1));

        // 89 days 23h 59m old & 50 MB -> EXCLUDED (too recent)
        var justUnderAge = CreateFile(
            "recent_89d_50mb.bin",
            @"D:\Root\recent_89d_50mb.bin",
            50L * 1024 * 1024,
            lastWriteUtc: ReferenceUtc.AddDays(-90).AddMinutes(1),
            lastAccessUtc: ReferenceUtc.AddDays(-200));

        // 180 days old & 10 MB - 1 byte -> EXCLUDED (too small)
        var justUnderSize = CreateFile(
            "old_180d_under10mb.bin",
            @"D:\Root\Sub\old_180d_under10mb.bin",
            TenMegabytes - 1,
            lastWriteUtc: ReferenceUtc.AddDays(-180),
            lastAccessUtc: ReferenceUtc.AddDays(-180));

        // 200 days old & 25 MB in subdirectory -> INCLUDED and ranked first by size
        var oldLargeSub = CreateFile(
            "old_200d_25mb.iso",
            @"D:\Root\Sub\old_200d_25mb.iso",
            25L * 1024 * 1024,
            lastWriteUtc: ReferenceUtc.AddDays(-200),
            lastAccessUtc: ReferenceUtc.AddDays(-200));

        var subDir = new FileNode("Sub", @"D:\Root\Sub", true, oldLargeSub.SizeBytes + justUnderSize.SizeBytes, oldLargeSub.SizeBytes + justUnderSize.SizeBytes, 2, 0, ReferenceUtc, null, false, [oldLargeSub, justUnderSize]);
        var root = new FileNode("Root", @"D:\Root", true, exactBoundary.SizeBytes + justUnderAge.SizeBytes + subDir.SizeBytes, exactBoundary.SizeBytes + justUnderAge.SizeBytes, 4, 1, ReferenceUtc, null, false, [justUnderAge, subDir, exactBoundary]);

        var criteria = new StaleFileCriteria(
            MinimumAgeDays: 90,
            MinimumSizeBytes: TenMegabytes,
            DateBasis: StaleFileDateBasis.LastWriteTimeUtc,
            IncludeSubdirectories: true,
            ReferenceTimeUtc: ReferenceUtc);

        StaleFilesResult result = await _service.FindStaleFilesAsync(root, criteria);

        Assert.Equal(2L, result.TotalMatchingCount);
        Assert.Equal(25L * 1024 * 1024 + TenMegabytes, result.TotalMatchingBytes);
        Assert.Equal(2, result.Files.Count);

        Assert.Equal("old_200d_25mb.iso", result.Files[0].File.Name);
        Assert.Equal(200, result.Files[0].InactiveDays);
        Assert.Equal("Sub", result.Files[0].RelativeFolder);

        Assert.Equal("exact_90d_10mb.bin", result.Files[1].File.Name);
        Assert.Equal(90, result.Files[1].InactiveDays);
        Assert.Equal("(현재 폴더)", result.Files[1].RelativeFolder);
    }

    [Fact]
    public async Task FindStaleFilesAsync_RespectsLastWriteVsLastAccessDateBasis_AndDirectScope()
    {
        var oldWriteRecentAccess = CreateFile(
            "old_write_recent_access.dat",
            @"D:\Root\old_write_recent_access.dat",
            TenMegabytes,
            lastWriteUtc: ReferenceUtc.AddDays(-120),
            lastAccessUtc: ReferenceUtc.AddDays(-5));

        var recentWriteOldAccess = CreateFile(
            "recent_write_old_access.dat",
            @"D:\Root\Sub\recent_write_old_access.dat",
            TenMegabytes,
            lastWriteUtc: ReferenceUtc.AddDays(-5),
            lastAccessUtc: ReferenceUtc.AddDays(-150));

        var sub = new FileNode("Sub", @"D:\Root\Sub", true, TenMegabytes, TenMegabytes, 1, 0, ReferenceUtc, null, false, [recentWriteOldAccess]);
        var root = new FileNode("Root", @"D:\Root", true, TenMegabytes * 2, TenMegabytes, 2, 1, ReferenceUtc, null, false, [oldWriteRecentAccess, sub]);

        // Default basis: LastWriteTimeUtc
        StaleFilesResult byWrite = await _service.FindStaleFilesAsync(
            root,
            new StaleFileCriteria(90, TenMegabytes, StaleFileDateBasis.LastWriteTimeUtc, IncludeSubdirectories: true, ReferenceTimeUtc: ReferenceUtc));

        StaleFileEntry writeMatch = Assert.Single(byWrite.Files);
        Assert.Equal("old_write_recent_access.dat", writeMatch.File.Name);
        Assert.Equal(120, writeMatch.InactiveDays);

        // Optional basis: LastAccessTimeUtc
        StaleFilesResult byAccess = await _service.FindStaleFilesAsync(
            root,
            new StaleFileCriteria(90, TenMegabytes, StaleFileDateBasis.LastAccessTimeUtc, IncludeSubdirectories: true, ReferenceTimeUtc: ReferenceUtc));

        StaleFileEntry accessMatch = Assert.Single(byAccess.Files);
        Assert.Equal("recent_write_old_access.dat", accessMatch.File.Name);
        Assert.Equal(150, accessMatch.InactiveDays);

        // Direct-only scope excludes subdirectory file
        StaleFilesResult byAccessDirectOnly = await _service.FindStaleFilesAsync(
            root,
            new StaleFileCriteria(90, TenMegabytes, StaleFileDateBasis.LastAccessTimeUtc, IncludeSubdirectories: false, ReferenceTimeUtc: ReferenceUtc));

        Assert.Empty(byAccessDirectOnly.Files);
    }

    private static FileNode CreateFile(
        string name,
        string fullPath,
        long sizeBytes,
        DateTime lastWriteUtc,
        DateTime lastAccessUtc) =>
        new(
            name: name,
            fullPath: fullPath,
            isDirectory: false,
            sizeBytes: sizeBytes,
            directFilesSizeBytes: sizeBytes,
            fileCount: 1,
            directoryCount: 0,
            lastModifiedUtc: lastWriteUtc,
            extension: System.IO.Path.GetExtension(name),
            isProtected: false,
            children: null,
            lastAccessedUtc: lastAccessUtc);
}
