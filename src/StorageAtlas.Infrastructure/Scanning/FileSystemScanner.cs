using System.Diagnostics;
using System.IO.Enumeration;
using System.Security;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Domain.Policies;

namespace StorageAtlas.Infrastructure.Scanning;

/// <summary>
/// Read-only asynchronous file system scanner.
/// Never follows ReparsePoints (symbolic links / junctions) and safely skips inaccessible or failing entries.
/// </summary>
public sealed class FileSystemScanner : IFileSystemScanner
{
    private readonly IProtectedPathPolicy _protectedPathPolicy;
    private readonly IDriveInfoProvider? _driveInfoProvider;

    public FileSystemScanner(
        IProtectedPathPolicy? protectedPathPolicy = null,
        IDriveInfoProvider? driveInfoProvider = null)
    {
        _protectedPathPolicy = protectedPathPolicy ?? new ProtectedPathPolicy();
        _driveInfoProvider = driveInfoProvider;
    }

    public Task<ScanResult> ScanAsync(
        string rootPath,
        IProgress<ScanProgress>? progress = null,
        ScanOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("Scan root path must not be empty.", nameof(rootPath));
        }

        cancellationToken.ThrowIfCancellationRequested();

        ScanOptions effectiveOptions = options ?? ScanOptions.Default;
        return Task.Run(
            () => ExecuteScan(rootPath, progress, effectiveOptions, cancellationToken),
            cancellationToken);
    }

    private ScanResult ExecuteScan(
        string rootPath,
        IProgress<ScanProgress>? progress,
        ScanOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string normalizedRoot = NormalizeRootPath(rootPath);
        if (!Directory.Exists(normalizedRoot))
        {
            throw new DirectoryNotFoundException($"The target directory does not exist: {normalizedRoot}");
        }

        DateTime startedAtUtc = DateTime.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        var context = new ScanContext(progress, options, stopwatch);

        VolumeInfo? volumeInfo = _driveInfoProvider?.GetVolumeForPath(normalizedRoot);

        DateTime rootLastModifiedUtc = TryGetDirectoryLastWriteTimeUtc(normalizedRoot);
        DateTime rootLastAccessedUtc = TryGetDirectoryLastAccessTimeUtc(normalizedRoot, rootLastModifiedUtc);
        string rootName = ExtractDisplayName(normalizedRoot);
        bool rootIsProtected = _protectedPathPolicy.IsProtected(normalizedRoot);

        // Safety check: if the root path itself is a ReparsePoint, do not traverse into it.
        if (IsReparsePointPath(normalizedRoot, context))
        {
            RecordReparsePoint(context, normalizedRoot, isDirectory: true);
            var emptyRoot = new FileNode(
                name: rootName,
                fullPath: normalizedRoot,
                isDirectory: true,
                sizeBytes: 0,
                directFilesSizeBytes: 0,
                fileCount: 0,
                directoryCount: 0,
                lastModifiedUtc: rootLastModifiedUtc,
                extension: null,
                isProtected: rootIsProtected,
                children: Array.Empty<FileNode>(),
                lastAccessedUtc: rootLastAccessedUtc);

            context.ReportProgress(normalizedRoot, force: true);
            stopwatch.Stop();

            return new ScanResult(
                rootNode: emptyRoot,
                targetPath: normalizedRoot,
                volume: volumeInfo,
                totalFiles: 0,
                totalDirectories: 0,
                totalBytes: 0,
                skippedErrorCount: context.SkippedErrorCount,
                skippedReparsePointCount: context.SkippedReparsePointCount,
                warnings: context.Warnings,
                startedAtUtc: startedAtUtc,
                completedAtUtc: DateTime.UtcNow);
        }

        var rootBuilder = new MutableDirectoryNode(
            name: rootName,
            fullPath: normalizedRoot,
            lastModifiedUtc: rootLastModifiedUtc,
            lastAccessedUtc: rootLastAccessedUtc,
            isProtected: rootIsProtected);

        // Explicit heap stack prevents StackOverflowException on deeply nested directory trees.
        var stack = new Stack<MutableDirectoryNode>();
        stack.Push(rootBuilder);

        var enumerationOptions = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            MutableDirectoryNode current = stack.Peek();
            if (!current.Expanded)
            {
                current.Expanded = true;
                context.ReportProgress(current.FullPath, force: false);

                EnumerateImmediateChildren(current, enumerationOptions, context, cancellationToken);

                // Push child directories in reverse order so traversal processes in natural order.
                for (int i = current.ChildDirectories.Count - 1; i >= 0; i--)
                {
                    stack.Push(current.ChildDirectories[i]);
                }
            }
            else
            {
                stack.Pop();
                current.BuiltNode = BuildImmutableNode(current);
                current.ReleaseTemporaryLists();
            }
        }

        FileNode rootNode = rootBuilder.BuiltNode!;
        context.ReportProgress(normalizedRoot, force: true);
        stopwatch.Stop();

        return new ScanResult(
            rootNode: rootNode,
            targetPath: normalizedRoot,
            volume: volumeInfo,
            totalFiles: rootNode.FileCount,
            totalDirectories: rootNode.DirectoryCount,
            totalBytes: rootNode.SizeBytes,
            skippedErrorCount: context.SkippedErrorCount,
            skippedReparsePointCount: context.SkippedReparsePointCount,
            warnings: context.Warnings,
            startedAtUtc: startedAtUtc,
            completedAtUtc: DateTime.UtcNow);
    }

    private void EnumerateImmediateChildren(
        MutableDirectoryNode directory,
        EnumerationOptions enumerationOptions,
        ScanContext context,
        CancellationToken cancellationToken)
    {
        IEnumerator<ScannedEntry>? enumerator = null;
        try
        {
            var enumerable = new FileSystemEnumerable<ScannedEntry>(
                directory.FullPath,
                static (ref FileSystemEntry entry) => new ScannedEntry(
                    Name: entry.FileName.ToString(),
                    FullPath: entry.ToFullPath(),
                    IsDirectory: entry.IsDirectory,
                    Attributes: entry.Attributes,
                    Length: entry.IsDirectory ? 0L : Math.Max(0L, entry.Length),
                    LastModifiedUtc: entry.LastWriteTimeUtc.UtcDateTime,
                    LastAccessedUtc: entry.LastAccessTimeUtc.UtcDateTime),
                enumerationOptions);

            enumerator = enumerable.GetEnumerator();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsSkippableException(ex))
        {
            RecordError(context, directory.FullPath, ex);
            return;
        }

        using (enumerator)
        {
            int entriesInBatch = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool hasNext;
                try
                {
                    hasNext = enumerator.MoveNext();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (IsSkippableException(ex))
                {
                    RecordError(context, directory.FullPath, ex);
                    break;
                }

                if (!hasNext)
                {
                    break;
                }

                ScannedEntry entry = enumerator.Current;

                // Critical safety rule: never enter or count ReparsePoints (symlinks / junctions).
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    RecordReparsePoint(context, entry.FullPath, entry.IsDirectory);
                    continue;
                }

                if (entry.IsDirectory)
                {
                    context.ScannedDirectoriesCount++;
                    directory.ChildDirectories.Add(new MutableDirectoryNode(
                        name: entry.Name,
                        fullPath: entry.FullPath,
                        lastModifiedUtc: entry.LastModifiedUtc,
                        lastAccessedUtc: entry.LastAccessedUtc,
                        isProtected: _protectedPathPolicy.IsProtected(entry.FullPath)));
                }
                else
                {
                    long fileSize = entry.Length;
                    string? extension = ExtractNormalizedExtension(entry.Name);

                    directory.DirectFiles.Add(new FileNode(
                        name: entry.Name,
                        fullPath: entry.FullPath,
                        isDirectory: false,
                        sizeBytes: fileSize,
                        directFilesSizeBytes: fileSize,
                        fileCount: 1,
                        directoryCount: 0,
                        lastModifiedUtc: entry.LastModifiedUtc,
                        extension: extension,
                        isProtected: _protectedPathPolicy.IsProtected(entry.FullPath),
                        children: Array.Empty<FileNode>(),
                        lastAccessedUtc: entry.LastAccessedUtc));

                    directory.DirectFilesSizeBytes += fileSize;
                    context.ScannedFilesCount++;
                    context.ScannedBytes += fileSize;
                }

                entriesInBatch++;
                if (entriesInBatch >= 64)
                {
                    entriesInBatch = 0;
                    context.ReportProgress(directory.FullPath, force: false);
                }
            }
        }
    }

    private static FileNode BuildImmutableNode(MutableDirectoryNode current)
    {
        int totalChildren = current.ChildDirectories.Count + current.DirectFiles.Count;
        var children = totalChildren > 0 ? new List<FileNode>(totalChildren) : new List<FileNode>();

        long cumulativeBytes = current.DirectFilesSizeBytes;
        long cumulativeFiles = current.DirectFiles.Count;
        long cumulativeDirectories = current.ChildDirectories.Count;

        for (int i = 0; i < current.ChildDirectories.Count; i++)
        {
            FileNode childDirNode = current.ChildDirectories[i].BuiltNode!;
            cumulativeBytes += childDirNode.SizeBytes;
            cumulativeFiles += childDirNode.FileCount;
            cumulativeDirectories += childDirNode.DirectoryCount;
            children.Add(childDirNode);
        }

        for (int i = 0; i < current.DirectFiles.Count; i++)
        {
            children.Add(current.DirectFiles[i]);
        }

        children.Sort(CompareNodesBySizeDescending);

        return new FileNode(
            name: current.Name,
            fullPath: current.FullPath,
            isDirectory: true,
            sizeBytes: cumulativeBytes,
            directFilesSizeBytes: current.DirectFilesSizeBytes,
            fileCount: cumulativeFiles,
            directoryCount: cumulativeDirectories,
            lastModifiedUtc: current.LastModifiedUtc,
            extension: null,
            isProtected: current.IsProtected,
            children: children,
            lastAccessedUtc: current.LastAccessedUtc);
    }

    private static int CompareNodesBySizeDescending(FileNode left, FileNode right)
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
    }

    private static bool IsReparsePointPath(string path, ScanContext context)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (IsSkippableException(ex))
        {
            RecordError(context, path, ex);
            return false;
        }
    }

    private static DateTime TryGetDirectoryLastWriteTimeUtc(string path)
    {
        try
        {
            return Directory.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (IsSkippableException(ex))
        {
            return DateTime.MinValue;
        }
    }

    private static DateTime TryGetDirectoryLastAccessTimeUtc(string path, DateTime fallback)
    {
        try
        {
            return Directory.GetLastAccessTimeUtc(path);
        }
        catch (Exception ex) when (IsSkippableException(ex))
        {
            return fallback;
        }
    }

    private static string NormalizeRootPath(string rootPath)
    {
        string fullPath = Path.GetFullPath(rootPath.Trim());
        string? pathRoot = Path.GetPathRoot(fullPath);

        if (!string.IsNullOrEmpty(pathRoot) &&
            fullPath.Equals(pathRoot, StringComparison.OrdinalIgnoreCase))
        {
            return pathRoot;
        }

        return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string ExtractDisplayName(string normalizedPath)
    {
        string fileName = Path.GetFileName(normalizedPath);
        return string.IsNullOrEmpty(fileName) ? normalizedPath : fileName;
    }

    private static string? ExtractNormalizedExtension(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        return string.IsNullOrEmpty(ext) ? null : ext.ToLowerInvariant();
    }

    private static bool IsSkippableException(Exception ex) =>
        ex is UnauthorizedAccessException
            or SecurityException
            or PathTooLongException
            or FileNotFoundException
            or DirectoryNotFoundException
            or IOException;

    private static ScanSkipReason ClassifyException(Exception ex) => ex switch
    {
        UnauthorizedAccessException or SecurityException => ScanSkipReason.AccessDenied,
        PathTooLongException => ScanSkipReason.PathTooLong,
        FileNotFoundException or DirectoryNotFoundException => ScanSkipReason.NotFound,
        IOException => ScanSkipReason.IoError,
        _ => ScanSkipReason.Other
    };

    private static void RecordError(ScanContext context, string path, Exception ex)
    {
        context.SkippedErrorCount++;
        if (context.Warnings.Count < context.Options.MaxRecordedWarnings)
        {
            context.Warnings.Add(new ScanWarning(
                Path: path,
                Reason: ClassifyException(ex),
                Message: ex.Message,
                TimestampUtc: DateTime.UtcNow));
        }
    }

    private static void RecordReparsePoint(ScanContext context, string path, bool isDirectory)
    {
        context.SkippedReparsePointCount++;
        if (context.Warnings.Count < context.Options.MaxRecordedWarnings)
        {
            string kind = isDirectory ? "디렉터리" : "파일";
            context.Warnings.Add(new ScanWarning(
                Path: path,
                Reason: ScanSkipReason.ReparsePoint,
                Message: $"ReparsePoint({kind} 심볼릭 링크/정션)를 추적하지 않고 건너뛰었습니다.",
                TimestampUtc: DateTime.UtcNow));
        }
    }

    private readonly record struct ScannedEntry(
        string Name,
        string FullPath,
        bool IsDirectory,
        FileAttributes Attributes,
        long Length,
        DateTime LastModifiedUtc,
        DateTime LastAccessedUtc);

    private sealed class MutableDirectoryNode
    {
        public MutableDirectoryNode(
            string name,
            string fullPath,
            DateTime lastModifiedUtc,
            DateTime lastAccessedUtc,
            bool isProtected)
        {
            Name = name;
            FullPath = fullPath;
            LastModifiedUtc = lastModifiedUtc;
            LastAccessedUtc = lastAccessedUtc;
            IsProtected = isProtected;
        }

        public string Name { get; }
        public string FullPath { get; }
        public DateTime LastModifiedUtc { get; }
        public DateTime LastAccessedUtc { get; }
        public bool IsProtected { get; }
        public bool Expanded { get; set; }
        public long DirectFilesSizeBytes { get; set; }
        public List<MutableDirectoryNode> ChildDirectories { get; private set; } = [];
        public List<FileNode> DirectFiles { get; private set; } = [];
        public FileNode? BuiltNode { get; set; }

        public void ReleaseTemporaryLists()
        {
            ChildDirectories = [];
            DirectFiles = [];
        }
    }

    private sealed class ScanContext
    {
        private readonly IProgress<ScanProgress>? _progress;
        private readonly Stopwatch _stopwatch;
        private readonly long _minReportIntervalTicks;
        private long _lastReportTicks;
        private bool _hasReportedOnce;

        public ScanContext(IProgress<ScanProgress>? progress, ScanOptions options, Stopwatch stopwatch)
        {
            _progress = progress;
            Options = options;
            _stopwatch = stopwatch;
            _minReportIntervalTicks = options.ProgressReportInterval <= TimeSpan.Zero
                ? 0L
                : (long)(options.ProgressReportInterval.TotalSeconds * Stopwatch.Frequency);
        }

        public ScanOptions Options { get; }
        public long ScannedFilesCount { get; set; }
        public long ScannedDirectoriesCount { get; set; }
        public long ScannedBytes { get; set; }
        public int SkippedErrorCount { get; set; }
        public int SkippedReparsePointCount { get; set; }
        public List<ScanWarning> Warnings { get; } = [];

        public void ReportProgress(string currentPath, bool force)
        {
            if (_progress is null)
            {
                return;
            }

            long nowTicks = _stopwatch.ElapsedTicks;
            if (!force && _hasReportedOnce && _minReportIntervalTicks > 0 && (nowTicks - _lastReportTicks) < _minReportIntervalTicks)
            {
                return;
            }

            _hasReportedOnce = true;
            _lastReportTicks = nowTicks;

            _progress.Report(new ScanProgress(
                ScannedFilesCount: ScannedFilesCount,
                ScannedDirectoriesCount: ScannedDirectoriesCount,
                ScannedBytes: ScannedBytes,
                CurrentPath: currentPath,
                SkippedErrorCount: SkippedErrorCount,
                SkippedReparsePointCount: SkippedReparsePointCount,
                Elapsed: _stopwatch.Elapsed));
        }
    }
}
