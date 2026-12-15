using StorageAtlas.Domain.Models;

namespace StorageAtlas.Domain.Interfaces;

public interface ICatalogRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<SnapshotSummary> SaveScanResultAsync(
        ScanResult scanResult,
        IProgress<CatalogSaveProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CatalogVolumeSummary>> GetVolumesAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SnapshotSummary>> GetSnapshotsAsync(
        string? volumeSerialNumber = null,
        CancellationToken cancellationToken = default);

    Task<ScanResult?> LoadSnapshotTreeAsync(
        long snapshotId,
        IProgress<CatalogSaveProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CatalogFileEntry>> SearchEntriesAsync(
        CatalogSearchQuery query,
        CancellationToken cancellationToken = default);
}
