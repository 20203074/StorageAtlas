namespace StorageAtlas.Domain.Models;

/// <summary>
/// Represents a logical storage volume identified primarily by its Volume Serial Number.
/// </summary>
public sealed record VolumeInfo
{
    public required string RootPath { get; init; }
    public required string DriveLetter { get; init; }
    public string VolumeLabel { get; init; } = string.Empty;
    public string VolumeSerialNumber { get; init; } = string.Empty;
    public string FileSystem { get; init; } = string.Empty;
    public VolumeDriveType DriveType { get; init; } = VolumeDriveType.Unknown;
    public long TotalSizeBytes { get; init; }
    public long AvailableFreeSpaceBytes { get; init; }
    public bool IsReady { get; init; }

    public long UsedSpaceBytes =>
        TotalSizeBytes > 0 ? Math.Max(0L, TotalSizeBytes - AvailableFreeSpaceBytes) : 0L;

    public double UsagePercentage =>
        TotalSizeBytes > 0
            ? Math.Clamp((double)UsedSpaceBytes / TotalSizeBytes * 100.0, 0.0, 100.0)
            : 0.0;

    /// <summary>
    /// Stable volume identity based on Volume Serial Number rather than mutable drive letter.
    /// </summary>
    public string VolumeId =>
        !string.IsNullOrWhiteSpace(VolumeSerialNumber) ? VolumeSerialNumber : RootPath;

    public string DisplayLabel =>
        string.IsNullOrWhiteSpace(VolumeLabel)
            ? (DriveType == VolumeDriveType.Removable ? "이동식 디스크" : "로컬 디스크")
            : VolumeLabel;
}
