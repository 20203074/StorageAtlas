namespace StorageAtlas.Domain.Models;

public sealed class ScanResult
{
    public ScanResult(
        FileNode rootNode,
        string targetPath,
        VolumeInfo? volume,
        long totalFiles,
        long totalDirectories,
        long totalBytes,
        int skippedErrorCount,
        int skippedReparsePointCount,
        IReadOnlyList<ScanWarning> warnings,
        DateTime startedAtUtc,
        DateTime completedAtUtc)
    {
        RootNode = rootNode;
        TargetPath = targetPath;
        Volume = volume;
        TotalFiles = totalFiles;
        TotalDirectories = totalDirectories;
        TotalBytes = totalBytes;
        SkippedErrorCount = skippedErrorCount;
        SkippedReparsePointCount = skippedReparsePointCount;
        Warnings = warnings;
        StartedAtUtc = startedAtUtc;
        CompletedAtUtc = completedAtUtc;
    }

    public FileNode RootNode { get; }
    public string TargetPath { get; }
    public VolumeInfo? Volume { get; }
    public long TotalFiles { get; }
    public long TotalDirectories { get; }
    public long TotalBytes { get; }
    public int SkippedErrorCount { get; }
    public int SkippedReparsePointCount { get; }
    public IReadOnlyList<ScanWarning> Warnings { get; }
    public DateTime StartedAtUtc { get; }
    public DateTime CompletedAtUtc { get; }
    public TimeSpan Duration => CompletedAtUtc >= StartedAtUtc ? CompletedAtUtc - StartedAtUtc : TimeSpan.Zero;
}
