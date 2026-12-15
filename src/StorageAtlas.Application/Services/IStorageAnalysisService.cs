using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

public interface IStorageAnalysisService
{
    IReadOnlyList<FileNode> GetSortedChildDirectories(FileNode folderNode);

    IReadOnlyList<LargeFileEntry> GetLargeFiles(
        FileNode folderNode,
        int maxCount = 200,
        bool includeSubdirectories = true);

    Task<StaleFilesResult> FindStaleFilesAsync(
        FileNode folderNode,
        StaleFileCriteria criteria,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);

    FileNode RemoveDeletedPaths(FileNode rootNode, IReadOnlySet<string> deletedPaths);

    Task<ExtensionStatisticsReport> AnalyzeExtensionsAsync(
        FileNode targetRoot,
        bool includeSubdirectories = true,
        CancellationToken cancellationToken = default);

    Task<FilteredFilesResult> GetFilesByFilterAsync(
        FileNode targetRoot,
        FileCategory? category = null,
        string? extension = null,
        bool includeSubdirectories = true,
        int maxCount = 500,
        CancellationToken cancellationToken = default);
}
