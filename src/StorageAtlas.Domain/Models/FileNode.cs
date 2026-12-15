namespace StorageAtlas.Domain.Models;

/// <summary>
/// Immutable tree node representing a scanned file or directory with aggregated metrics.
/// </summary>
public sealed class FileNode
{
    public FileNode(
        string name,
        string fullPath,
        bool isDirectory,
        long sizeBytes,
        long directFilesSizeBytes,
        long fileCount,
        long directoryCount,
        DateTime lastModifiedUtc,
        string? extension,
        bool isProtected,
        IReadOnlyList<FileNode>? children = null,
        DateTime? lastAccessedUtc = null)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        SizeBytes = sizeBytes;
        DirectFilesSizeBytes = directFilesSizeBytes;
        FileCount = fileCount;
        DirectoryCount = directoryCount;
        LastModifiedUtc = lastModifiedUtc;
        LastAccessedUtc = lastAccessedUtc ?? lastModifiedUtc;
        Extension = extension;
        IsProtected = isProtected;
        Children = children ?? Array.Empty<FileNode>();
    }

    public string Name { get; }
    public string FullPath { get; }
    public bool IsDirectory { get; }

    /// <summary>
    /// Own file size for files, or cumulative size of all scanned descendants for directories.
    /// </summary>
    public long SizeBytes { get; }

    /// <summary>
    /// Direct child file bytes (non-recursive) for directories, or own file size for files.
    /// </summary>
    public long DirectFilesSizeBytes { get; }

    /// <summary>
    /// 1 for files; cumulative scanned file count across all subdirectories for directories.
    /// </summary>
    public long FileCount { get; }

    /// <summary>
    /// 0 for files; cumulative scanned subdirectory count for directories.
    /// </summary>
    public long DirectoryCount { get; }

    public DateTime LastModifiedUtc { get; }
    public DateTime LastAccessedUtc { get; }
    public string? Extension { get; }
    public bool IsProtected { get; }

    /// <summary>
    /// Immediate children (subdirectories and files), ordered by SizeBytes descending.
    /// </summary>
    public IReadOnlyList<FileNode> Children { get; }

    public bool HasChildDirectories
    {
        get
        {
            for (int i = 0; i < Children.Count; i++)
            {
                if (Children[i].IsDirectory)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public IEnumerable<FileNode> ChildDirectories => Children.Where(static child => child.IsDirectory);
    public IEnumerable<FileNode> ChildFiles => Children.Where(static child => !child.IsDirectory);
}
