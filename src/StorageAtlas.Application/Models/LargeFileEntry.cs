using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Models;

public sealed record LargeFileEntry(
    FileNode File,
    string RelativeFolder,
    double PercentageOfSelectedFolder);
