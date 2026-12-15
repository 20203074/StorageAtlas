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
