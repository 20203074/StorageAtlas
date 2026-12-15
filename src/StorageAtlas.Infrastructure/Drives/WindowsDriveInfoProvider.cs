using StorageAtlas.Domain.Interfaces;
using StorageAtlas.Domain.Models;
using StorageAtlas.Infrastructure.Native;

namespace StorageAtlas.Infrastructure.Drives;

/// <summary>
/// Queries connected Windows internal and external volumes, identifying each by its Volume Serial Number.
/// </summary>
public sealed class WindowsDriveInfoProvider : IDriveInfoProvider
{
    public IReadOnlyList<VolumeInfo> GetAvailableVolumes()
    {
        var results = new List<VolumeInfo>();

        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return results;
        }

        foreach (DriveInfo drive in drives)
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
            {
                continue;
            }

            VolumeInfo? volume = TryCreateVolumeInfo(drive);
            if (volume is not null)
            {
                results.Add(volume);
            }
        }

        results.Sort(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.DriveLetter, right.DriveLetter));

        return results;
    }

    public VolumeInfo? GetVolumeForPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            string fullPath = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }

            // Reject UNC paths for local DriveInfo lookup unless mapped to a drive letter.
            if (root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            return TryCreateVolumeInfo(drive);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static VolumeInfo? TryCreateVolumeInfo(DriveInfo drive)
    {
        try
        {
            if (!drive.IsReady)
            {
                return null;
            }

            string rootPath = drive.RootDirectory.FullName;
            string driveLetter = rootPath.TrimEnd('\\');
            string label = drive.VolumeLabel ?? string.Empty;
            string fileSystem = drive.DriveFormat ?? string.Empty;
            string serialNumber = string.Empty;

            if (Win32VolumeApi.TryGetVolumeInformation(
                    rootPath,
                    out string win32Label,
                    out string win32FileSystem,
                    out string win32Serial))
            {
                if (string.IsNullOrEmpty(label))
                {
                    label = win32Label;
                }

                if (string.IsNullOrEmpty(fileSystem))
                {
                    fileSystem = win32FileSystem;
                }

                serialNumber = win32Serial;
            }

            return new VolumeInfo
            {
                RootPath = rootPath,
                DriveLetter = driveLetter,
                VolumeLabel = label,
                VolumeSerialNumber = serialNumber,
                FileSystem = fileSystem,
                DriveType = MapDriveType(drive.DriveType),
                TotalSizeBytes = drive.TotalSize,
                AvailableFreeSpaceBytes = drive.AvailableFreeSpace,
                IsReady = true
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DriveNotFoundException)
        {
            // External drive may have been unplugged or become unready during query.
            return null;
        }
    }

    private static VolumeDriveType MapDriveType(DriveType driveType) => driveType switch
    {
        DriveType.Fixed => VolumeDriveType.Fixed,
        DriveType.Removable => VolumeDriveType.Removable,
        DriveType.Network => VolumeDriveType.Network,
        DriveType.CDRom => VolumeDriveType.Optical,
        DriveType.Ram => VolumeDriveType.Ram,
        _ => VolumeDriveType.Unknown
    };
}
