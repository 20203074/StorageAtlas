using StorageAtlas.Application.Models;
using StorageAtlas.Domain.Formatting;

namespace StorageAtlas.Desktop.ViewModels;

public sealed class CatalogSnapshotItemViewModel
{
    public CatalogSnapshotItemViewModel(CatalogSnapshotStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        Status = status;

        SnapshotId = status.Snapshot.SnapshotId;
        VolumeSerialNumber = status.Snapshot.VolumeSerialNumber;
        RootPath = status.Snapshot.RootPath;
        IsVolumeOnline = status.IsVolumeOnline;
        StatusBadgeText = status.IsVolumeOnline ? "Online" : "Offline";

        string label = string.IsNullOrWhiteSpace(status.Snapshot.VolumeLabel)
            ? "저장 볼륨"
            : status.Snapshot.VolumeLabel;

        string driveTag = status.IsVolumeOnline && !string.IsNullOrWhiteSpace(status.CurrentDriveLetter)
            ? status.CurrentDriveLetter
            : string.IsNullOrWhiteSpace(status.Snapshot.LastDriveLetter)
                ? "-"
                : $"마지막 {status.Snapshot.LastDriveLetter}";

        HeaderText = $"{label} ({driveTag})";
        MetaText = $"{(string.IsNullOrWhiteSpace(status.Snapshot.FileSystem) ? "Unknown" : status.Snapshot.FileSystem)} · SN {VolumeSerialNumber}";
        ScannedAtDisplay = status.Snapshot.ScannedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        StatsText = $"{ByteSizeFormatter.Format(status.Snapshot.TotalSizeBytes)} · 파일 {status.Snapshot.FileCount:N0}개 · {ScannedAtDisplay}";
    }

    public CatalogSnapshotStatus Status { get; }
    public long SnapshotId { get; }
    public string VolumeSerialNumber { get; }
    public string RootPath { get; }
    public bool IsVolumeOnline { get; }
    public string StatusBadgeText { get; }
    public string HeaderText { get; }
    public string MetaText { get; }
    public string ScannedAtDisplay { get; }
    public string StatsText { get; }
}
