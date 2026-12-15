using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

public sealed class DeletionLogItemViewModel
{
    public DeletionLogItemViewModel(DeletionLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        LogId = entry.LogId;
        DeletedAtDisplay = entry.DeletedAtUtc == DateTime.MinValue
            ? "-"
            : entry.DeletedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        FullPath = entry.FullPath;
        SizeBytes = entry.SizeBytes;
        SizeText = ByteSizeFormatter.Format(entry.SizeBytes);
        VolumeSerialNumberDisplay = string.IsNullOrWhiteSpace(entry.VolumeSerialNumber)
            ? "-"
            : entry.VolumeSerialNumber;
        Status = entry.Status;
        StatusDisplay = entry.Status switch
        {
            DeleteItemStatus.MovedToRecycleBin => "휴지통 이동",
            DeleteItemStatus.BlockedProtectedPath => "보호 경로 차단",
            DeleteItemStatus.NotFound => "항목 없음",
            DeleteItemStatus.AccessDenied => "접근 거부",
            DeleteItemStatus.IoError => "I/O 오류",
            _ => "실패"
        };
        Reason = entry.Reason;
    }

    public long LogId { get; }
    public string DeletedAtDisplay { get; }
    public string FullPath { get; }
    public long SizeBytes { get; }
    public string SizeText { get; }
    public string VolumeSerialNumberDisplay { get; }
    public DeleteItemStatus Status { get; }
    public string StatusDisplay { get; }
    public string Reason { get; }
}
