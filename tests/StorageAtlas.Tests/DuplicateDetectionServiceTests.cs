using System.IO;
using StorageAtlas.Application.Services;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Infrastructure.Hashing;
using StorageAtlas.Infrastructure.Scanning;

namespace StorageAtlas.Tests;

public sealed class DuplicateDetectionServiceTests : IDisposable
{
    private readonly string _workspaceRoot;

    public DuplicateDetectionServiceTests()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            $"StorageAtlas_DupTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceRoot);
    }

    [Fact]
    public async Task FindDuplicatesAsync_UsesThreeStageFilter_ExcludesZeroByte_AndDistinguishesPartialVsFullMatches()
    {
        // Arrange
        string rootDir = Path.Combine(_workspaceRoot, "dup_root");
        string subA = Path.Combine(rootDir, "SubA");
        string subB = Path.Combine(rootDir, "SubB");
        Directory.CreateDirectory(subA);
        Directory.CreateDirectory(subB);

        // 1. Two 0-byte files -> MUST be excluded in Stage 1
        File.WriteAllBytes(Path.Combine(subA, "empty1.txt"), []);
        File.WriteAllBytes(Path.Combine(subB, "empty2.txt"), []);

        // 2. Unique size file -> excluded in Stage 1
        File.WriteAllBytes(Path.Combine(rootDir, "unique.bin"), CreatePatternBytes(12_345, seed: 7));

        // 3. Same size (20,000 B) but DIFFERENT head bytes -> filtered out at Stage 2 (must NOT enter Stage 3)
        byte[] diffHeadA = CreatePatternBytes(20_000, seed: 11);
        byte[] diffHeadB = CreatePatternBytes(20_000, seed: 22);
        File.WriteAllBytes(Path.Combine(subA, "same_size_diff_head_1.bin"), diffHeadA);
        File.WriteAllBytes(Path.Combine(subB, "same_size_diff_head_2.bin"), diffHeadB);

        // 4. Same size (24,576 B) + SAME head 4KB + SAME tail 4KB, but DIFFERENT middle bytes -> passes Stage 2, rejected in Stage 3!
        byte[] sameEdgesBase = CreatePatternBytes(24_576, seed: 33);
        byte[] sameEdgesDifferentMiddle = (byte[])sameEdgesBase.Clone();
        sameEdgesDifferentMiddle[12_000] ^= 0xFF; // Flip a middle byte outside head 4KB & tail 4KB
        File.WriteAllBytes(Path.Combine(subA, "same_edges_diff_mid_1.bin"), sameEdgesBase);
        File.WriteAllBytes(Path.Combine(subB, "same_edges_diff_mid_2.bin"), sameEdgesDifferentMiddle);

        // 5. Three truly identical 24,576 B files -> confirmed duplicate group! Wasted = (3 - 1) * 24,576 = 49,152 B
        byte[] trueLargeDup = CreatePatternBytes(24_576, seed: 44);
        File.WriteAllBytes(Path.Combine(rootDir, "dup_large_1.bin"), trueLargeDup);
        File.WriteAllBytes(Path.Combine(subA, "dup_large_2.bin"), trueLargeDup);
        File.WriteAllBytes(Path.Combine(subB, "dup_large_3.bin"), trueLargeDup);

        // 6. Two truly identical small files (1,024 B <= 8KB) -> confirmed duplicate group (reuses Stage 2 hash)! Wasted = 1,024 B
        byte[] trueSmallDup = CreatePatternBytes(1_024, seed: 55);
        File.WriteAllBytes(Path.Combine(subA, "dup_small_1.txt"), trueSmallDup);
        File.WriteAllBytes(Path.Combine(subB, "dup_small_2.txt"), trueSmallDup);

        var scanner = new FileSystemScanner();
        ScanResult scanResult = await scanner.ScanAsync(rootDir);

        var detector = new DuplicateDetectionService(new Sha256FileHashProvider());
        var stagesSeen = new List<DuplicateDetectionStage>();
        var progress = new SynchronousProgress<DuplicateAnalysisProgress>(p => stagesSeen.Add(p.Stage));

        // Act
        DuplicateAnalysisResult result = await detector.FindDuplicatesAsync(scanResult.RootNode, progress);

        // Assert
        Assert.Equal(2, result.Groups.Count);
        Assert.Equal(0, result.SkippedErrorCount);
        Assert.Equal(49_152L + 1_024L, result.TotalWastedBytes);
        Assert.Equal(5L, result.TotalDuplicateFiles);

        // Sorted by WastedBytes descending
        DuplicateGroup firstGroup = result.Groups[0];
        Assert.Equal(24_576L, firstGroup.FileSizeBytes);
        Assert.Equal(3, firstGroup.FileCount);
        Assert.Equal(49_152L, firstGroup.WastedBytes);
        Assert.All(firstGroup.Files, f => Assert.StartsWith("dup_large_", f.Name));

        DuplicateGroup secondGroup = result.Groups[1];
        Assert.Equal(1_024L, secondGroup.FileSizeBytes);
        Assert.Equal(2, secondGroup.FileCount);
        Assert.Equal(1_024L, secondGroup.WastedBytes);
        Assert.All(secondGroup.Files, f => Assert.StartsWith("dup_small_", f.Name));

        // Verify Stage 2 pruned diff-head pair (Stage 3 only hashed the 5 large partial-hash candidates: 2 same-edges + 3 true-large)
        Assert.Equal(9L, result.Stage1CandidateCount); // 2 diffHead + 2 sameEdges + 3 trueLarge + 2 trueSmall
        Assert.Equal(7L, result.Stage2CandidateCount); // 2 sameEdges + 3 trueLarge + 2 trueSmall
        Assert.Equal(5L, result.Stage3HashedFileCount); // Only >8KB partial-hash matches

        Assert.Contains(DuplicateDetectionStage.SizeGrouping, stagesSeen);
        Assert.Contains(DuplicateDetectionStage.PartialHashing, stagesSeen);
        Assert.Contains(DuplicateDetectionStage.FullHashing, stagesSeen);
        Assert.Contains(DuplicateDetectionStage.Completed, stagesSeen);
    }

    [Fact]
    public async Task FindDuplicatesAsync_WhenCancelledMidAnalysis_ThrowsOperationCanceledException()
    {
        string rootDir = Path.Combine(_workspaceRoot, "cancel_dups");
        Directory.CreateDirectory(rootDir);

        byte[] content = CreatePatternBytes(16_384, seed: 9);
        for (int i = 0; i < 12; i++)
        {
            File.WriteAllBytes(Path.Combine(rootDir, $"copy_{i:D2}.bin"), content);
        }

        var scanner = new FileSystemScanner();
        ScanResult scanResult = await scanner.ScanAsync(rootDir);

        using var cts = new CancellationTokenSource();
        var detector = new DuplicateDetectionService(new CancellingHashProvider(new Sha256FileHashProvider(), cts, cancelAfterCalls: 3));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => detector.FindDuplicatesAsync(scanResult.RootNode, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task FindDuplicatesAsync_SkipsLockedAndMissingFilesWithoutAborting()
    {
        string rootDir = Path.Combine(_workspaceRoot, "locked_dups");
        Directory.CreateDirectory(rootDir);

        byte[] payload = CreatePatternBytes(12_000, seed: 77);
        string validA = Path.Combine(rootDir, "valid_a.bin");
        string validB = Path.Combine(rootDir, "valid_b.bin");
        string lockedFile = Path.Combine(rootDir, "locked.bin");
        string missingFile = Path.Combine(rootDir, "missing.bin");

        File.WriteAllBytes(validA, payload);
        File.WriteAllBytes(validB, payload);
        File.WriteAllBytes(lockedFile, payload);

        // Lock lockedFile exclusively so Read fails with IOException
        using var lockStream = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var rootNode = new FileNode(
            "locked_dups",
            rootDir,
            true,
            48_000,
            48_000,
            4,
            0,
            DateTime.UtcNow,
            null,
            false,
            [
                new FileNode("valid_a.bin", validA, false, 12_000, 12_000, 1, 0, DateTime.UtcNow, ".bin", false),
                new FileNode("valid_b.bin", validB, false, 12_000, 12_000, 1, 0, DateTime.UtcNow, ".bin", false),
                new FileNode("locked.bin", lockedFile, false, 12_000, 12_000, 1, 0, DateTime.UtcNow, ".bin", false),
                new FileNode("missing.bin", missingFile, false, 12_000, 12_000, 1, 0, DateTime.UtcNow, ".bin", false)
            ]);

        var detector = new DuplicateDetectionService(new Sha256FileHashProvider());
        DuplicateAnalysisResult result = await detector.FindDuplicatesAsync(rootNode);

        DuplicateGroup group = Assert.Single(result.Groups);
        Assert.Equal(2, group.FileCount);
        Assert.Equal(12_000L, group.WastedBytes);
        Assert.Equal(2, result.SkippedErrorCount);
        Assert.Equal(2, result.Warnings.Count);
    }

    private static byte[] CreatePatternBytes(int length, int seed)
    {
        var buffer = new byte[length];
        var rng = new Random(seed);
        rng.NextBytes(buffer);
        return buffer;
    }

    public void Dispose()
    {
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

    private sealed class CancellingHashProvider(
        IFileHashProvider inner,
        CancellationTokenSource cts,
        int cancelAfterCalls) : IFileHashProvider
    {
        private int _calls;

        public Task<PartialHashResult> ComputePartialSha256Async(
            string filePath,
            int sampleSizeBytes = 4096,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _calls) >= cancelAfterCalls)
            {
                cts.Cancel();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return inner.ComputePartialSha256Async(filePath, sampleSizeBytes, cancellationToken);
        }

        public Task<string> ComputeFullSha256Async(string filePath, CancellationToken cancellationToken = default) =>
            inner.ComputeFullSha256Async(filePath, cancellationToken);
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
