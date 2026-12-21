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

        // Verify 5 rule summaries (including BrowserCacheAndLoginData)
        Assert.Equal(5, report.RuleSummaries.Count);
        Assert.Equal(2L, report.RuleSummaries.Single(s => s.RuleKind == CleanupRuleKind.TemporaryOrCache).FileCount);
        Assert.Equal(0L, report.RuleSummaries.Single(s => s.RuleKind == CleanupRuleKind.BrowserCacheAndLoginData).FileCount);
        Assert.Equal(2L, report.RuleSummaries.Single(s => s.RuleKind == CleanupRuleKind.OldInstaller).FileCount);
        Assert.Equal(1L, report.RuleSummaries.Single(s => s.RuleKind == CleanupRuleKind.LargeStaleFile).FileCount);
        Assert.Equal(1L, report.RuleSummaries.Single(s => s.RuleKind == CleanupRuleKind.OldLargeArchive).FileCount);
    }

    [Fact]
    public async Task AnalyzeAsync_SeparatesBrowserCacheAndLoginDataFromSafeTemporaryCategory()
    {
        // Browser caches, cookies, login data, local storage (.log!), and Windows INetCache
        // MUST all be placed in BrowserCacheAndLoginData (Caution) and NEVER in TemporaryOrCache (Safe)
        var chromeCache = CreateFile("f_00012a", @"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_00012a", 45 * MB, "", ReferenceUtc.AddDays(-1));
        var chromeCookies = CreateFile("Cookies", @"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Network\Cookies", 8 * MB, "", ReferenceUtc.AddDays(-1));
        var chromeLoginData = CreateFile("Login Data", @"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Login Data", 4 * MB, "", ReferenceUtc.AddDays(-1));
        var chromeLocalStorageLog = CreateFile("000003.log", @"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Local Storage\leveldb\000003.log", 6 * MB, ".log", ReferenceUtc.AddDays(-1));
        var edgeCodeCache = CreateFile("script_cache", @"C:\Users\Alice\AppData\Local\Microsoft\Edge\User Data\Default\Code Cache\js\script_cache", 25 * MB, "", ReferenceUtc.AddDays(-2));
        var firefoxLogins = CreateFile("logins.json", @"C:\Users\Alice\AppData\Roaming\Mozilla\Firefox\Profiles\abc.default-release\logins.json", 2 * MB, ".json", ReferenceUtc.AddDays(-1));
        var firefoxCache = CreateFile("entry_01", @"C:\Users\Alice\AppData\Local\Mozilla\Firefox\Profiles\abc.default-release\cache2\entries\entry_01", 18 * MB, "", ReferenceUtc.AddDays(-1));
        var whaleCache = CreateFile("data_1", @"C:\Users\Alice\AppData\Local\Naver\Naver Whale\User Data\Default\Cache\Cache_Data\data_1", 12 * MB, "", ReferenceUtc.AddDays(-1));
        var windowsInetCache = CreateFile("index.dat", @"C:\Users\Alice\AppData\Local\Microsoft\Windows\INetCache\IE\index.dat", 10 * MB, ".dat", ReferenceUtc.AddDays(-1));

        // Non-browser app temp/cache files MUST stay in TemporaryOrCache (Safe)
        var nonBrowserCache = CreateFile("shader.bin", @"C:\Users\Alice\AppData\Local\MyGameApp\Cache\shader.bin", 30 * MB, ".bin", ReferenceUtc.AddDays(-1));
        var nonBrowserTemp = CreateFile("build.tmp", @"D:\Work\Temp\build.tmp", 15 * MB, ".tmp", ReferenceUtc.AddDays(-1));

        var root = new FileNode(
            "Root",
            @"C:\TestRoot",
            true,
            0,
            0,
            11,
            0,
            ReferenceUtc,
            null,
            false,
            [
                chromeCache,
                chromeCookies,
                chromeLoginData,
                chromeLocalStorageLog,
                edgeCodeCache,
                firefoxLogins,
                firefoxCache,
                whaleCache,
                windowsInetCache,
                nonBrowserCache,
                nonBrowserTemp
            ]);

        var service = new CleanupRecommendationService(new ProtectedPathPolicy());
        CleanupRecommendationReport report = await service.AnalyzeAsync(root, ReferenceUtc);

        List<CleanupRecommendation> browserItems = report.Items
            .Where(r => r.RuleKind == CleanupRuleKind.BrowserCacheAndLoginData)
            .ToList();
        List<CleanupRecommendation> safeTempItems = report.Items
            .Where(r => r.RuleKind == CleanupRuleKind.TemporaryOrCache)
            .ToList();

        Assert.Equal(9, browserItems.Count);
        Assert.All(browserItems, item =>
        {
            Assert.Equal(CleanupSafetyLevel.Caution, item.SafetyLevel);
            Assert.False(string.IsNullOrWhiteSpace(item.Reason));
        });

        Assert.Equal(2, safeTempItems.Count);
        Assert.All(safeTempItems, item => Assert.Equal(CleanupSafetyLevel.Safe, item.SafetyLevel));
        Assert.Contains(safeTempItems, item => item.File.Name == "shader.bin");
        Assert.Contains(safeTempItems, item => item.File.Name == "build.tmp");

        CleanupRuleSummary browserSummary = Assert.Single(
            report.RuleSummaries,
            s => s.RuleKind == CleanupRuleKind.BrowserCacheAndLoginData);
        Assert.Equal(9L, browserSummary.FileCount);
        Assert.Equal(CleanupSafetyLevel.Caution, browserSummary.SafetyLevel);
        Assert.Equal((45 + 8 + 4 + 6 + 25 + 2 + 18 + 12 + 10) * MB, browserSummary.TotalBytes);
    }

    [Fact]
    public async Task AnalyzeAsync_NeverLeaksWebView2ElectronCanaryPortableOrBrowserCachesIntoSafeTemporaryCategory()
    {
        // Previously leaky cases that MUST go to BrowserCacheAndLoginData (Caution) and NEVER TemporaryOrCache (Safe):
        var discordLocalStorageLog = CreateFile("000003.log", @"C:\Users\Alice\AppData\Roaming\discord\Local Storage\leveldb\000003.log", 8 * MB, ".log", ReferenceUtc.AddDays(-1));
        var notionSessionLog = CreateFile("000005.log", @"C:\Users\Alice\AppData\Roaming\Notion\Session Storage\000005.log", 6 * MB, ".log", ReferenceUtc.AddDays(-1));
        var slackIndexedDbLog = CreateFile("000004.log", @"C:\Users\Alice\AppData\Roaming\Slack\IndexedDB\https_app.slack.com_0.indexeddb.leveldb\000004.log", 5 * MB, ".log", ReferenceUtc.AddDays(-1));
        var slackCookies = CreateFile("Cookies", @"C:\Users\Alice\AppData\Roaming\Slack\Network\Cookies", 3 * MB, "", ReferenceUtc.AddDays(-1));
        var discordCodeCache = CreateFile("chunk_js", @"C:\Users\Alice\AppData\Roaming\discord\Code Cache\js\chunk_js", 12 * MB, "", ReferenceUtc.AddDays(-1));
        var discordGpuCache = CreateFile("data_0", @"C:\Users\Alice\AppData\Roaming\discord\GPUCache\data_0", 7 * MB, "", ReferenceUtc.AddDays(-1));
        var webView2Cache = CreateFile("f_000099", @"C:\Users\Alice\AppData\Local\Microsoft\Teams\EBWebView\Default\Cache\Cache_Data\f_000099", 15 * MB, "", ReferenceUtc.AddDays(-1));
        var webView2LocalLog = CreateFile("000007.log", @"C:\Users\Alice\AppData\Local\MyApp.exe.WebView2\EBWebView\Default\Local Storage\leveldb\000007.log", 4 * MB, ".log", ReferenceUtc.AddDays(-1));
        var chromeCanaryCache = CreateFile("f_canary", @"C:\Users\Alice\AppData\Local\Google\Chrome SxS\User Data\Default\Cache\f_canary", 20 * MB, "", ReferenceUtc.AddDays(-1));
        var edgeCanaryCachesPlural = CreateFile("cached_blob", @"C:\Users\Alice\AppData\Local\Microsoft\Edge SxS\User Data\Default\Caches\cached_blob", 9 * MB, "", ReferenceUtc.AddDays(-1));
        var chromeCachesPlural = CreateFile("blob_1", @"C:\Users\Alice\AppData\Local\Google\Chrome\User Data\Default\Caches\blob_1", 11 * MB, "", ReferenceUtc.AddDays(-1));
        var portableChromeCache = CreateFile("f_portable", @"D:\PortableApps\ChromePortable\Data\profile\Default\Cache\f_portable", 14 * MB, "", ReferenceUtc.AddDays(-1));
        var customDirFirefoxCookies = CreateFile("cookies.sqlite", @"D:\CustomProfile\cookies.sqlite", 2 * MB, ".sqlite", ReferenceUtc.AddDays(-1));
        var customDirFirefoxCache2 = CreateFile("entry_99", @"D:\CustomProfile\cache2\entries\entry_99", 16 * MB, "", ReferenceUtc.AddDays(-1));
        var whaleBetaTemp = CreateFile("temp_nav.tmp", @"C:\Users\Alice\AppData\Local\Naver\Naver Whale Beta\User Data\Default\Temp\temp_nav.tmp", 3 * MB, ".tmp", ReferenceUtc.AddDays(-1));

        // Pure non-browser app temp/log/cache MUST stay in TemporaryOrCache (Safe)
        var nonBrowserLog = CreateFile("server.log", @"D:\Projects\App\Logs\server.log", 10 * MB, ".log", ReferenceUtc.AddDays(-1));
        var nonBrowserCache = CreateFile("texture.bin", @"C:\Users\Alice\AppData\Local\MyGame\Caches\texture.bin", 25 * MB, ".bin", ReferenceUtc.AddDays(-1));

        var root = new FileNode(
            "Root",
            @"C:\TestRoot",
            true,
            0,
            0,
            17,
            0,
            ReferenceUtc,
            null,
            false,
            [
                discordLocalStorageLog,
                notionSessionLog,
                slackIndexedDbLog,
                slackCookies,
                discordCodeCache,
                discordGpuCache,
                webView2Cache,
                webView2LocalLog,
                chromeCanaryCache,
                edgeCanaryCachesPlural,
                chromeCachesPlural,
                portableChromeCache,
                customDirFirefoxCookies,
                customDirFirefoxCache2,
                whaleBetaTemp,
                nonBrowserLog,
                nonBrowserCache
            ]);

        var service = new CleanupRecommendationService(new ProtectedPathPolicy());
        CleanupRecommendationReport report = await service.AnalyzeAsync(root, ReferenceUtc);

        List<CleanupRecommendation> browserItems = report.Items
            .Where(r => r.RuleKind == CleanupRuleKind.BrowserCacheAndLoginData)
            .ToList();
        List<CleanupRecommendation> safeTempItems = report.Items
            .Where(r => r.RuleKind == CleanupRuleKind.TemporaryOrCache)
            .ToList();

        // All 15 web/browser/Electron/WebView2/Canary/Portable files MUST be in BrowserCacheAndLoginData (Caution)
        Assert.Equal(15, browserItems.Count);
        Assert.All(browserItems, item => Assert.Equal(CleanupSafetyLevel.Caution, item.SafetyLevel));

        // Zero leakage into Safe TemporaryOrCache: only the 2 non-browser files remain in Safe
        Assert.Equal(2, safeTempItems.Count);
        Assert.Contains(safeTempItems, item => item.File.Name == "server.log");
        Assert.Contains(safeTempItems, item => item.File.Name == "texture.bin");
        Assert.All(safeTempItems, item => Assert.Equal(CleanupSafetyLevel.Safe, item.SafetyLevel));

        // Confirm mutual exclusivity: no file path appears in more than one recommendation
        Assert.Equal(report.Items.Count, report.Items.Select(i => i.File.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    private static FileNode CreateFile(string name, string fullPath, long size, string? ext, DateTime lastWriteUtc) =>
        new(name, fullPath, false, size, size, 1, 0, lastWriteUtc, ext, false);
}
