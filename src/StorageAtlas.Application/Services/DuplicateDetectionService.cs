using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;

namespace StorageAtlas.Application.Services;

/// <summary>
/// Progressive 3-stage hash duplicate file detector with optional protected-path exclusion
/// and SQLite-backed partial/full SHA-256 hash caching.
/// Strictly read-only; skips locked/inaccessible files without aborting analysis.
/// </summary>
public sealed class DuplicateDetectionService : IDuplicateDetectionService
{
    private const int PartialHashSampleSizeBytes = 4096;
    private const int MaxRecordedWarnings = 10_000;

    private static readonly IReadOnlyDictionary<string, FileHashCacheEntry> EmptyCache =
        new Dictionary<string, FileHashCacheEntry>(StringComparer.OrdinalIgnoreCase);

    private readonly IFileHashProvider _fileHashProvider;
    private readonly IProtectedPathPolicy _protectedPathPolicy;
    private readonly IFileHashCacheRepository? _hashCacheRepository;

    public DuplicateDetectionService(
        IFileHashProvider fileHashProvider,
        IProtectedPathPolicy? protectedPathPolicy = null,
        IFileHashCacheRepository? hashCacheRepository = null)
    {
        _fileHashProvider = fileHashProvider ?? throw new ArgumentNullException(nameof(fileHashProvider));
        _protectedPathPolicy = protectedPathPolicy ?? new ProtectedPathPolicy();
        _hashCacheRepository = hashCacheRepository;
    }

    public Task<DuplicateAnalysisResult> FindDuplicatesAsync(
        FileNode rootNode,
        IProgress<DuplicateAnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return FindDuplicatesAsync(rootNode, excludeProtectedPaths: true, progress, cancellationToken);
    }

    public async Task<DuplicateAnalysisResult> FindDuplicatesAsync(
        FileNode rootNode,
        bool excludeProtectedPaths,
        IProgress<DuplicateAnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rootNode);
        cancellationToken.ThrowIfCancellationRequested();

        var stopwatch = Stopwatch.StartNew();
        var warnings = new List<ScanWarning>();
        int skippedErrors = 0;
        long cacheHitCount = 0;

        // Stage 1: Group non-zero files by exact SizeBytes (excluding protected paths when requested)
        progress?.Report(new DuplicateAnalysisProgress(
            DuplicateDetectionStage.SizeGrouping,
            0,
            0,
            rootNode.FullPath,
            0,
            0,
            0,
            CacheHitCount: 0,
            ExcludedProtectedFileCount: 0));

