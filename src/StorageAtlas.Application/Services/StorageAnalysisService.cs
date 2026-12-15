using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

/// <summary>
/// Read-only storage analysis operations over scanned FileNode trees.
/// </summary>
public sealed class StorageAnalysisService : IStorageAnalysisService
{
    private static readonly IComparer<FileNode> MinHeapComparer = Comparer<FileNode>.Create(
        static (left, right) =>
        {
            int sizeCompare = left.SizeBytes.CompareTo(right.SizeBytes);
            if (sizeCompare != 0)
            {
                return sizeCompare;
            }

            // Reverse path comparison so lexicographically smaller paths win ties when keeping top K.
            return StringComparer.OrdinalIgnoreCase.Compare(right.FullPath, left.FullPath);
        });

    public IReadOnlyList<FileNode> GetSortedChildDirectories(FileNode folderNode)
    {
        ArgumentNullException.ThrowIfNull(folderNode);

        return folderNode.Children
            .Where(static child => child.IsDirectory)
            .OrderByDescending(static dir => dir.SizeBytes)
            .ThenBy(static dir => dir.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<LargeFileEntry> GetLargeFiles(
        FileNode folderNode,
        int maxCount = 200,
        bool includeSubdirectories = true)
    {
        ArgumentNullException.ThrowIfNull(folderNode);

        if (maxCount <= 0)
        {
            return Array.Empty<LargeFileEntry>();
        }

        var topFilesHeap = new PriorityQueue<FileNode, FileNode>(Math.Min(maxCount + 1, 256), MinHeapComparer);

        if (!folderNode.IsDirectory)
        {
            topFilesHeap.Enqueue(folderNode, folderNode);
        }
        else if (!includeSubdirectories)
        {
            for (int i = 0; i < folderNode.Children.Count; i++)
            {
                FileNode child = folderNode.Children[i];
                if (!child.IsDirectory)
                {
                    AddToTopHeap(topFilesHeap, child, maxCount);
                }
            }
        }
        else
        {
            var stack = new Stack<FileNode>();
            stack.Push(folderNode);

            while (stack.Count > 0)
            {
                FileNode current = stack.Pop();
                for (int i = 0; i < current.Children.Count; i++)
                {
                    FileNode child = current.Children[i];
                    if (child.IsDirectory)
                    {
                        stack.Push(child);
                    }
                    else
                    {
                        AddToTopHeap(topFilesHeap, child, maxCount);
                    }
                }
            }
        }

        if (topFilesHeap.Count == 0)
        {
            return Array.Empty<LargeFileEntry>();
        }

        var sortedDescending = new List<FileNode>(topFilesHeap.Count);
        while (topFilesHeap.Count > 0)
        {
            sortedDescending.Add(topFilesHeap.Dequeue());
        }

        sortedDescending.Reverse();

        string baseFolderPath = folderNode.FullPath.TrimEnd('\\', '/');
        long referenceSize = folderNode.SizeBytes;

        var results = new List<LargeFileEntry>(sortedDescending.Count);
        for (int i = 0; i < sortedDescending.Count; i++)
        {
            FileNode file = sortedDescending[i];
            double percentage = referenceSize > 0
                ? Math.Clamp((double)file.SizeBytes / referenceSize * 100.0, 0.0, 100.0)
                : 0.0;

            results.Add(new LargeFileEntry(
                File: file,
                RelativeFolder: ComputeRelativeFolder(baseFolderPath, file.FullPath),
                PercentageOfSelectedFolder: percentage));
        }

        return results;
    }

    public Task<StaleFilesResult> FindStaleFilesAsync(
        FileNode folderNode,
        StaleFileCriteria criteria,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folderNode);
        ArgumentNullException.ThrowIfNull(criteria);

        if (criteria.MinimumAgeDays < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(criteria), "MinimumAgeDays must be non-negative.");
        }

        if (criteria.MinimumSizeBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(criteria), "MinimumSizeBytes must be non-negative.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(
            () => FindStaleFilesInternal(folderNode, criteria, progress, cancellationToken),
            cancellationToken);
    }

