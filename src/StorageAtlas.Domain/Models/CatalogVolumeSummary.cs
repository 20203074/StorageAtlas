namespace StorageAtlas.Domain.Models;

/// <summary>
/// Persisted volume metadata stored in the offline SQLite catalog, keyed by VolumeSerialNumber.
/// </summary>
public sealed record CatalogVolumeSummary(
    string VolumeSerialNumber,
    string LastDriveLetter,
    string VolumeLabel,
    string FileSystem,
    long TotalSizeBytes,
    DateTime LastScannedAtUtc,
    int SnapshotCount)
{
    public string DisplayLabel =>
        string.IsNullOrWhiteSpace(VolumeLabel) ? "로컬/외장 볼륨" : VolumeLabel;
}
