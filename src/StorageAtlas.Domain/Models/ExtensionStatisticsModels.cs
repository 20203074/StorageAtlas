namespace StorageAtlas.Domain.Models;

public enum FileCategory
{
    Video = 0,
    Image = 1,
    Audio = 2,
    Archive = 3,
    Document = 4,
    Executable = 5,
    Code = 6,
    Other = 7
}

public sealed record CategoryStatEntry(
    FileCategory Category,
    long FileCount,
    long TotalBytes,
    double Percentage);

public sealed record ExtensionStatEntry(
    string Extension,
    FileCategory Category,
    long FileCount,
    long TotalBytes,
    double Percentage);

public sealed class ExtensionStatisticsReport
{
    public ExtensionStatisticsReport(
        string targetPath,
        long totalFiles,
        long totalBytes,
        bool includedSubdirectories,
        IReadOnlyList<CategoryStatEntry> categories,
        IReadOnlyList<ExtensionStatEntry> extensions)
    {
        TargetPath = targetPath;
        TotalFiles = totalFiles;
        TotalBytes = totalBytes;
        IncludedSubdirectories = includedSubdirectories;
        Categories = categories ?? Array.Empty<CategoryStatEntry>();
        Extensions = extensions ?? Array.Empty<ExtensionStatEntry>();
    }

    public string TargetPath { get; }
    public long TotalFiles { get; }
    public long TotalBytes { get; }
    public bool IncludedSubdirectories { get; }
    public IReadOnlyList<CategoryStatEntry> Categories { get; }
    public IReadOnlyList<ExtensionStatEntry> Extensions { get; }
}
