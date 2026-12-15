using StorageAtlas.Domain.Models;

namespace StorageAtlas.Application.Models;

public sealed record CatalogVolumeStatus(
    CatalogVolumeSummary Volume,
    bool IsOnline,
    string? CurrentDriveLetter);

public sealed record CatalogSnapshotStatus(
    SnapshotSummary Snapshot,
    bool IsVolumeOnline,
    string? CurrentDriveLetter);
