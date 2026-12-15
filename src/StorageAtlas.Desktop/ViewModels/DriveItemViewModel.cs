using StorageAtlas.Domain.Formatting;
using StorageAtlas.Domain.Models;

namespace StorageAtlas.Desktop.ViewModels;

public sealed class DriveItemViewModel
{
    public DriveItemViewModel(VolumeInfo volume)
    {
        Volume = volume ?? throw new ArgumentNullException(nameof(volume));
    }

    public VolumeInfo Volume { get; }

    public string RootPath => Volume.RootPath;
    public string DriveLetter => Volume.DriveLetter;
    public string DisplayLabel => Volume.DisplayLabel;
    public string HeaderText => $"{Volume.DisplayLabel} ({Volume.DriveLetter})";
    public string FileSystem => string.IsNullOrWhiteSpace(Volume.FileSystem) ? "Unknown" : Volume.FileSystem;

    public string SerialNumberDisplay =>
        string.IsNullOrWhiteSpace(Volume.VolumeSerialNumber) ? "N/A" : Volume.VolumeSerialNumber;

    public string DriveTypeDisplay => Volume.DriveType switch
    {
        VolumeDriveType.Fixed => "내장/고정",
        VolumeDriveType.Removable => "이동식/외장",
        VolumeDriveType.Network => "네트워크",
        VolumeDriveType.Optical => "광학",
        VolumeDriveType.Ram => "RAM",
        _ => "기타"
    };

    public string MetaText => $"{DriveTypeDisplay} · {FileSystem} · SN {SerialNumberDisplay}";
    public double UsagePercentage => Volume.UsagePercentage;

    public string CapacitySummaryText =>
        $"사용 {ByteSizeFormatter.Format(Volume.UsedSpaceBytes)} / 전체 {ByteSizeFormatter.Format(Volume.TotalSizeBytes)} (여유 {ByteSizeFormatter.Format(Volume.AvailableFreeSpaceBytes)})";
}
