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
}
