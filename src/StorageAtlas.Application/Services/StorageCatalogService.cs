using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Services;

/// <summary>
/// Application service coordinating offline catalog persistence, search, and Online/Offline volume correlation
/// matched strictly by VolumeSerialNumber.
/// </summary>
public sealed class StorageCatalogService : IStorageCatalogService
{
    private readonly ICatalogRepository _catalogRepository;
    private readonly IDriveInfoProvider _driveInfoProvider;

    public StorageCatalogService(
        ICatalogRepository catalogRepository,
        IDriveInfoProvider driveInfoProvider)
    {
        _catalogRepository = catalogRepository ?? throw new ArgumentNullException(nameof(catalogRepository));
        _driveInfoProvider = driveInfoProvider ?? throw new ArgumentNullException(nameof(driveInfoProvider));
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        return _catalogRepository.InitializeAsync(cancellationToken);
    }

    public Task<SnapshotSummary> SaveScanResultAsync(
        ScanResult scanResult,
        IProgress<CatalogSaveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return _catalogRepository.SaveScanResultAsync(scanResult, progress, cancellationToken);
    }

    public async Task<IReadOnlyList<CatalogVolumeStatus>> GetCatalogVolumesAsync(
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CatalogVolumeSummary> storedVolumes = await _catalogRepository
            .GetVolumesAsync(cancellationToken)
            .ConfigureAwait(false);

        Dictionary<string, VolumeInfo> liveBySerial = BuildLiveVolumeMap();

        var results = new List<CatalogVolumeStatus>(storedVolumes.Count);
        for (int i = 0; i < storedVolumes.Count; i++)
        {
            CatalogVolumeSummary stored = storedVolumes[i];
            bool isOnline = liveBySerial.TryGetValue(stored.VolumeSerialNumber, out VolumeInfo? live);
            results.Add(new CatalogVolumeStatus(
                Volume: stored,
                IsOnline: isOnline,
                CurrentDriveLetter: live?.DriveLetter));
        }

        return results;
    }

    public async Task<IReadOnlyList<CatalogSnapshotStatus>> GetSnapshotsAsync(
        string? volumeSerialNumber = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SnapshotSummary> snapshots = await _catalogRepository
            .GetSnapshotsAsync(volumeSerialNumber, cancellationToken)
            .ConfigureAwait(false);

        Dictionary<string, VolumeInfo> liveBySerial = BuildLiveVolumeMap();

        var results = new List<CatalogSnapshotStatus>(snapshots.Count);
        for (int i = 0; i < snapshots.Count; i++)
        {
            SnapshotSummary snapshot = snapshots[i];
            bool isOnline = liveBySerial.TryGetValue(snapshot.VolumeSerialNumber, out VolumeInfo? live);
            results.Add(new CatalogSnapshotStatus(
                Snapshot: snapshot,
                IsVolumeOnline: isOnline,
                CurrentDriveLetter: live?.DriveLetter));
        }

        return results;
    }

    public Task<ScanResult?> LoadOfflineSnapshotAsync(
        long snapshotId,
        IProgress<CatalogSaveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return _catalogRepository.LoadSnapshotTreeAsync(snapshotId, progress, cancellationToken);
    }

    public Task<IReadOnlyList<CatalogFileEntry>> SearchCatalogAsync(
        CatalogSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        return _catalogRepository.SearchEntriesAsync(query, cancellationToken);
    }

    private Dictionary<string, VolumeInfo> BuildLiveVolumeMap()
    {
        IReadOnlyList<VolumeInfo> liveVolumes = _driveInfoProvider.GetAvailableVolumes();
        var map = new Dictionary<string, VolumeInfo>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < liveVolumes.Count; i++)
        {
            VolumeInfo volume = liveVolumes[i];
            if (!string.IsNullOrWhiteSpace(volume.VolumeSerialNumber))
            {
                map[volume.VolumeSerialNumber] = volume;
            }
        }

        return map;
    }
}
