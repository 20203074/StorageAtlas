using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;

namespace StorageAtlas.Tests;

public sealed class CleanupRecommendationServiceTests
{
    private static readonly DateTime ReferenceUtc = new(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
    private const long MB = 1024L * 1024L;

    [Fact]
    public async Task AnalyzeAsync_ExcludesProtectedPaths_AppliesAllFourRules_AndSortsBySizeDescending()
    {
        // Protected paths -> MUST NEVER be recommended
        var protectedTmp = CreateFile("win.tmp", @"C:\Windows\Temp\win.tmp", 300 * MB, ".tmp", ReferenceUtc.AddDays(-200));
        var protectedInstaller = CreateFile("setup.msi", @"C:\Program Files\Vendor\setup.msi", 250 * MB, ".msi", ReferenceUtc.AddDays(-100));
        var protectedRecycle = CreateFile("old.zip", @"D:\$Recycle.Bin\S-1-5-21\old.zip", 400 * MB, ".zip", ReferenceUtc.AddDays(-200));

        // 1. Temporary / Cache / Log / Dump (Safe)
        var crashDump = CreateFile("app.dmp", @"C:\Users\Alice\AppData\Local\CrashDumps\app.dmp", 50 * MB, ".dmp", ReferenceUtc.AddDays(-2));
        var cacheFile = CreateFile("chunk_01.dat", @"C:\Users\Alice\AppData\Local\MyApp\Cache\chunk_01.dat", 20 * MB, ".dat", ReferenceUtc.AddDays(-1));

        // 2. Old Installer (Review): >= 10MB in Downloads (even recent) OR >= 30 days
        var downloadsInstaller = CreateFile("ChromeSetup.exe", @"C:\Users\Alice\Downloads\ChromeSetup.exe", 80 * MB, ".exe", ReferenceUtc.AddDays(-3));
        var oldIsoInstaller = CreateFile("ubuntu.iso", @"D:\Software\ubuntu.iso", 600 * MB, ".iso", ReferenceUtc.AddDays(-45));
        var tinyToolInDownloads = CreateFile("tiny.exe", @"C:\Users\Alice\Downloads\tiny.exe", 2 * MB, ".exe", ReferenceUtc.AddDays(-60)); // < 10MB -> excluded

        // 3. Old Large Archive (Caution): >= 100MB & >= 90 days (.zip/.7z/.rar)
        var oldArchive = CreateFile("backup_2025.7z", @"D:\Backups\backup_2025.7z", 350 * MB, ".7z", ReferenceUtc.AddDays(-120));
        var recentArchive = CreateFile("fresh.zip", @"D:\Backups\fresh.zip", 200 * MB, ".zip", ReferenceUtc.AddDays(-10)); // < 90 days -> excluded

        // 4. Large Stale File (Review): >= 100MB & >= 180 days
        var largeStaleVideo = CreateFile("raw_footage.mkv", @"D:\Media\raw_footage.mkv", 500 * MB, ".mkv", ReferenceUtc.AddDays(-220));
        var largeRecentVideo = CreateFile("new_clip.mkv", @"D:\Media\new_clip.mkv", 500 * MB, ".mkv", ReferenceUtc.AddDays(-15)); // < 180 days -> excluded

        var root = new FileNode(
            "Root",
            @"C:\TestRoot",
            true,
            0,
            0,
            12,
            0,
            ReferenceUtc,
            null,
            false,
            [
                protectedTmp,
                protectedInstaller,
                protectedRecycle,
                crashDump,
                cacheFile,
                downloadsInstaller,
                oldIsoInstaller,
                tinyToolInDownloads,
                oldArchive,
                recentArchive,
                largeStaleVideo,
                largeRecentVideo
            ]);

        var service = new CleanupRecommendationService(new ProtectedPathPolicy());
        CleanupRecommendationReport report = await service.AnalyzeAsync(root, ReferenceUtc);

        // Protected paths excluded completely
        Assert.Equal(3L, report.ExcludedProtectedFilesCount);
        Assert.DoesNotContain(report.Items, r => r.File.FullPath.StartsWith(@"C:\Windows", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(report.Items, r => r.File.FullPath.StartsWith(@"C:\Program Files", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(report.Items, r => r.File.FullPath.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase));

        // Exactly 6 valid recommendations: oldIso (600MB), largeStale (500MB), oldArchive (350MB), downloadsInstaller (80MB), crashDump (50MB), cacheFile (20MB)
        Assert.Equal(6L, report.TotalRecommendedFiles);
        Assert.Equal((600 + 500 + 350 + 80 + 50 + 20) * MB, report.TotalReclaimableBytes);
        Assert.Equal(6, report.Items.Count);

        // Verify descending size order + exact rule/safety mappings
        Assert.Equal("ubuntu.iso", report.Items[0].File.Name);
        Assert.Equal(CleanupRuleKind.OldInstaller, report.Items[0].RuleKind);
        Assert.Equal(CleanupSafetyLevel.Review, report.Items[0].SafetyLevel);
        Assert.False(string.IsNullOrWhiteSpace(report.Items[0].Reason));

        Assert.Equal("raw_footage.mkv", report.Items[1].File.Name);
        Assert.Equal(CleanupRuleKind.LargeStaleFile, report.Items[1].RuleKind);
        Assert.Equal(CleanupSafetyLevel.Review, report.Items[1].SafetyLevel);

        Assert.Equal("backup_2025.7z", report.Items[2].File.Name);
        Assert.Equal(CleanupRuleKind.OldLargeArchive, report.Items[2].RuleKind);
        Assert.Equal(CleanupSafetyLevel.Caution, report.Items[2].SafetyLevel);

        Assert.Equal("ChromeSetup.exe", report.Items[3].File.Name);
        Assert.Equal(CleanupRuleKind.OldInstaller, report.Items[3].RuleKind);
        Assert.Equal(CleanupSafetyLevel.Review, report.Items[3].SafetyLevel);

        Assert.Equal("app.dmp", report.Items[4].File.Name);
        Assert.Equal(CleanupRuleKind.TemporaryOrCache, report.Items[4].RuleKind);
        Assert.Equal(CleanupSafetyLevel.Safe, report.Items[4].SafetyLevel);

        Assert.Equal("chunk_01.dat", report.Items[5].File.Name);
        Assert.Equal(CleanupRuleKind.TemporaryOrCache, report.Items[5].RuleKind);
        Assert.Equal(CleanupSafetyLevel.Safe, report.Items[5].SafetyLevel);

        // Verify 4 rule summaries
        Assert.Equal(4, report.RuleSummaries.Count);
        Assert.Equal(2L, report.RuleSummaries.Single(s => s.RuleKind == CleanupRuleKind.TemporaryOrCache).FileCount);
        Assert.Equal(2L, report.RuleSummaries.Single(s => s.RuleKind == CleanupRuleKind.OldInstaller).FileCount);
        Assert.Equal(1L, report.RuleSummaries.Single(s => s.RuleKind == CleanupRuleKind.LargeStaleFile).FileCount);
        Assert.Equal(1L, report.RuleSummaries.Single(s => s.RuleKind == CleanupRuleKind.OldLargeArchive).FileCount);
    }

    private static FileNode CreateFile(string name, string fullPath, long size, string? ext, DateTime lastWriteUtc) =>
        new(name, fullPath, false, size, size, 1, 0, lastWriteUtc, ext, false);
}