        (long evaluatedFiles, long excludedProtectedFiles, List<List<FileNode>> sizeCandidateGroups) = await Task.Run(
            () => CollectStage1SizeCandidates(rootNode, excludeProtectedPaths, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        long stage1CandidatesCount = 0;
        var stage1CandidatePaths = new List<string>();
        for (int i = 0; i < sizeCandidateGroups.Count; i++)
        {
            List<FileNode> group = sizeCandidateGroups[i];
            stage1CandidatesCount += group.Count;
            for (int j = 0; j < group.Count; j++)
            {
                stage1CandidatePaths.Add(group[j].FullPath);
            }
        }

        // Prefetch cached hashes for all Stage 1 candidates in a single batched SQLite lookup
        IReadOnlyDictionary<string, FileHashCacheEntry> cachedByPath =
            _hashCacheRepository is not null && stage1CandidatePaths.Count > 0
                ? await _hashCacheRepository.GetByPathsAsync(stage1CandidatePaths, cancellationToken).ConfigureAwait(false)
                : EmptyCache;

        var cacheUpdates = new Dictionary<string, FileHashCacheEntry>(StringComparer.OrdinalIgnoreCase);

        progress?.Report(new DuplicateAnalysisProgress(
            DuplicateDetectionStage.PartialHashing,
            0,
            stage1CandidatesCount,
            rootNode.FullPath,
            0,
            0,
            0,
            CacheHitCount: cacheHitCount,
            ExcludedProtectedFileCount: excludedProtectedFiles));

        var partialCandidateGroups = new List<(long FileSize, string PartialHash, bool CoversEntireFile, List<FileNode> Files)>();
        var confirmedGroups = new List<DuplicateGroup>();
        long stage2CandidatesCount = 0;
        long stage3HashedCount = 0;
        long totalWastedBytes = 0;

        try
        {
            // Stage 2: Partial SHA-256 (head 4KB + tail 4KB; full file if <= 8KB) — cache-first
            long partialProcessed = 0;
            long lastProgressMs = 0;

            for (int g = 0; g < sizeCandidateGroups.Count; g++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<FileNode> sizeGroup = sizeCandidateGroups[g];
                long fileSize = sizeGroup[0].SizeBytes;

                var byPartialHash = new Dictionary<string, (bool CoversEntireFile, List<FileNode> Files)>(StringComparer.Ordinal);

                for (int f = 0; f < sizeGroup.Count; f++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileNode file = sizeGroup[f];
                    long writeTicks = NormalizeUtcTicks(file.LastModifiedUtc);

                    try
                    {
                        string partialHash;
                        bool coversEntireFile;

                        if (TryGetValidCacheEntry(cachedByPath, file, writeTicks, out FileHashCacheEntry? cached) &&
                            !string.IsNullOrEmpty(cached.PartialSha256))
                        {
                            partialHash = cached.PartialSha256;
                            coversEntireFile = file.SizeBytes <= PartialHashSampleSizeBytes * 2L;
                            cacheHitCount++;
                        }
                        else
                        {
                            PartialHashResult computed = await _fileHashProvider
                                .ComputePartialSha256Async(file.FullPath, PartialHashSampleSizeBytes, cancellationToken)
                                .ConfigureAwait(false);

                            partialHash = computed.HashHex;
                            coversEntireFile = computed.CoversEntireFile;

                            cacheUpdates[file.FullPath] = new FileHashCacheEntry(
                                FullPath: file.FullPath,
                                SizeBytes: file.SizeBytes,
                                LastWriteTimeUtcTicks: writeTicks,
                                PartialSha256: partialHash,
                                FullSha256: coversEntireFile ? partialHash : null,
                                UpdatedAtUtc: DateTime.UtcNow);
                        }

                        if (!byPartialHash.TryGetValue(partialHash, out (bool CoversEntireFile, List<FileNode> Files) entry))
                        {
                            entry = (coversEntireFile, []);
                            byPartialHash[partialHash] = entry;
                        }
                        else if (!coversEntireFile && entry.CoversEntireFile)
                        {
                            entry = (false, entry.Files);
                            byPartialHash[partialHash] = entry;
                        }

                        entry.Files.Add(file);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (IsSkippableHashException(ex))
                    {
                        skippedErrors++;
                        AddWarning(warnings, file.FullPath, ex);
                    }

                    partialProcessed++;
                    if (progress is not null && ShouldReportProgress(stopwatch.ElapsedMilliseconds, ref lastProgressMs, partialProcessed, stage1CandidatesCount))
                    {
                        progress.Report(new DuplicateAnalysisProgress(
                            DuplicateDetectionStage.PartialHashing,
                            partialProcessed,
                            stage1CandidatesCount,
                            file.FullPath,
                            0,
                            0,
                            skippedErrors,
                            CacheHitCount: cacheHitCount,
                            ExcludedProtectedFileCount: excludedProtectedFiles));
                    }
                }

                foreach (KeyValuePair<string, (bool CoversEntireFile, List<FileNode> Files)> kvp in byPartialHash)
                {
                    if (kvp.Value.Files.Count >= 2)
                    {
                        partialCandidateGroups.Add((fileSize, kvp.Key, kvp.Value.CoversEntireFile, kvp.Value.Files));
                    }
                }
            }

            long stage3WorkTotal = 0;
            for (int i = 0; i < partialCandidateGroups.Count; i++)
            {
                int count = partialCandidateGroups[i].Files.Count;
                stage2CandidatesCount += count;
                if (!partialCandidateGroups[i].CoversEntireFile)
                {
                    stage3WorkTotal += count;
                }
            }

            // Stage 3: Full SHA-256 only for partial-hash matches whose files exceed 8KB — cache-first
            long stage3Processed = 0;

            progress?.Report(new DuplicateAnalysisProgress(
                DuplicateDetectionStage.FullHashing,
                0,
                stage3WorkTotal,
                rootNode.FullPath,
                confirmedGroups.Count,
                totalWastedBytes,
                skippedErrors,
                CacheHitCount: cacheHitCount,
                ExcludedProtectedFileCount: excludedProtectedFiles));

            for (int g = 0; g < partialCandidateGroups.Count; g++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (long fileSize, string partialHash, bool coversEntireFile, List<FileNode> candidateFiles) = partialCandidateGroups[g];

                if (coversEntireFile)
                {
                    candidateFiles.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath));
                    var smallGroup = new DuplicateGroup(partialHash, fileSize, candidateFiles);
                    confirmedGroups.Add(smallGroup);
                    totalWastedBytes += smallGroup.WastedBytes;
                    continue;
                }

                var byFullHash = new Dictionary<string, List<FileNode>>(StringComparer.Ordinal);

                for (int f = 0; f < candidateFiles.Count; f++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileNode file = candidateFiles[f];
                    long writeTicks = NormalizeUtcTicks(file.LastModifiedUtc);

                    try
                    {
                        string fullHash;

                        if (TryGetValidCacheEntry(cachedByPath, file, writeTicks, out FileHashCacheEntry? cached) &&
                            !string.IsNullOrEmpty(cached.FullSha256))
                        {
                            fullHash = cached.FullSha256;
                            cacheHitCount++;
                        }
                        else
                        {
                            fullHash = await _fileHashProvider
                                .ComputeFullSha256Async(file.FullPath, cancellationToken)
                                .ConfigureAwait(false);
                            stage3HashedCount++;

                            cacheUpdates[file.FullPath] = new FileHashCacheEntry(
                                FullPath: file.FullPath,
                                SizeBytes: file.SizeBytes,
                                LastWriteTimeUtcTicks: writeTicks,
                                PartialSha256: partialHash,
                                FullSha256: fullHash,
                                UpdatedAtUtc: DateTime.UtcNow);
                        }

                        if (!byFullHash.TryGetValue(fullHash, out List<FileNode>? bucket))
                        {
                            bucket = [];
                            byFullHash[fullHash] = bucket;
                        }

                        bucket.Add(file);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (IsSkippableHashException(ex))
                    {
                        skippedErrors++;
                        AddWarning(warnings, file.FullPath, ex);
                    }

                    stage3Processed++;
                    if (progress is not null && ShouldReportProgress(stopwatch.ElapsedMilliseconds, ref lastProgressMs, stage3Processed, stage3WorkTotal))
                    {
                        progress.Report(new DuplicateAnalysisProgress(
                            DuplicateDetectionStage.FullHashing,
                            stage3Processed,
                            stage3WorkTotal,
                            file.FullPath,
                            confirmedGroups.Count,
                            totalWastedBytes,
                            skippedErrors,
                            CacheHitCount: cacheHitCount,
                            ExcludedProtectedFileCount: excludedProtectedFiles));
                    }
                }

                foreach (KeyValuePair<string, List<FileNode>> kvp in byFullHash)
                {
                    if (kvp.Value.Count >= 2)
                    {
                        kvp.Value.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath));
                        var group = new DuplicateGroup(kvp.Key, fileSize, kvp.Value);
                        confirmedGroups.Add(group);
                        totalWastedBytes += group.WastedBytes;
                    }
                }
            }

            // Order duplicate groups by wasted space descending
            confirmedGroups.Sort(static (left, right) =>
            {
                int wastedCompare = right.WastedBytes.CompareTo(left.WastedBytes);
                if (wastedCompare != 0)
                {
                    return wastedCompare;
                }

                int sizeCompare = right.FileSizeBytes.CompareTo(left.FileSizeBytes);
                if (sizeCompare != 0)
                {
                    return sizeCompare;
                }

                return StringComparer.Ordinal.Compare(left.Sha256Hash, right.Sha256Hash);
            });

            stopwatch.Stop();

            progress?.Report(new DuplicateAnalysisProgress(
                DuplicateDetectionStage.Completed,
                stage3WorkTotal,
                stage3WorkTotal,
                rootNode.FullPath,
                confirmedGroups.Count,
                totalWastedBytes,
                skippedErrors,
                CacheHitCount: cacheHitCount,
                ExcludedProtectedFileCount: excludedProtectedFiles));
        }
        finally
        {
            if (_hashCacheRepository is not null && cacheUpdates.Count > 0)
            {
                await _hashCacheRepository
                    .UpsertBatchAsync(cacheUpdates.Values.ToList(), CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }

        return new DuplicateAnalysisResult(
            groups: confirmedGroups,
            evaluatedFileCount: evaluatedFiles,
            stage1CandidateCount: stage1CandidatesCount,
            stage2CandidateCount: stage2CandidatesCount,
            stage3HashedFileCount: stage3HashedCount,
            skippedErrorCount: skippedErrors,
            warnings: warnings,
            duration: stopwatch.Elapsed,
            cacheHitCount: cacheHitCount,
            excludedProtectedFileCount: excludedProtectedFiles);
    }

    private (long EvaluatedFiles, long ExcludedProtectedFiles, List<List<FileNode>> CandidateGroups) CollectStage1SizeCandidates(
        FileNode rootNode,
        bool excludeProtectedPaths,
        CancellationToken cancellationToken)
    {
        var filesBySize = new Dictionary<long, List<FileNode>>();
        long evaluatedFiles = 0;
        long excludedProtectedFiles = 0;

        var stack = new Stack<FileNode>();
        stack.Push(rootNode);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileNode current = stack.Pop();

            if (!current.IsDirectory)
            {
                if (excludeProtectedPaths && _protectedPathPolicy.IsProtected(current.FullPath))
                {
                    excludedProtectedFiles++;
                    continue;
                }

                evaluatedFiles++;
                if (current.SizeBytes > 0)
                {
                    if (!filesBySize.TryGetValue(current.SizeBytes, out List<FileNode>? bucket))
                    {
                        bucket = [];
                        filesBySize[current.SizeBytes] = bucket;
                    }

                    bucket.Add(current);
                }

                continue;
            }

            for (int i = 0; i < current.Children.Count; i++)
            {
                stack.Push(current.Children[i]);
            }
        }

        var candidateGroups = new List<List<FileNode>>();
        foreach (List<FileNode> bucket in filesBySize.Values)
        {
            if (bucket.Count >= 2)
            {
                candidateGroups.Add(bucket);
            }
        }

        candidateGroups.Sort(static (left, right) => right[0].SizeBytes.CompareTo(left[0].SizeBytes));

        return (evaluatedFiles, excludedProtectedFiles, candidateGroups);
    }

