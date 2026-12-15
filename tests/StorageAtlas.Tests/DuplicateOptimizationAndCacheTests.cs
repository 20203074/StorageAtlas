using System.IO;
using Microsoft.Data.Sqlite;
using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;
using StorageAtlas.Infrastructure.Catalog;
using StorageAtlas.Infrastructure.Hashing;
using StorageAtlas.Infrastructure.Scanning;

namespace StorageAtlas.Tests;

public sealed class DuplicateOptimizationAndCacheTests : IDisposable
{
    private readonly string _workspaceRoot;
    private readonly string _dbPath;

    public DuplicateOptimizationAndCacheTests()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            $"StorageAtlas_DupOptTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
        _dbPath = Path.Combine(_workspaceRoot, "catalog.db");
    }

    [Fact]
    public async Task FindDuplicatesAsync_ExcludeProtectedPathsTrueVsFalse_ControlsSystemFileHashing()
    {
        DateTime now = DateTime.UtcNow;

        var winFile1 = new FileNode("sys1.dll", @"C:\Windows\System32\sys1.dll", false, 16_384, 16_384, 1, 0, now, ".dll", true);
        var winFile2 = new FileNode("sys2.dll", @"C:\Windows\SysWOW64\sys2.dll", false, 16_384, 16_384, 1, 0, now, ".dll", true);
        var progFile1 = new FileNode("lib1.dll", @"C:\Program Files\App\lib1.dll", false, 16_384, 16_384, 1, 0, now, ".dll", true);
        var userFile1 = new FileNode("photo1.bin", @"C:\Users\Alice\photo1.bin", false, 20_000, 20_000, 1, 0, now, ".bin", false);
        var userFile2 = new FileNode("photo2.bin", @"C:\Users\Alice\photo2.bin", false, 20_000, 20_000, 1, 0, now, ".bin", false);

        var root = new FileNode(
            @"C:\",
            @"C:\",
            true,
            winFile1.SizeBytes * 3 + userFile1.SizeBytes * 2,
            0,
            5,
            0,
            now,
            null,
            true,
            [winFile1, winFile2, progFile1, userFile1, userFile2]);

        var fakeHasher = new DeterministicFakeHashProvider();
        var detector = new DuplicateDetectionService(fakeHasher, new ProtectedPathPolicy());

        // 1. Default (excludeProtectedPaths = true): protected files are excluded before hashing
        DuplicateAnalysisResult excludedResult = await detector.FindDuplicatesAsync(root, excludeProtectedPaths: true);

        Assert.Equal(3L, excludedResult.ExcludedProtectedFileCount);
        DuplicateGroup onlyUserGroup = Assert.Single(excludedResult.Groups);
        Assert.Equal(20_000L, onlyUserGroup.FileSizeBytes);
        Assert.DoesNotContain(fakeHasher.PartialHashedPaths, p => p.Contains("Windows", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(fakeHasher.PartialHashedPaths, p => p.Contains("Program Files", StringComparison.OrdinalIgnoreCase));

        // 2. Explicit include (excludeProtectedPaths = false): protected files ARE included
        fakeHasher.ResetCounts();
        DuplicateAnalysisResult includedResult = await detector.FindDuplicatesAsync(root, excludeProtectedPaths: false);

        Assert.Equal(0L, includedResult.ExcludedProtectedFileCount);
        Assert.Equal(2, includedResult.Groups.Count);
        Assert.Contains(fakeHasher.PartialHashedPaths, p => p.Contains("Windows", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FindDuplicatesAsync_WithSqliteHashCache_HitsCacheOnSecondRunAndInvalidatesOnModification()
    {
        string scanDir = Path.Combine(_workspaceRoot, "cache_scan");
        Directory.CreateDirectory(scanDir);

        string fileA = Path.Combine(scanDir, "video_a.bin");
        string fileB = Path.Combine(scanDir, "video_b.bin");

        // > 8KB so both Stage 2 (partial) and Stage 3 (full) hashing execute
        byte[] payload = CreatePatternBytes(32_768, seed: 101);
        File.WriteAllBytes(fileA, payload);
        File.WriteAllBytes(fileB, payload);

        DateTime initialWriteUtc = new(2026, 06, 01, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(fileA, initialWriteUtc);
        File.SetLastWriteTimeUtc(fileB, initialWriteUtc);

        var scanner = new FileSystemScanner();
        var cacheRepo = new SqliteFileHashCacheRepository(
            new SqliteCatalogOptions { DatabasePath = _dbPath, UseConnectionPooling = false });
        var countingHasher = new CountingHashProvider(new Sha256FileHashProvider());
        var detector = new DuplicateDetectionService(countingHasher, new ProtectedPathPolicy(), cacheRepo);

        // --- Run 1: cold cache -> computes partial (2) + full (2) hashes and persists to SQLite ---
        ScanResult scan1 = await scanner.ScanAsync(scanDir);
        DuplicateAnalysisResult run1 = await detector.FindDuplicatesAsync(scan1.RootNode);

        Assert.Single(run1.Groups);
        Assert.Equal(32_768L, run1.TotalWastedBytes);
        Assert.Equal(0L, run1.CacheHitCount);
        Assert.Equal(2, countingHasher.PartialHashCalls);
        Assert.Equal(2, countingHasher.FullHashCalls);

        // --- Run 2: warm cache (files unchanged) -> ZERO disk hash provider calls! ---
        countingHasher.Reset();
        var progressReports = new List<DuplicateAnalysisProgress>();
        var progress = new SynchronousProgress<DuplicateAnalysisProgress>(progressReports.Add);

        ScanResult scan2 = await scanner.ScanAsync(scanDir);
        DuplicateAnalysisResult run2 = await detector.FindDuplicatesAsync(scan2.RootNode, progress);

        Assert.Single(run2.Groups);
        Assert.Equal(32_768L, run2.TotalWastedBytes);
        Assert.Equal(0, countingHasher.PartialHashCalls);
        Assert.Equal(0, countingHasher.FullHashCalls);
        Assert.Equal(4L, run2.CacheHitCount); // 2 partial hits + 2 full hits
        Assert.Contains(progressReports, p => p.CacheHitCount > 0);

        // --- Run 3: modify fileB (different content + newer LastWriteTimeUtc, same size) -> invalidates fileB only ---
        countingHasher.Reset();
        byte[] modifiedPayload = (byte[])payload.Clone();
        modifiedPayload[16_000] ^= 0xFF; // Change middle byte so partial matches, full differs!
        File.WriteAllBytes(fileB, modifiedPayload);
        File.SetLastWriteTimeUtc(fileB, initialWriteUtc.AddHours(2));

        ScanResult scan3 = await scanner.ScanAsync(scanDir);
        DuplicateAnalysisResult run3 = await detector.FindDuplicatesAsync(scan3.RootNode);

        // fileA hits cache for BOTH partial & full (2 hits); fileB misses cache and recalculates partial + full (1 + 1)
        Assert.Empty(run3.Groups);
        Assert.Equal(1, countingHasher.PartialHashCalls);
        Assert.Equal(1, countingHasher.FullHashCalls);
        Assert.Equal(2L, run3.CacheHitCount);

        // --- Run 4: modify fileB size -> Stage 1 no longer pairs them, zero new duplicates ---
        countingHasher.Reset();
        File.WriteAllBytes(fileB, CreatePatternBytes(40_000, seed: 202));
        ScanResult scan4 = await scanner.ScanAsync(scanDir);
        DuplicateAnalysisResult run4 = await detector.FindDuplicatesAsync(scan4.RootNode);
        Assert.Empty(run4.Groups);
        Assert.Equal(0, countingHasher.PartialHashCalls);
        Assert.Equal(0, countingHasher.FullHashCalls);
    }

    [Fact]
    public async Task SqliteFileHashCacheRepository_UpsertPreservesValidHashesAndInvalidatesOnMetadataChange()
    {
        var repo = new SqliteFileHashCacheRepository(
            new SqliteCatalogOptions { DatabasePath = _dbPath, UseConnectionPooling = false });

        string path = @"D:\Media\sample.mkv";
        long ticks1 = new DateTime(2026, 01, 01, 0, 0, 0, DateTimeKind.Utc).Ticks;
        long ticks2 = new DateTime(2026, 02, 01, 0, 0, 0, DateTimeKind.Utc).Ticks;

        // 1. Insert partial hash
        await repo.UpsertBatchAsync([
            new FileHashCacheEntry(path, 50_000, ticks1, "PARTIAL_V1", null, DateTime.UtcNow)
        ]);

        // 2. Upsert full hash with SAME metadata -> preserves PARTIAL_V1
        await repo.UpsertBatchAsync([
            new FileHashCacheEntry(path, 50_000, ticks1, null, "FULL_V1", DateTime.UtcNow)
        ]);

        IReadOnlyDictionary<string, FileHashCacheEntry> lookup1 = await repo.GetByPathsAsync([path.ToLowerInvariant()]);
        Assert.True(lookup1.TryGetValue(path, out FileHashCacheEntry? entry1));
        Assert.Equal("PARTIAL_V1", entry1.PartialSha256);
        Assert.Equal("FULL_V1", entry1.FullSha256);

        // 3. Upsert with CHANGED LastWriteTimeUtcTicks and only PartialSha256 -> clears stale FULL_V1
        await repo.UpsertBatchAsync([
            new FileHashCacheEntry(path, 50_000, ticks2, "PARTIAL_V2", null, DateTime.UtcNow)
        ]);

        IReadOnlyDictionary<string, FileHashCacheEntry> lookup2 = await repo.GetByPathsAsync([path]);
        Assert.True(lookup2.TryGetValue(path, out FileHashCacheEntry? entry2));
        Assert.Equal(ticks2, entry2.LastWriteTimeUtcTicks);
        Assert.Equal("PARTIAL_V2", entry2.PartialSha256);
        Assert.Null(entry2.FullSha256);
    }

    private static byte[] CreatePatternBytes(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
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

    private sealed class DeterministicFakeHashProvider : IFileHashProvider
    {
        public List<string> PartialHashedPaths { get; } = [];
        public List<string> FullHashedPaths { get; } = [];

        public void ResetCounts()
        {
            PartialHashedPaths.Clear();
            FullHashedPaths.Clear();
        }

        public Task<PartialHashResult> ComputePartialSha256Async(
            string filePath,
            int sampleSizeBytes = 4096,
            CancellationToken cancellationToken = default)
        {
            PartialHashedPaths.Add(filePath);
            string hash = filePath.Contains("photo", StringComparison.OrdinalIgnoreCase) ? "PARTIAL_USER" : "PARTIAL_SYS";
            return Task.FromResult(new PartialHashResult(hash, CoversEntireFile: false));
        }

        public Task<string> ComputeFullSha256Async(string filePath, CancellationToken cancellationToken = default)
        {
            FullHashedPaths.Add(filePath);
            string hash = filePath.Contains("photo", StringComparison.OrdinalIgnoreCase) ? "FULL_USER" : "FULL_SYS";
            return Task.FromResult(hash);
        }
    }

    private sealed class CountingHashProvider(IFileHashProvider inner) : IFileHashProvider
    {
        public int PartialHashCalls { get; private set; }
        public int FullHashCalls { get; private set; }

        public void Reset()
        {
            PartialHashCalls = 0;
            FullHashCalls = 0;
        }

        public Task<PartialHashResult> ComputePartialSha256Async(
            string filePath,
            int sampleSizeBytes = 4096,
            CancellationToken cancellationToken = default)
        {
            PartialHashCalls++;
            return inner.ComputePartialSha256Async(filePath, sampleSizeBytes, cancellationToken);
        }

        public Task<string> ComputeFullSha256Async(string filePath, CancellationToken cancellationToken = default)
        {
            FullHashCalls++;
            return inner.ComputeFullSha256Async(filePath, cancellationToken);
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
