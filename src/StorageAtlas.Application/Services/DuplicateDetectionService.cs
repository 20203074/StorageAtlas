using System.Diagnostics;
using System.Security;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

/// <summary>
/// Progressive 3-stage hash duplicate file detector.
/// Strictly read-only; skips locked/inaccessible files without aborting analysis.
/// </summary>
public sealed class DuplicateDetectionService : IDuplicateDetectionService
{
    private const int PartialHashSampleSizeBytes = 4096;
    private const int MaxRecordedWarnings = 10_000;

    private readonly IFileHashProvider _fileHashProvider;

    public DuplicateDetectionService(IFileHashProvider fileHashProvider)
    {
        _fileHashProvider = fileHashProvider ?? throw new ArgumentNullException(nameof(fileHashProvider));
    }

    public async Task<DuplicateAnalysisResult> FindDuplicatesAsync(
        FileNode rootNode,
        IProgress<DuplicateAnalysisProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rootNode);
        cancellationToken.ThrowIfCancellationRequested();

        var stopwatch = Stopwatch.StartNew();
        var warnings = new List<ScanWarning>();
        int skippedErrors = 0;

        // Stage 1: Group non-zero files by exact SizeBytes
        progress?.Report(new DuplicateAnalysisProgress(
            DuplicateDetectionStage.SizeGrouping,
            0,
            0,
            rootNode.FullPath,
            0,
            0,
            0));

        (long evaluatedFiles, List<List<FileNode>> sizeCandidateGroups) = await Task.Run(
            () => CollectStage1SizeCandidates(rootNode, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        long stage1CandidatesCount = 0;
        for (int i = 0; i < sizeCandidateGroups.Count; i++)
        {
            stage1CandidatesCount += sizeCandidateGroups[i].Count;
        }

        progress?.Report(new DuplicateAnalysisProgress(
            DuplicateDetectionStage.PartialHashing,
            0,
            stage1CandidatesCount,
            rootNode.FullPath,
            0,
            0,
            0));

        // Stage 2: Partial SHA-256 (head 4KB + tail 4KB; full file if <= 8KB)
        var partialCandidateGroups = new List<(long FileSize, string PartialHash, bool CoversEntireFile, List<FileNode> Files)>();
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

                try
                {
                    PartialHashResult partial = await _fileHashProvider
                        .ComputePartialSha256Async(file.FullPath, PartialHashSampleSizeBytes, cancellationToken)
                        .ConfigureAwait(false);

                    if (!byPartialHash.TryGetValue(partial.HashHex, out (bool CoversEntireFile, List<FileNode> Files) entry))
                    {
                        entry = (partial.CoversEntireFile, []);
                        byPartialHash[partial.HashHex] = entry;
                    }
                    else if (!partial.CoversEntireFile && entry.CoversEntireFile)
                    {
                        entry = (false, entry.Files);
                        byPartialHash[partial.HashHex] = entry;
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
                        skippedErrors));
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

        long stage2CandidatesCount = 0;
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

        // Stage 3: Full SHA-256 only for partial-hash matches whose files exceed 8KB
        var confirmedGroups = new List<DuplicateGroup>();
        long totalWastedBytes = 0;
        long stage3HashedCount = 0;
        long stage3Processed = 0;

        progress?.Report(new DuplicateAnalysisProgress(
            DuplicateDetectionStage.FullHashing,
            0,
            stage3WorkTotal,
            rootNode.FullPath,
            confirmedGroups.Count,
            totalWastedBytes,
            skippedErrors));

        for (int g = 0; g < partialCandidateGroups.Count; g++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (long fileSize, string partialHash, bool coversEntireFile, List<FileNode> candidateFiles) = partialCandidateGroups[g];

            if (coversEntireFile)
            {
                // Small files (<= 8KB) were already fully hashed in Stage 2.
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

                try
                {
                    string fullHash = await _fileHashProvider
                        .ComputeFullSha256Async(file.FullPath, cancellationToken)
                        .ConfigureAwait(false);
                    stage3HashedCount++;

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
                        skippedErrors));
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
            skippedErrors));

        return new DuplicateAnalysisResult(
            groups: confirmedGroups,
            evaluatedFileCount: evaluatedFiles,
            stage1CandidateCount: stage1CandidatesCount,
            stage2CandidateCount: stage2CandidatesCount,
            stage3HashedFileCount: stage3HashedCount,
            skippedErrorCount: skippedErrors,
            warnings: warnings,
            duration: stopwatch.Elapsed);
    }

    private static (long EvaluatedFiles, List<List<FileNode>> CandidateGroups) CollectStage1SizeCandidates(
        FileNode rootNode,
        CancellationToken cancellationToken)
    {
        var filesBySize = new Dictionary<long, List<FileNode>>();
        long evaluatedFiles = 0;

        var stack = new Stack<FileNode>();
        stack.Push(rootNode);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileNode current = stack.Pop();

            if (!current.IsDirectory)
            {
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

        // Process larger candidate groups first so progress immediately reflects highest impact items.
        candidateGroups.Sort(static (left, right) => right[0].SizeBytes.CompareTo(left[0].SizeBytes));

        return (evaluatedFiles, candidateGroups);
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