    public FileNode RemoveDeletedPaths(FileNode rootNode, IReadOnlySet<string> deletedPaths)
    {
        ArgumentNullException.ThrowIfNull(rootNode);
        ArgumentNullException.ThrowIfNull(deletedPaths);

        if (deletedPaths.Count == 0 || !rootNode.IsDirectory)
        {
            return rootNode;
        }

        var normalizedDeleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in deletedPaths)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                normalizedDeleted.Add(path.Trim().TrimEnd('\\'));
            }
        }

        if (normalizedDeleted.Count == 0)
        {
            return rootNode;
        }

        var rebuiltByOriginal = new Dictionary<FileNode, FileNode>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(FileNode Node, bool Visited)>();
        stack.Push((rootNode, false));

        while (stack.Count > 0)
        {
            (FileNode current, bool visited) = stack.Pop();
            if (!visited)
            {
                stack.Push((current, true));
                for (int i = current.Children.Count - 1; i >= 0; i--)
                {
                    FileNode child = current.Children[i];
                    if (child.IsDirectory && !IsDeletedPath(child.FullPath, normalizedDeleted))
                    {
                        stack.Push((child, false));
                    }
                }
            }
            else
            {
                var updatedChildren = new List<FileNode>(current.Children.Count);
                long cumulativeBytes = 0;
                long directFilesBytes = 0;
                long cumulativeFiles = 0;
                long cumulativeDirs = 0;
                bool anyChanged = false;

                for (int i = 0; i < current.Children.Count; i++)
                {
                    FileNode child = current.Children[i];
                    if (IsDeletedPath(child.FullPath, normalizedDeleted))
                    {
                        anyChanged = true;
                        continue;
                    }

                    FileNode effectiveChild = child;
                    if (child.IsDirectory && rebuiltByOriginal.TryGetValue(child, out FileNode? rebuiltDir))
                    {
                        if (!ReferenceEquals(rebuiltDir, child))
                        {
                            anyChanged = true;
                        }

                        effectiveChild = rebuiltDir;
                    }

                    updatedChildren.Add(effectiveChild);
                    cumulativeBytes += effectiveChild.SizeBytes;
                    if (effectiveChild.IsDirectory)
                    {
                        cumulativeFiles += effectiveChild.FileCount;
                        cumulativeDirs += 1 + effectiveChild.DirectoryCount;
                    }
                    else
                    {
                        directFilesBytes += effectiveChild.SizeBytes;
                        cumulativeFiles += 1;
                    }
                }

                if (!anyChanged)
                {
                    rebuiltByOriginal[current] = current;
                }
                else
                {
                    updatedChildren.Sort(static (left, right) =>
                    {
                        int sizeCompare = right.SizeBytes.CompareTo(left.SizeBytes);
                        if (sizeCompare != 0)
                        {
                            return sizeCompare;
                        }

                        if (left.IsDirectory != right.IsDirectory)
                        {
                            return left.IsDirectory ? -1 : 1;
                        }

                        return StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
                    });

                    rebuiltByOriginal[current] = new FileNode(
                        name: current.Name,
                        fullPath: current.FullPath,
                        isDirectory: true,
                        sizeBytes: cumulativeBytes,
                        directFilesSizeBytes: directFilesBytes,
                        fileCount: cumulativeFiles,
                        directoryCount: cumulativeDirs,
                        lastModifiedUtc: current.LastModifiedUtc,
                        extension: null,
                        isProtected: current.IsProtected,
                        children: updatedChildren,
                        lastAccessedUtc: current.LastAccessedUtc);
                }
            }
        }

        return rebuiltByOriginal.TryGetValue(rootNode, out FileNode? updatedRoot) ? updatedRoot : rootNode;
    }

    private static bool IsDeletedPath(string fullPath, HashSet<string> normalizedDeleted)
    {
        return normalizedDeleted.Contains(fullPath.Trim().TrimEnd('\\'));
    }

    private static StaleFilesResult FindStaleFilesInternal(
        FileNode folderNode,
        StaleFileCriteria criteria,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        DateTime referenceUtc = criteria.ReferenceTimeUtc?.ToUniversalTime() ?? DateTime.UtcNow;
        DateTime cutoffUtc = referenceUtc.AddDays(-criteria.MinimumAgeDays);
        int maxResults = Math.Max(0, criteria.MaxResults);

        var matches = new List<(FileNode File, DateTime ReferenceTimestampUtc)>();
        long totalMatchingCount = 0;
        long totalMatchingBytes = 0;
        int visitedFiles = 0;

        if (!folderNode.IsDirectory)
        {
            EvaluateStaleCandidate(folderNode, criteria, cutoffUtc, matches, ref totalMatchingCount, ref totalMatchingBytes);
        }
        else if (!criteria.IncludeSubdirectories)
        {
            for (int i = 0; i < folderNode.Children.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileNode child = folderNode.Children[i];
                if (!child.IsDirectory)
                {
                    visitedFiles++;
                    EvaluateStaleCandidate(child, criteria, cutoffUtc, matches, ref totalMatchingCount, ref totalMatchingBytes);
                }
            }
        }
        else
        {
            var stack = new Stack<FileNode>();
            stack.Push(folderNode);

            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileNode current = stack.Pop();

                for (int i = 0; i < current.Children.Count; i++)
                {
                    FileNode child = current.Children[i];
                    if (child.IsDirectory)
                    {
                        stack.Push(child);
                    }
                    else
                    {
                        visitedFiles++;
                        EvaluateStaleCandidate(child, criteria, cutoffUtc, matches, ref totalMatchingCount, ref totalMatchingBytes);

                        if (progress is not null && (visitedFiles % 500) == 0)
                        {
                            progress.Report(visitedFiles);
                        }
                    }
                }
            }
        }

        matches.Sort(static (left, right) =>
        {
            int sizeCompare = right.File.SizeBytes.CompareTo(left.File.SizeBytes);
            if (sizeCompare != 0)
            {
                return sizeCompare;
            }

            int timeCompare = left.ReferenceTimestampUtc.CompareTo(right.ReferenceTimestampUtc);
            if (timeCompare != 0)
            {
                return timeCompare;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(left.File.FullPath, right.File.FullPath);
        });

        int takeCount = maxResults > 0 ? Math.Min(matches.Count, maxResults) : 0;
        string baseFolderPath = folderNode.FullPath.TrimEnd('\\', '/');
        var entries = new List<StaleFileEntry>(takeCount);

        for (int i = 0; i < takeCount; i++)
        {
            (FileNode file, DateTime timestampUtc) = matches[i];
            int inactiveDays = Math.Max(0, (int)Math.Floor((referenceUtc - timestampUtc).TotalDays));

            entries.Add(new StaleFileEntry(
                File: file,
                RelativeFolder: ComputeRelativeFolder(baseFolderPath, file.FullPath),
                ReferenceTimestampUtc: timestampUtc,
                InactiveDays: inactiveDays));
        }

        progress?.Report(visitedFiles);

        return new StaleFilesResult(
            Files: entries,
            TotalMatchingCount: totalMatchingCount,
            TotalMatchingBytes: totalMatchingBytes,
            Criteria: criteria);
    }

    private static void EvaluateStaleCandidate(
        FileNode file,
        StaleFileCriteria criteria,
        DateTime cutoffUtc,
        List<(FileNode File, DateTime ReferenceTimestampUtc)> matches,
        ref long totalMatchingCount,
        ref long totalMatchingBytes)
    {
        if (file.SizeBytes < criteria.MinimumSizeBytes)
        {
            return;
        }

        DateTime timestampUtc = criteria.DateBasis == StaleFileDateBasis.LastAccessTimeUtc
            ? file.LastAccessedUtc
            : file.LastModifiedUtc;

        if (timestampUtc == DateTime.MinValue)
        {
            return;
        }

        DateTime normalizedUtc = timestampUtc.Kind == DateTimeKind.Utc
            ? timestampUtc
            : timestampUtc.ToUniversalTime();

        if (normalizedUtc <= cutoffUtc)
        {
            totalMatchingCount++;
            totalMatchingBytes += file.SizeBytes;
            matches.Add((file, normalizedUtc));
        }
    }

    private static void AddToTopHeap(PriorityQueue<FileNode, FileNode> heap, FileNode candidate, int maxCount)
    {
        if (heap.Count < maxCount)
        {
            heap.Enqueue(candidate, candidate);
            return;
        }

        FileNode smallestTop = heap.Peek();
        if (MinHeapComparer.Compare(candidate, smallestTop) > 0)
        {
            heap.DequeueEnqueue(candidate, candidate);
        }
    }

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
