using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

public interface IStorageCatalogService
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<SnapshotSummary> SaveScanResultAsync(
        ScanResult scanResult,
        IProgress<CatalogSaveProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CatalogVolumeStatus>> GetCatalogVolumesAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CatalogSnapshotStatus>> GetSnapshotsAsync(
        string? volumeSerialNumber = null,
        CancellationToken cancellationToken = default);

    Task<ScanResult?> LoadOfflineSnapshotAsync(
        long snapshotId,
        IProgress<CatalogSaveProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CatalogFileEntry>> SearchCatalogAsync(
        CatalogSearchQuery query,
        CancellationToken cancellationToken = default);
}
