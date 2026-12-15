using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

public interface IStorageScanService
{
    IReadOnlyList<VolumeInfo> GetConnectedVolumes();

    Task<ScanResult> ScanVolumeAsync(
        VolumeInfo volume,
        IProgress<ScanProgress>? progress = null,
        ScanOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<ScanResult> ScanPathAsync(
        string targetPath,
        IProgress<ScanProgress>? progress = null,
        ScanOptions? options = null,
        CancellationToken cancellationToken = default);
}