    private static bool TryGetValidCacheEntry(
        IReadOnlyDictionary<string, FileHashCacheEntry> cachedByPath,
        FileNode file,
        long normalizedWriteTicks,
        [NotNullWhen(true)] out FileHashCacheEntry? entry)
    {
        if (cachedByPath.TryGetValue(file.FullPath, out FileHashCacheEntry? candidate) &&
            candidate.SizeBytes == file.SizeBytes &&
            candidate.LastWriteTimeUtcTicks == normalizedWriteTicks)
        {
            entry = candidate;
            return true;
        }

        entry = null;
        return false;
    }

    private static long NormalizeUtcTicks(DateTime timestamp)
    {
        if (timestamp == DateTime.MinValue)
        {
            return 0L;
        }

        DateTime utc = timestamp.Kind == DateTimeKind.Utc ? timestamp : timestamp.ToUniversalTime();
        return utc.Ticks;
    }

    private static bool ShouldReportProgress(
        long elapsedMs,
        ref long lastProgressMs,
        long processed,
        long total)
    {
        if (processed == 1 || processed >= total || (elapsedMs - lastProgressMs) >= 80)
        {
            lastProgressMs = elapsedMs;
            return true;
        }

        return false;
    }

    private static bool IsSkippableHashException(Exception ex) =>
        ex is UnauthorizedAccessException
            or SecurityException
            or PathTooLongException
            or FileNotFoundException
            or DirectoryNotFoundException
            or IOException;

    private static void AddWarning(List<ScanWarning> warnings, string filePath, Exception ex)
    {
        if (warnings.Count >= MaxRecordedWarnings)
        {
            return;
        }

        ScanSkipReason reason = ex switch
        {
            UnauthorizedAccessException or SecurityException => ScanSkipReason.AccessDenied,
            PathTooLongException => ScanSkipReason.PathTooLong,
            FileNotFoundException or DirectoryNotFoundException => ScanSkipReason.NotFound,
            IOException => ScanSkipReason.IoError,
            _ => ScanSkipReason.Other
        };

        warnings.Add(new ScanWarning(filePath, reason, ex.Message, DateTime.UtcNow));
    }
}
