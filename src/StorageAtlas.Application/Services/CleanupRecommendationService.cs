using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;

namespace StorageAtlas.Application.Services;

/// <summary>
/// Rule-based cleanup recommendation analyzer.
/// Unconditionally excludes protected paths defined by IProtectedPathPolicy.
/// </summary>
public sealed class CleanupRecommendationService : ICleanupRecommendationService
{
    private const long InstallerMinimumBytes = 10L * 1024 * 1024;    // 10 MB
    private const long LargeFileMinimumBytes = 100L * 1024 * 1024;   // 100 MB
    private const int InstallerMinimumAgeDays = 30;
    private const int ArchiveMinimumAgeDays = 90;
    private const int LargeStaleMinimumAgeDays = 180;

    private static readonly HashSet<string> TemporaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".bak", ".old", ".dmp", ".log"
    };

    private static readonly string[] TemporaryPathMarkers =
    [
        @"\Temp\",
        @"\Tmp\",
        @"\Cache\",
        @"\Caches\",
        @"\CrashDumps\",
        @"\Logs\"
    ];

    private static readonly string[] BrowserRootPathMarkers =
    [
        @"\Google\Chrome\User Data\",
        @"\Google\Chrome Beta\User Data\",
        @"\Google\Chrome Dev\User Data\",
        @"\Google\Chrome SxS\User Data\",
        @"\Microsoft\Edge\User Data\",
        @"\Microsoft\Edge Beta\User Data\",
        @"\Microsoft\Edge Dev\User Data\",
        @"\Microsoft\Edge SxS\User Data\",
        @"\Microsoft.MicrosoftEdge_",
        @"\EBWebView\",
        @".WebView2\",
        @"\BraveSoftware\Brave-Browser\User Data\",
        @"\BraveSoftware\Brave-Browser-Beta\User Data\",
        @"\BraveSoftware\Brave-Browser-Nightly\User Data\",
        @"\Naver\Naver Whale\User Data\",
        @"\Naver\Naver Whale Beta\User Data\",
        @"\Vivaldi\User Data\",
        @"\Opera Software\",
        @"\Mozilla\Firefox\Profiles\",
        @"\Mozilla\SeaMonkey\Profiles\",
        @"\Waterfox\Profiles\",
        @"\LibreWolf\Profiles\",
        @"\Floorp\Profiles\",
        @"\Zen\Profiles\",
        @"\Tor Browser\",
        @"\Chromium\User Data\",
        @"\Thorium\User Data\",
        @"\CentBrowser\User Data\",
        @"\SRWare Iron\User Data\",
        @"\Arc\User Data\",
        @"\Yandex\YandexBrowser\User Data\",
        @"\Samsung\Samsung Internet\",
        @"\ChromePortable\",
        @"\FirefoxPortable\",
        @"\EdgePortable\",
        @"\BravePortable\",
        @"\OperaPortable\",
        @"\VivaldiPortable\",
        @"\WhalePortable\"
    ];

    private static readonly string[] WindowsInternetCachePathMarkers =
    [
        @"\INetCache\",
        @"\INetCookies\",
        @"\WebCache\",
        @"\Temporary Internet Files\",
        @"\Microsoft\Internet Explorer\"
    ];

    /// <summary>
    /// Web-engine login/session/token storage paths that must NEVER fall into Safe TemporaryOrCache,
    /// even inside WebView2, Electron apps (Discord/Slack/Notion/Teams), or portable/custom browsers.
    /// </summary>
    private static readonly string[] GlobalWebLoginAndSessionPathMarkers =
    [
        @"\Local Storage\",
        @"\Session Storage\",
        @"\IndexedDB\",
        @"\WebStorage\",
        @"\sessionstore-backups\"
    ];

    /// <summary>
    /// Browser/Chromium/Firefox/CEF engine cache folders that must NEVER fall into Safe TemporaryOrCache,
    /// even outside standard installed browser roots (e.g., Canary, Portable, WebView2, Electron).
    /// </summary>
    private static readonly string[] GlobalWebEngineCachePathMarkers =
    [
        @"\Cache_Data\",
        @"\cache2\",
        @"\Code Cache\",
        @"\GPUCache\",
        @"\DawnCache\",
        @"\DawnGraphiteCache\",
        @"\DawnWebGPUCache\",
        @"\GrShaderCache\",
        @"\Service Worker\",
        @"\Media Cache\",
        @"\CefCache\",
        @"\CefSharp\"
    ];

    /// <summary>
    /// Unambiguously browser-specific login/cookie/session database filenames detected anywhere
    /// (including portable browsers and WebView2/Electron profiles).
    /// </summary>
    private static readonly HashSet<string> GlobalBrowserLoginFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cookies-journal",
        "Login Data",
        "Login Data For Account",
        "Login Data-journal",
        "Web Data",
        "Web Data-journal",
        "cookies.sqlite",
        "cookies.sqlite-wal",
        "cookies.sqlite-shm",
        "logins.json",
        "logins-backup.json",
        "sessionstore.jsonlz4",
        "recovery.jsonlz4",
        "recovery.baklz4"
    };

    private static readonly string[] BrowserLoginAndSessionPathMarkers =
    [
        @"\Local Storage\",
        @"\Session Storage\",
        @"\IndexedDB\",
        @"\Sessions\",
        @"\Network\",
        @"\Cookies\",
        @"\storage\",
        @"\sessionstore-backups\",
        @"\WebStorage\",
        @"\Sync Data\"
    ];

    private static readonly string[] BrowserCachePathMarkers =
    [
        @"\Cache\",
        @"\Caches\",
        @"\Cache_Data\",
        @"\cache2\",
        @"\Code Cache\",
        @"\GPUCache\",
        @"\DawnCache\",
        @"\DawnGraphiteCache\",
        @"\DawnWebGPUCache\",
        @"\GrShaderCache\",
        @"\ShaderCache\",
        @"\Service Worker\",
        @"\Media Cache\",
        @"\CrashDumps\",
        @"\Temp\",
        @"\Tmp\",
        @"\Logs\"
    ];

    private static readonly HashSet<string> BrowserLoginAndSessionFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cookies",
        "Cookies-journal",
        "Login Data",
        "Login Data For Account",
        "Login Data-journal",
        "Web Data",
        "Web Data-journal",
        "History",
        "History-journal",
        "Local State",
        "Preferences",
        "Secure Preferences",
        "cookies.sqlite",
        "cookies.sqlite-wal",
        "cookies.sqlite-shm",
        "logins.json",
        "logins-backup.json",
        "key4.db",
        "cert9.db",
        "places.sqlite",
        "webappsstore.sqlite",
        "formhistory.sqlite",
        "sessionstore.jsonlz4",
        "recovery.jsonlz4",
        "recovery.baklz4"
    };

    private static readonly HashSet<string> InstallerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".iso"
    };

    private static readonly string[] DownloadsPathMarkers =
    [
        @"\Downloads\",
        @"\다운로드\"
    ];

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar"
    };

    private readonly IProtectedPathPolicy _protectedPathPolicy;

    public CleanupRecommendationService(IProtectedPathPolicy? protectedPathPolicy = null)
    {
        _protectedPathPolicy = protectedPathPolicy ?? new ProtectedPathPolicy();
    }

    public Task<CleanupRecommendationReport> AnalyzeAsync(
        FileNode targetRoot,
        DateTime? referenceTimeUtc = null,
        int maxItems = 1000,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetRoot);
        cancellationToken.ThrowIfCancellationRequested();

        DateTime effectiveReferenceUtc = referenceTimeUtc?.ToUniversalTime() ?? DateTime.UtcNow;
        int effectiveMaxItems = Math.Max(0, maxItems);

        return Task.Run(
            () => AnalyzeInternal(targetRoot, effectiveReferenceUtc, effectiveMaxItems, cancellationToken),
            cancellationToken);
    }

    private CleanupRecommendationReport AnalyzeInternal(
        FileNode targetRoot,
        DateTime referenceUtc,
        int maxItems,
        CancellationToken cancellationToken)
    {
        var matches = new List<CleanupRecommendation>();
        var summaryBuckets = new Dictionary<CleanupRuleKind, (CleanupSafetyLevel Safety, long Count, long Bytes)>
        {
            [CleanupRuleKind.TemporaryOrCache] = (CleanupSafetyLevel.Safe, 0, 0),
            [CleanupRuleKind.BrowserCacheAndLoginData] = (CleanupSafetyLevel.Caution, 0, 0),
            [CleanupRuleKind.OldInstaller] = (CleanupSafetyLevel.Review, 0, 0),
            [CleanupRuleKind.LargeStaleFile] = (CleanupSafetyLevel.Review, 0, 0),
            [CleanupRuleKind.OldLargeArchive] = (CleanupSafetyLevel.Caution, 0, 0)
        };

        long totalRecommendedFiles = 0;
        long totalReclaimableBytes = 0;
        long excludedProtectedCount = 0;
        string baseFolderPath = targetRoot.FullPath.TrimEnd('\\', '/');

        var stack = new Stack<FileNode>();
        stack.Push(targetRoot);
        int visited = 0;

        while (stack.Count > 0)
        {
            FileNode current = stack.Pop();
            if (current.IsDirectory)
            {
                for (int i = 0; i < current.Children.Count; i++)
                {
                    stack.Push(current.Children[i]);
                }

                continue;
            }

            visited++;
            if ((visited & 2047) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            // Critical rule: never recommend protected paths for cleanup.
            if (_protectedPathPolicy.IsProtected(current.FullPath))
            {
                excludedProtectedCount++;
                continue;
            }

            if (current.SizeBytes <= 0)
            {
                continue;
            }

            CleanupRecommendation? recommendation = EvaluateFile(current, referenceUtc, baseFolderPath);
            if (recommendation is null)
            {
                continue;
            }

            totalRecommendedFiles++;
            totalReclaimableBytes += current.SizeBytes;

            (CleanupSafetyLevel safety, long count, long bytes) = summaryBuckets[recommendation.RuleKind];
            summaryBuckets[recommendation.RuleKind] = (safety, count + 1, bytes + current.SizeBytes);

            matches.Add(recommendation);
        }

        // Order by reclaimable size descending, then safer rules first
        matches.Sort(static (left, right) =>
        {
            int sizeCompare = right.File.SizeBytes.CompareTo(left.File.SizeBytes);
            if (sizeCompare != 0)
            {
                return sizeCompare;
            }

            int safetyCompare = left.SafetyLevel.CompareTo(right.SafetyLevel);
            if (safetyCompare != 0)
            {
                return safetyCompare;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(left.File.FullPath, right.File.FullPath);
        });

        List<CleanupRecommendation> limitedItems = maxItems > 0 && matches.Count > maxItems
            ? matches.GetRange(0, maxItems)
            : maxItems == 0
                ? []
                : matches;

        var ruleSummaries = new List<CleanupRuleSummary>(5)
        {
            ToSummary(CleanupRuleKind.TemporaryOrCache, summaryBuckets[CleanupRuleKind.TemporaryOrCache]),
            ToSummary(CleanupRuleKind.BrowserCacheAndLoginData, summaryBuckets[CleanupRuleKind.BrowserCacheAndLoginData]),
            ToSummary(CleanupRuleKind.OldInstaller, summaryBuckets[CleanupRuleKind.OldInstaller]),
            ToSummary(CleanupRuleKind.LargeStaleFile, summaryBuckets[CleanupRuleKind.LargeStaleFile]),
            ToSummary(CleanupRuleKind.OldLargeArchive, summaryBuckets[CleanupRuleKind.OldLargeArchive])
        };

        return new CleanupRecommendationReport(
            targetPath: targetRoot.FullPath,
            items: limitedItems,
            ruleSummaries: ruleSummaries,
            totalRecommendedFiles: totalRecommendedFiles,
            totalReclaimableBytes: totalReclaimableBytes,
            excludedProtectedFilesCount: excludedProtectedCount);
    }

    private static CleanupRecommendation? EvaluateFile(
        FileNode file,
        DateTime referenceUtc,
        string baseFolderPath)
    {
        string extension = string.IsNullOrWhiteSpace(file.Extension)
            ? Path.GetExtension(file.Name)
            : file.Extension;

        int inactiveDays = ComputeInactiveDays(file.LastModifiedUtc, referenceUtc);
        string relativeFolder = ComputeRelativeFolder(baseFolderPath, file.FullPath);

        // Rule 0 (Caution - evaluated BEFORE Safe temp/cache): Browser/Internet cache & login/session data.
        // Kept strictly out of the Safe bucket so deleting safe temp files never logs users out or wipes site convenience data.
        if (IsBrowserCacheOrLoginData(file.FullPath, file.Name, extension, out string browserReason))
        {
            return new CleanupRecommendation(
                File: file,
                RuleKind: CleanupRuleKind.BrowserCacheAndLoginData,
                SafetyLevel: CleanupSafetyLevel.Caution,
                Reason: browserReason,
                RelativeFolder: relativeFolder,
                InactiveDays: inactiveDays);
        }

        // Rule 1 (Safe): Temporary, cache, log, dump, backup files (non-browser)
        if (IsTemporaryOrCache(file.FullPath, extension, out string tempReason))
        {
            return new CleanupRecommendation(
                File: file,
                RuleKind: CleanupRuleKind.TemporaryOrCache,
                SafetyLevel: CleanupSafetyLevel.Safe,
                Reason: tempReason,
                RelativeFolder: relativeFolder,
                InactiveDays: inactiveDays);
        }

        // Rule 2 (Review): Old or Downloads installers (.exe, .msi, .msix, .iso >= 10MB)
        if (!string.IsNullOrEmpty(extension) &&
            InstallerExtensions.Contains(extension) &&
            file.SizeBytes >= InstallerMinimumBytes &&
            (IsInDownloadsFolder(file.FullPath) || inactiveDays >= InstallerMinimumAgeDays))
        {
            string reason = IsInDownloadsFolder(file.FullPath)
                ? "다운로드 폴더에 남아있는 대용량 설치 파일일 가능성이 높습니다."
                : $"30일 이상({inactiveDays:N0}일) 미수정된 설치 파일로 설치 완료 후 남아있을 가능성이 높습니다.";

            return new CleanupRecommendation(
                File: file,
                RuleKind: CleanupRuleKind.OldInstaller,
                SafetyLevel: CleanupSafetyLevel.Review,
                Reason: reason,
                RelativeFolder: relativeFolder,
                InactiveDays: inactiveDays);
        }

        // Rule 3 (Caution): Old large archives (.zip, .7z, .rar >= 100MB & >= 90 days)
        if (!string.IsNullOrEmpty(extension) &&
            ArchiveExtensions.Contains(extension) &&
            file.SizeBytes >= LargeFileMinimumBytes &&
            inactiveDays >= ArchiveMinimumAgeDays)
        {
            return new CleanupRecommendation(
                File: file,
                RuleKind: CleanupRuleKind.OldLargeArchive,
                SafetyLevel: CleanupSafetyLevel.Caution,
                Reason: $"90일 이상({inactiveDays:N0}일) 미수정된 대용량 압축 파일입니다. 압축 해제 후 원본이 남아있는지 확인을 권장합니다.",
                RelativeFolder: relativeFolder,
                InactiveDays: inactiveDays);
        }

        // Rule 4 (Review): Large stale files (>= 100MB & >= 180 days)
        if (file.SizeBytes >= LargeFileMinimumBytes && inactiveDays >= LargeStaleMinimumAgeDays)
        {
            return new CleanupRecommendation(
                File: file,
                RuleKind: CleanupRuleKind.LargeStaleFile,
                SafetyLevel: CleanupSafetyLevel.Review,
                Reason: $"100MB 이상 대용량 파일이 {inactiveDays:N0}일 동안 수정되지 않았습니다. 장기간 미사용 파일 여부를 확인하세요.",
                RelativeFolder: relativeFolder,
                InactiveDays: inactiveDays);
        }

        return null;
    }

    private static bool IsBrowserCacheOrLoginData(
        string fullPath,
        string fileName,
        string? extension,
        out string reason)
    {
        // 1. Windows system internet cache & cookie locations
        if (ContainsAnyMarker(fullPath, WindowsInternetCachePathMarkers))
        {
            bool isCookiesFolder = fullPath.Contains(@"\INetCookies\", StringComparison.OrdinalIgnoreCase);
            reason = isCookiesFolder
                ? "Windows 인터넷 쿠키·로그인 관련 정보입니다. 삭제 시 웹사이트 로그인 상태나 편의 설정이 초기화될 수 있으니 확인 후 삭제하세요."
                : "웹 브라우저·인터넷 캐시 데이터입니다. 자동 로그인 유지나 사이트 로딩 편의 정보와 연관될 수 있어 안전 범위에서 분리되었습니다.";
            return true;
        }

        // 2. Universal web-engine login/session storage folders & browser login DB filenames
        //    (covers WebView2, Electron apps such as Discord/Slack/Notion/Teams, Canary, and portable browsers)
        if (ContainsAnyMarker(fullPath, GlobalWebLoginAndSessionPathMarkers) ||
            GlobalBrowserLoginFileNames.Contains(fileName) ||
            (fileName.Equals("Cookies", StringComparison.OrdinalIgnoreCase) &&
             fullPath.Contains(@"\Network\", StringComparison.OrdinalIgnoreCase)))
        {
            reason = "브라우저·웹뷰 로그인·쿠키·세션 또는 자동완성 정보입니다. 삭제 시 사이트/앱 로그아웃이나 저장된 편의 정보가 초기화될 수 있으니 확인 후 삭제하세요.";
            return true;
        }

        // 3. Universal browser/Chromium/Firefox/CEF cache folders (e.g., Cache_Data, cache2, Code Cache, GPUCache)
        if (ContainsAnyMarker(fullPath, GlobalWebEngineCachePathMarkers))
        {
            reason = "웹 브라우저·웹뷰 엔진 캐시 데이터입니다. 자동 로그인 유지나 사이트 로딩 편의 정보와 연관될 수 있어 안전 범위에서 분리되었습니다.";
            return true;
        }

        // 4. Installed / Canary / Portable / WebView2 browser profile roots
        if (!ContainsAnyMarker(fullPath, BrowserRootPathMarkers))
        {
            reason = string.Empty;
            return false;
        }

        if (BrowserLoginAndSessionFileNames.Contains(fileName) ||
            ContainsAnyMarker(fullPath, BrowserLoginAndSessionPathMarkers))
        {
            reason = "브라우저·웹뷰 로그인·쿠키·세션 또는 자동완성 정보입니다. 삭제 시 사이트/앱 로그아웃이나 저장된 편의 정보가 초기화될 수 있으니 확인 후 삭제하세요.";
            return true;
        }

        if (ContainsAnyMarker(fullPath, BrowserCachePathMarkers) ||
            (!string.IsNullOrEmpty(extension) &&
             (TemporaryExtensions.Contains(extension) || extension.Equals(".ldb", StringComparison.OrdinalIgnoreCase))))
        {
            reason = "웹 브라우저·인터넷 캐시 데이터입니다. 자동 로그인 유지나 사이트 로딩 편의 정보와 연관될 수 있어 안전 범위에서 분리되었습니다.";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    private static bool ContainsAnyMarker(string fullPath, string[] markers)
    {
        for (int i = 0; i < markers.Length; i++)
        {
            if (fullPath.Contains(markers[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTemporaryOrCache(string fullPath, string? extension, out string reason)
    {
        if (!string.IsNullOrEmpty(extension) && TemporaryExtensions.Contains(extension))
        {
            reason = extension.ToLowerInvariant() switch
            {
                ".dmp" => "크래시 덤프 파일(.dmp)로 문제 분석이 끝났다면 안전하게 정리할 수 있습니다.",
                ".log" => "로그 파일(.log)로 이력 보관이 불필요하다면 안전하게 정리할 수 있습니다.",
                ".bak" or ".old" => "백업/구버전 임시 파일로 불필요 시 안전하게 정리할 수 있습니다.",
                _ => "임시 파일(.tmp/.temp)로 일반적으로 안전하게 정리할 수 있습니다."
            };
            return true;
        }

        foreach (string marker in TemporaryPathMarkers)
        {
            if (fullPath.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                reason = "임시 또는 캐시 폴더 내 파일로 앱이 필요 시 자동으로 재생성합니다.";
                return true;
            }
        }

        reason = string.Empty;
        return false;
    }

    private static bool IsInDownloadsFolder(string fullPath)
    {
        foreach (string marker in DownloadsPathMarkers)
        {
            if (fullPath.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int ComputeInactiveDays(DateTime lastModifiedUtc, DateTime referenceUtc)
    {
        if (lastModifiedUtc == DateTime.MinValue)
        {
            return 0;
        }

        DateTime normalized = lastModifiedUtc.Kind == DateTimeKind.Utc
            ? lastModifiedUtc
            : lastModifiedUtc.ToUniversalTime();

        double days = (referenceUtc - normalized).TotalDays;
        return days <= 0 ? 0 : (int)Math.Floor(days);
    }

    private static CleanupRuleSummary ToSummary(
        CleanupRuleKind kind,
        (CleanupSafetyLevel Safety, long Count, long Bytes) bucket) =>
        new(kind, bucket.Safety, bucket.Count, bucket.Bytes);

    private static string ComputeRelativeFolder(string baseFolderPath, string fileFullPath)
    {
        string? parentDirectory = Path.GetDirectoryName(fileFullPath);
        if (string.IsNullOrEmpty(parentDirectory))
        {
            return ".";
        }

        string trimmedParent = parentDirectory.TrimEnd('\\', '/');
        if (trimmedParent.Equals(baseFolderPath, StringComparison.OrdinalIgnoreCase))
        {
            return "(현재 폴더)";
        }

        if (trimmedParent.StartsWith(baseFolderPath, StringComparison.OrdinalIgnoreCase))
        {
            string relative = trimmedParent[baseFolderPath.Length..].TrimStart('\\', '/');
            return string.IsNullOrEmpty(relative) ? "(현재 폴더)" : relative;
        }

        return parentDirectory;
    }
}
