using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

/// <summary>
/// Coordinates volume discovery and asynchronous read-only scanning workflows.
/// </summary>
public sealed class StorageScanService : IStorageScanService
{
    private readonly IDriveInfoProvider _driveInfoProvider;
    private readonly IFileSystemScanner _fileSystemScanner;

    public StorageScanService(
        IDriveInfoProvider driveInfoProvider,
        IFileSystemScanner fileSystemScanner)
    {
        _driveInfoProvider = driveInfoProvider ?? throw new ArgumentNullException(nameof(driveInfoProvider));
        _fileSystemScanner = fileSystemScanner ?? throw new ArgumentNullException(nameof(fileSystemScanner));
    }

    public IReadOnlyList<VolumeInfo> GetConnectedVolumes()
    {
        return _driveInfoProvider.GetAvailableVolumes();
    }

    public async Task<ScanResult> ScanVolumeAsync(
        VolumeInfo volume,
        IProgress<ScanProgress>? progress = null,
        ScanOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(volume);

        if (!volume.IsReady)
        {
            throw new InvalidOperationException($"Volume '{volume.RootPath}' is not ready for scanning.");
        }

        ScanResult result = await _fileSystemScanner
            .ScanAsync(volume.RootPath, progress, options, cancellationToken)
            .ConfigureAwait(false);

        return result.Volume is not null
            ? result
            : new ScanResult(
                rootNode: result.RootNode,
                targetPath: result.TargetPath,
                volume: volume,
                totalFiles: result.TotalFiles,
                totalDirectories: result.TotalDirectories,
                totalBytes: result.TotalBytes,
                skippedErrorCount: result.SkippedErrorCount,
                skippedReparsePointCount: result.SkippedReparsePointCount,
                warnings: result.Warnings,
                startedAtUtc: result.StartedAtUtc,
                completedAtUtc: result.CompletedAtUtc);
    }

    public async Task<ScanResult> ScanPathAsync(
        string targetPath,
        IProgress<ScanProgress>? progress = null,
        ScanOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            throw new ArgumentException("Target scan path must not be empty.", nameof(targetPath));
        }

        ScanResult result = await _fileSystemScanner
            .ScanAsync(targetPath, progress, options, cancellationToken)
            .ConfigureAwait(false);

        if (result.Volume is not null)
        {
            return result;
        }

        VolumeInfo? resolvedVolume = _driveInfoProvider.GetVolumeForPath(result.TargetPath);
        if (resolvedVolume is null)
        {
            return result;
        }

        return new ScanResult(
            rootNode: result.RootNode,
            targetPath: result.TargetPath,
            volume: resolvedVolume,
            totalFiles: result.TotalFiles,
            totalDirectories: result.TotalDirectories,
            totalBytes: result.TotalBytes,
            skippedErrorCount: result.SkippedErrorCount,
            skippedReparsePointCount: result.SkippedReparsePointCount,
            warnings: result.Warnings,
            startedAtUtc: result.StartedAtUtc,
            completedAtUtc: result.CompletedAtUtc);
    }
}
